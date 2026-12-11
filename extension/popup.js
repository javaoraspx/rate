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

function formatRate(value, digits) {
  const n = Number(value);
  return Number.isFinite(n) ? n.toFixed(normalizeDigits(digits)) : "--";
}

function render(settings) {
  const result = settings.lastResult;
  $("server").textContent = settings.serverUrl || "未配置";
  $("interval").textContent = `${normalizeInterval(settings.intervalSeconds)} 秒`;
  if (!result) {
    $("status").textContent = "还没有采集记录";
    return;
  }
  if (result.ok) {
    $("rate").textContent = formatRate(result.rate, settings.digits);
    $("rate").className = "rate ok";
    $("status").textContent = result.changed ? "已上传 · 汇率有变化" : "已上传 · 汇率未变化";
    $("status").className = "status ok";
    $("pair").textContent = result.pair || "--";
  } else {
    $("rate").textContent = "--";
    $("rate").className = "rate err";
    $("status").textContent = result.error || "未知错误";
    $("status").className = "status err";
  }
  $("time").textContent = result.ts ? new Date(result.ts).toLocaleString() : "--";
}

chrome.runtime.sendMessage({ type: "get-state" }, (settings) => {
  if (settings) render(settings);
});

$("poll").addEventListener("click", () => {
  $("status").textContent = "采集中…";
  chrome.runtime.sendMessage({ type: "poll-now" }, () => {
    chrome.runtime.sendMessage({ type: "get-state" }, (settings) => {
      if (settings) render(settings);
    });
  });
});

$("options").addEventListener("click", () => chrome.runtime.openOptionsPage());
