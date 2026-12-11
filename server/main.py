"""Rate ingest service (Flask): browser extension -> Redis.

Endpoints
  POST /ingest   {pair, rate, balance?, captured_at?, raw?, source?}
  GET  /latest   ?pair=USD_CNY
  GET  /history  ?pair=USD_CNY&count=120
  GET  /healthz

All endpoints except /healthz require: Authorization: Bearer <INGEST_TOKEN>
"""
from __future__ import annotations

import hmac
import os
import re
import time
from datetime import datetime, timedelta, timezone
from decimal import Decimal, InvalidOperation
from typing import Any

import redis
from flask import Flask, jsonify, request
from werkzeug.exceptions import HTTPException

REDIS_URL = os.getenv("REDIS_URL", "").strip()
REDIS_HOST = os.getenv("REDIS_HOST", "").strip()
REDIS_PORT = int(os.getenv("REDIS_PORT", "6379"))
REDIS_PASSWORD = os.getenv("REDIS_PASSWORD", "")
REDIS_DB = int(os.getenv("REDIS_DB", "0"))
INGEST_TOKEN = os.getenv("INGEST_TOKEN", "")
DEFAULT_PAIR = os.getenv("DEFAULT_PAIR", "USD_CNY").upper()
CST = timezone(timedelta(hours=8))
PAIR_RE = re.compile(r"^[A-Z]{3}_[A-Z]{3}$")


def build_redis_client() -> redis.Redis:
    """优先使用分项配置，避免密码里的 @ : / 等字符需要 URL 编码。"""
    if REDIS_HOST:
        return redis.Redis(
            host=REDIS_HOST,
            port=REDIS_PORT,
            password=REDIS_PASSWORD or None,
            db=REDIS_DB,
            decode_responses=True,
            socket_timeout=5,
        )
    return redis.Redis.from_url(
        REDIS_URL or "redis://redis:6379/0",
        decode_responses=True,
        socket_timeout=5,
    )


app = Flask(__name__)
rds = build_redis_client()


@app.after_request
def add_cors_headers(response):
    response.headers["Access-Control-Allow-Origin"] = "*"
    response.headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization"
    response.headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS"
    return response


@app.before_request
def authenticate():
    if request.method == "OPTIONS" or request.path == "/healthz":
        return None
    if not INGEST_TOKEN:
        return jsonify(detail="INGEST_TOKEN is not configured"), 500
    authorization = request.headers.get("Authorization", "")
    if not authorization.startswith("Bearer "):
        return jsonify(detail="missing bearer token"), 401
    supplied = authorization[7:].strip()
    if not hmac.compare_digest(supplied.encode("utf-8"), INGEST_TOKEN.encode("utf-8")):
        return jsonify(detail="invalid token"), 401
    return None


@app.errorhandler(HTTPException)
def handle_http_error(error: HTTPException):
    return jsonify(detail=error.description), error.code


def rate_key(pair: str) -> str:
    return f"pingpong:rate:{pair}"


def parse_ingest_payload() -> dict[str, Any]:
    payload = request.get_json(silent=True)
    if not isinstance(payload, dict):
        raise ValueError("body must be a JSON object")

    pair = str(payload.get("pair", "")).strip().upper()
    if not PAIR_RE.fullmatch(pair):
        raise ValueError("pair must look like USD_CNY")

    try:
        rate = Decimal(str(payload.get("rate")))
    except (InvalidOperation, TypeError):
        raise ValueError("rate must be a number") from None
    if not rate.is_finite() or rate <= 0:
        raise ValueError("rate must be a positive finite number")

    captured_at = str(payload.get("captured_at") or datetime.now(CST).isoformat(timespec="seconds"))[:64]
    raw = str(payload.get("raw") or f"1 {pair.split('_')[0]} ≈ {rate} {pair.split('_')[1]}")[:256]
    source = str(payload.get("source") or "unknown")[:64]
    balance_value = payload.get("balance")
    balance = "" if balance_value is None else str(balance_value).strip()[:128]
    return {"pair": pair, "rate": rate, "balance": balance, "captured_at": captured_at, "raw": raw, "source": source}


