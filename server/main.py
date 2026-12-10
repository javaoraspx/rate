"""Rate ingest service: browser extension -> Redis.

Endpoints
  POST /ingest   {pair, rate, captured_at?, raw?, source?}
  GET  /latest   ?pair=USD_CNY
  GET  /healthz

All endpoints except /healthz require: Authorization: Bearer <INGEST_TOKEN>
"""
from __future__ import annotations

import hmac
import os
import re
import time
from datetime import datetime, timedelta, timezone
from decimal import Decimal
from typing import Optional

import redis.asyncio as redis
from fastapi import Depends, FastAPI, Header, HTTPException, Query
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field, field_validator

REDIS_URL = os.getenv("REDIS_URL", "redis://redis:6379/0")
INGEST_TOKEN = os.getenv("INGEST_TOKEN", "")
DEFAULT_PAIR = os.getenv("DEFAULT_PAIR", "USD_CNY").upper()
CST = timezone(timedelta(hours=8))
PAIR_RE = re.compile(r"^[A-Z]{3}_[A-Z]{3}$")

app = FastAPI(title="Rate Ingest", version="1.0.0")
app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_credentials=False,
    allow_methods=["*"],
    allow_headers=["*"],
)
rds = redis.from_url(REDIS_URL, decode_responses=True)


def require_token(authorization: Optional[str] = Header(default=None)) -> None:
    if not INGEST_TOKEN:
        raise HTTPException(status_code=500, detail="INGEST_TOKEN is not configured")
    if not authorization or not authorization.startswith("Bearer "):
        raise HTTPException(status_code=401, detail="missing bearer token")
    supplied = authorization[7:].strip()
    if not hmac.compare_digest(supplied.encode("utf-8"), INGEST_TOKEN.encode("utf-8")):
        raise HTTPException(status_code=401, detail="invalid token")


class IngestRequest(BaseModel):
    pair: str = Field(min_length=7, max_length=7)
    rate: Decimal
    captured_at: Optional[str] = Field(default=None, max_length=64)
    raw: Optional[str] = Field(default=None, max_length=256)
    source: Optional[str] = Field(default=None, max_length=64)

    @field_validator("pair")
    @classmethod
    def normalize_pair(cls, value: str) -> str:
        value = value.strip().upper()
        if not PAIR_RE.fullmatch(value):
            raise ValueError("pair must look like USD_CNY")
        return value

    @field_validator("rate")
    @classmethod
    def validate_rate(cls, value: Decimal) -> Decimal:
        if not value.is_finite() or value <= 0:
            raise ValueError("rate must be a positive finite number")
        return value


def rate_key(pair: str) -> str:
    return f"pingpong:rate:{pair}"


@app.post("/ingest")
async def ingest(payload: IngestRequest, _: None = Depends(require_token)) -> dict:
    pair = payload.pair
    key = rate_key(pair)
    meta_key = f"{key}:meta"
    hb_key = f"{key}:heartbeat"
    now_ms = int(time.time() * 1000)
    rate_text = format(payload.rate.normalize(), "f")

    previous = await rds.hget(meta_key, "rate")
    changed = previous is None or Decimal(previous) != payload.rate

    pipe = rds.pipeline()
    pipe.set(key, rate_text, ex=86400)
    pipe.hset(
        meta_key,
        mapping={
            "rate": rate_text,
            "ts": str(now_ms),
            "captured_at": payload.captured_at or datetime.now(CST).isoformat(timespec="seconds"),
            "source": payload.source or "unknown",
            "raw": payload.raw or f"1 {pair.split('_')[0]} ≈ {rate_text} {pair.split('_')[1]}",
        },
    )
    pipe.set(hb_key, str(now_ms), ex=180)
    if changed:
        pipe.xadd(
            f"{key}:history",
            {"rate": rate_text, "ts": str(now_ms)},
            maxlen=1440,
            approximate=True,
        )
    await pipe.execute()
    return {"ok": True, "pair": pair, "rate": rate_text, "changed": changed, "key": key}


@app.get("/latest")
async def latest(pair: str = Query(default=DEFAULT_PAIR), _: None = Depends(require_token)) -> dict:
    pair = pair.strip().upper()
    if not PAIR_RE.fullmatch(pair):
        raise HTTPException(status_code=400, detail="invalid pair")
    key = rate_key(pair)
    rate_text = await rds.get(key)
    meta = await rds.hgetall(f"{key}:meta")
    if rate_text is None or not meta:
        raise HTTPException(status_code=404, detail="no rate yet")
    try:
        ts_ms = int(meta.get("ts") or 0)
    except ValueError:
        ts_ms = 0
    age = max(0, int(time.time() * 1000 - ts_ms) // 1000)
    return {
        "pair": pair,
        "rate": rate_text,
        "ts": ts_ms,
        "captured_at": meta.get("captured_at"),
        "source": meta.get("source"),
        "raw": meta.get("raw"),
        "age_seconds": age,
        "stale": age > 180,
    }


@app.get("/healthz")
async def healthz() -> dict:
    try:
        await rds.ping()
        heartbeat = await rds.get(f"{rate_key(DEFAULT_PAIR)}:heartbeat")
        return {"ok": True, "redis": "up", "default_pair": DEFAULT_PAIR, "heartbeat": heartbeat}
    except Exception as exc:  # noqa: BLE001 - health endpoint should report, not crash
        raise HTTPException(status_code=503, detail=f"redis unavailable: {exc}") from exc
