const $ = (id) => document.getElementById(id);

function normalizeDigits(value) {
  const n = Number(value);
  return Number.isInteger(n) && n >= 1 && n <= 6 ? n : 3;
}

function normalizeInterval(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return 60;
  return Math.min(86400, Math.max(30, Math.round(n)));
}

function normalizeRefresh(value) {
  const n = Number(value);
  if (!Number.isFinite(n) || n === 0) return 0;
  return Math.min(86400, Math.max(60, Math.round(n)));
}

function formatRate(value, digits) {
  const n = Number(value);
  return Number.isFinite(n) ? n.toFixed(normalizeDigits(digits)) : "--";
}

function render(settings) {
  const result = settings.lastResult;
  $("server").textContent = settings.serverUrl || "未配置";
  const refresh = normalizeRefresh(settings.refreshSeconds);
  $("interval").textContent = `${normalizeInterval(settings.intervalSeconds)} 秒`;
  $("refresh").textContent = refresh ? `${refresh} 秒` : "已关闭";
  if (!result) {
    $("balance").textContent = "--";
    $("status").textContent = "还没有采集记录";
    return;
  }
  if (result.ok) {
    $("rate").textContent = formatRate(result.rate, settings.digits);
    $("rate").className = "rate ok";
    $("status").textContent = result.changed ? "已上传 · 汇率有变化" : "已上传 · 汇率未变化";
    $("status").className = "status ok";
    $("pair").textContent = result.pair || "--";
    $("balance").textContent = result.balance || "未识别到";
  } else {
    $("balance").textContent = "--";
    $("rate").textContent = "--";
    $("rate").className = "rate err";
    $("status").textContent = result.error || "未知错误";
    $("status").className = "status err";
  }
  $("time").textContent = result.ts ? new Date(result.ts).toLocaleString() : "--";
}

browser.runtime.sendMessage({ type: "get-state" }).then((settings) => {
  if (settings) render(settings);
});

$("poll").addEventListener("click", async () => {
  $("status").textContent = "采集中…";
  await browser.runtime.sendMessage({ type: "poll-now" });
  const settings = await browser.runtime.sendMessage({ type: "get-state" });
  if (settings) render(settings);
});

$("options").addEventListener("click", () => browser.runtime.openOptionsPage());