@app.post("/ingest")
def ingest():
    try:
        payload = parse_ingest_payload()
    except ValueError as exc:
        return jsonify(detail=str(exc)), 400

    pair = payload["pair"]
    rate = payload["rate"]
    key = rate_key(pair)
    meta_key = f"{key}:meta"
    hb_key = f"{key}:heartbeat"
    now_ms = int(time.time() * 1000)
    rate_text = format(rate.normalize(), "f")

    previous = rds.hget(meta_key, "rate")
    try:
        changed = previous is None or Decimal(previous) != rate
    except InvalidOperation:
        changed = True

    balance = payload["balance"]
    current_balance = balance or (rds.hget(meta_key, "balance") or "")

    pipe = rds.pipeline()
    pipe.set(key, rate_text, ex=86400)
    meta_fields = {
        "rate": rate_text,
        "ts": str(now_ms),
        "captured_at": payload["captured_at"],
        "source": payload["source"],
        "raw": payload["raw"],
    }
    if balance:
        meta_fields["balance"] = balance
    pipe.hset(meta_key, mapping=meta_fields)
    pipe.set(hb_key, str(now_ms), ex=180)
    if changed:
        pipe.xadd(
            f"{key}:history",
            {"rate": rate_text, "ts": str(now_ms)},
            maxlen=1440,
            approximate=True,
        )
    pipe.execute()
    return jsonify(ok=True, pair=pair, rate=rate_text, balance=current_balance, changed=changed, key=key)


@app.get("/latest")
def latest():
    pair = request.args.get("pair", DEFAULT_PAIR).strip().upper()
    if not PAIR_RE.fullmatch(pair):
        return jsonify(detail="invalid pair"), 400
    key = rate_key(pair)
    rate_text = rds.get(key)
    meta = rds.hgetall(f"{key}:meta")
    if rate_text is None or not meta:
        return jsonify(detail="no rate yet"), 404
    try:
        ts_ms = int(meta.get("ts") or 0)
    except ValueError:
        ts_ms = 0
    age = max(0, int(time.time() * 1000 - ts_ms) // 1000)
    return jsonify(
        pair=pair,
        rate=rate_text,
        ts=ts_ms,
        captured_at=meta.get("captured_at"),
        source=meta.get("source"),
        raw=meta.get("raw"),
        balance=meta.get("balance") or "",
        age_seconds=age,
        stale=age > 180,
    )


@app.get("/history")
def history():
    pair = request.args.get("pair", DEFAULT_PAIR).strip().upper()
    if not PAIR_RE.fullmatch(pair):
        return jsonify(detail="invalid pair"), 400
    try:
        count = int(request.args.get("count", "120"))
    except ValueError:
        count = 120
    count = max(2, min(1000, count))

    key = rate_key(pair)
    rows = rds.xrevrange(f"{key}:history", count=count)
    points = []
    for _stream_id, fields in rows:
        rate_value = fields.get("rate")
        if not rate_value:
            continue
        try:
            ts = int(fields.get("ts") or 0)
        except (TypeError, ValueError):
            ts = 0
        points.append({"rate": str(rate_value), "ts": ts})
    points.reverse()

    current = rds.get(key)
    if current is not None:
        meta = rds.hgetall(f"{key}:meta")
        try:
            current_ts = int(meta.get("ts") or int(time.time() * 1000))
        except ValueError:
            current_ts = int(time.time() * 1000)
        if not points or points[-1]["rate"] != current:
            points.append({"rate": current, "ts": current_ts})

    return jsonify(pair=pair, count=len(points), points=points)


@app.get("/healthz")
def healthz():
    try:
        rds.ping()
        heartbeat = rds.get(f"{rate_key(DEFAULT_PAIR)}:heartbeat")
        return jsonify(ok=True, redis="up", default_pair=DEFAULT_PAIR, heartbeat=heartbeat)
    except Exception as exc:  # noqa: BLE001 - health endpoint should report, not crash
        return jsonify(ok=False, redis="down", detail=f"redis unavailable: {exc}"), 503


if __name__ == "__main__":
    app.run(host="0.0.0.0", port=int(os.getenv("PORT", "8000")))
