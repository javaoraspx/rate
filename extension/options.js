const $ = (id) => document.getElementById(id);

const DEFAULTS = {
  serverUrl: "",
  token: "",
  pair: "USD_CNY",
  digits: 3,
  intervalSeconds: 60,
  refreshSeconds: 600,
  balanceSelector: "",
  enabled: true
};

function setStatus(text, kind) {
  const el = $("status");
  el.textContent = text;
  el.className = kind || "";
}

function originPattern(rawUrl) {
  const url = new URL(rawUrl);
  if (url.protocol !== "http:" && url.protocol !== "https:") {
    throw new Error("只支持 http/https 地址");
  }
  return `${url.protocol}//${url.hostname}/*`;
}

function normalizeBaseUrl(value) {
  return String(value || "").trim().replace(/\/+$/, "");
}

function normalizeDigits(value) {
  const n = Number(value);
  return Number.isInteger(n) && n >= 1 && n <= 6 ? n : 3;
}

function formatRate(value, digits) {
  const n = Number(value);
  return Number.isFinite(n) ? n.toFixed(normalizeDigits(digits)) : "--";
}

function normalizeInterval(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return 60;
  return Math.min(86400, Math.max(30, Math.round(n)));
}

function normalizeRefresh(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return 600;
  if (n === 0) return 0;
  return Math.min(86400, Math.max(60, Math.round(n)));
}

async function load() {
  const settings = await chrome.storage.local.get(DEFAULTS);
  $("serverUrl").value = settings.serverUrl || "";
  $("token").value = settings.token || "";
  $("pair").value = settings.pair || "";
  $("digits").value = normalizeDigits(settings.digits);
  $("intervalSeconds").value = normalizeInterval(settings.intervalSeconds);
  $("refreshSeconds").value = normalizeRefresh(settings.refreshSeconds);
  $("balanceSelector").value = settings.balanceSelector || "";
  $("enabled").checked = settings.enabled !== false;
}

$("save").addEventListener("click", async () => {
  const serverUrl = normalizeBaseUrl($("serverUrl").value);
  const token = $("token").value.trim();
  const pair = $("pair").value.trim().toUpperCase();
  const digits = normalizeDigits($("digits").value);
  const intervalSeconds = normalizeInterval($("intervalSeconds").value);
  const refreshSeconds = normalizeRefresh($("refreshSeconds").value);
  const balanceSelector = $("balanceSelector").value.trim();

  if (!serverUrl || !token) {
    setStatus("服务地址和 Token 都必须填写。", "err");
    return;
  }
  try {
    const pattern = originPattern(serverUrl);
    const granted = await chrome.permissions.request({ origins: [pattern] });
    if (!granted) {
      setStatus("未授权访问该地址，上传会失败。请重试并在弹窗中点“允许”。", "err");
      return;
    }
    await chrome.storage.local.set({
      serverUrl,
      token,
      pair,
      digits,
      intervalSeconds,
      refreshSeconds,
      balanceSelector,
      enabled: $("enabled").checked
    });
    setStatus(`已保存（每 ${intervalSeconds} 秒采集，每 ${refreshSeconds || "∞"} 秒刷新页面）。正在立即采集一次…`, "ok");
    chrome.runtime.sendMessage({ type: "poll-now" }, (result) => {
      if (result && result.ok) setStatus(`已保存并上传成功：${result.pair} ${formatRate(result.rate, digits)}${result.balance ? " · 余额 " + result.balance : " · 未识别到余额"}`, "ok");
      else if (result) setStatus(`已保存，但本次上传失败：${result.error}`, "err");
      else setStatus("已保存。", "ok");
    });
  } catch (error) {
    setStatus(`保存失败：${error.message || error}`, "err");
  }
});

$("test").addEventListener("click", async () => {
  const serverUrl = normalizeBaseUrl($("serverUrl").value);
  const token = $("token").value.trim();
  const pair = ($("pair").value.trim() || "USD_CNY").toUpperCase();
  const digits = normalizeDigits($("digits").value);
  if (!serverUrl) {
    setStatus("先填写服务地址。", "err");
    return;
  }
  setStatus("测试中…");
  try {
    const health = await fetch(`${serverUrl}/healthz`);
    const healthBody = await health.json().catch(() => ({}));
    if (!health.ok) throw new Error(healthBody.detail || `healthz HTTP ${health.status}`);
    const response = await fetch(`${serverUrl}/latest?pair=${encodeURIComponent(pair)}`, {
      headers: { Authorization: `Bearer ${token}` }
    });
    if (response.status === 404) {
      setStatus("服务端可访问、Token 有效；但 Redis 里还没有该币种对的数据。", "ok");
      return;
    }
    const body = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(body.detail || `latest HTTP ${response.status}`);
    setStatus(`连接正常：${body.pair} ${formatRate(body.rate, digits)}（${body.age_seconds}s 前）${body.balance ? " · 余额 " + body.balance : ""}`, "ok");
  } catch (error) {
    setStatus(`连接失败：${error.message || error}`, "err");
  }
});

load();
