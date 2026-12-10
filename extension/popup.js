const $ = (id) => document.getElementById(id);

function render(settings) {
  const result = settings.lastResult;
  $("server").textContent = settings.serverUrl || "未配置";
  if (!result) {
    $("status").textContent = "还没有采集记录";
    return;
  }
  if (result.ok) {
    $("rate").textContent = result.rate || "--";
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
