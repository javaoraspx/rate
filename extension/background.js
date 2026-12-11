const DEFAULTS = {
  serverUrl: "",
  token: "",
  pair: "USD_CNY",
  digits: 3,
  intervalSeconds: 60,
  enabled: true,
  lastResult: null
};

const ALARM_NAME = "rate-poll";

function getSettings() {
  return new Promise((resolve) => chrome.storage.local.get(DEFAULTS, resolve));
}

function saveResult(result) {
  return new Promise((resolve) => chrome.storage.local.set({ lastResult: result }, resolve));
}

function setBadge(text, color) {
  chrome.action.setBadgeBackgroundColor({ color });
  chrome.action.setBadgeText({ text: text || "" });
}

function normalizeDigits(value) {
  const n = Number(value);
  return Number.isInteger(n) && n >= 1 && n <= 6 ? n : 3;
}

// Chrome 打包扩展的 alarm 最小间隔约 30 秒（Chrome 120+）。
function normalizeInterval(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return 60;
  return Math.min(86400, Math.max(30, Math.round(n)));
}

async function scheduleAlarm() {
  const settings = await getSettings();
  const seconds = normalizeInterval(settings.intervalSeconds);
  await chrome.alarms.clear(ALARM_NAME);
  await chrome.alarms.create(ALARM_NAME, { periodInMinutes: seconds / 60 });
}

function formatRate(value, digits) {
  const n = Number(value);
  if (!Number.isFinite(n)) return "--";
  return n.toFixed(normalizeDigits(digits));
}

// Chrome 角标最多 4 个字符；放不下时按可用空间四舍五入，而不是直接截断。
function badgeText(value, digits) {
  const full = formatRate(value, digits);
  if (full.length <= 4) return full;
  const n = Number(value);
  if (!Number.isFinite(n)) return "!";
  for (const candidate of [n.toFixed(2), n.toFixed(1), n.toFixed(0)]) {
    if (candidate.length <= 4) return candidate;
  }
  return full.slice(0, 4);
}

function normalizeBaseUrl(value) {
  return String(value || "").trim().replace(/\/+$/, "");
}

async function findRateTab() {
  const tabs = await chrome.tabs.query({ url: "https://flowmore.pingpongx.com/*" });
  if (!tabs.length) return null;
  return tabs.find((tab) => /\/main(?:[/?#]|$)/.test(tab.url || "")) || tabs[0];
}

// 这个函数会被序列化后注入页面，必须自包含。
function scrapeRate() {
  const selectors = [".inverse-rate-text", ".rate-p", ".rate-info"];
  let text = "";
  for (const selector of selectors) {
    const el = document.querySelector(selector);
    if (el && el.innerText && el.innerText.trim()) {
      text = el.innerText.trim();
      break;
    }
  }
  if (!text && document.body) text = document.body.innerText.trim();

  const match = text.match(/1\s*([A-Z]{3})\s*[≈~]\s*(\d+(?:\.\d+)?)\s*([A-Z]{3})/i);
  if (!match) return null;
  return {
    pair: `${match[1].toUpperCase()}_${match[3].toUpperCase()}`,
    rate: match[2],
    raw: match[0]
  };
}

async function poll() {
  const settings = await getSettings();
  const now = new Date().toISOString();

  if (!settings.enabled) {
    setBadge("OFF", "#6b7280");
    return { ok: false, error: "已禁用", ts: now };
  }
  if (!settings.serverUrl || !settings.token) {
    setBadge("SET", "#f59e0b");
    const result = { ok: false, error: "请先在设置中填写服务地址和 Token", ts: now };
    await saveResult(result);
    return result;
  }

  const tab = await findRateTab();
  if (!tab || !tab.id) {
    setBadge("—", "#6b7280");
    const result = { ok: false, error: "未找到已打开的 Flowmore 页面", ts: now };
    await saveResult(result);
    return result;
  }

  let scraped = null;
  try {
    const injection = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: scrapeRate
    });
    scraped = injection && injection[0] ? injection[0].result : null;
  } catch (error) {
    const result = { ok: false, error: `读取页面失败：${error.message || error}`, ts: now };
    setBadge("!", "#ef4444");
    await saveResult(result);
    return result;
  }

  if (!scraped || !scraped.rate) {
    setBadge("!", "#ef4444");
    const result = { ok: false, error: "页面上没有匹配到汇率文本", ts: now };
    await saveResult(result);
    return result;
  }

  if (settings.pair && scraped.pair !== settings.pair) {
    setBadge("!", "#ef4444");
    const result = {
      ok: false,
      error: `页面币种对是 ${scraped.pair}，与设置的 ${settings.pair} 不一致`,
      ts: now
    };
    await saveResult(result);
    return result;
  }

  const baseUrl = normalizeBaseUrl(settings.serverUrl);
  try {
    const response = await fetch(`${baseUrl}/ingest`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        Authorization: `Bearer ${settings.token}`
      },
      body: JSON.stringify({
        pair: scraped.pair,
        rate: scraped.rate,
        captured_at: now,
        raw: scraped.raw,
        source: "chrome_extension"
      })
    });
    const body = await response.json().catch(() => ({}));
    if (!response.ok) {
      throw new Error(body.detail || `HTTP ${response.status}`);
    }
    const result = {
      ok: true,
      rate: String(body.rate || scraped.rate),
      pair: body.pair || scraped.pair,
      raw: scraped.raw,
      ts: now,
      serverKey: body.key || "",
      changed: Boolean(body.changed)
    };
    const displayRate = formatRate(result.rate, settings.digits);
    setBadge(badgeText(result.rate, settings.digits), "#16a34a");
    chrome.action.setTitle({ title: `${result.pair} ${displayRate} · 已上传` });
    await saveResult(result);
    return result;
  } catch (error) {
    const result = { ok: false, error: `上传失败：${error.message || error}`, ts: now };
    setBadge("!", "#ef4444");
    chrome.action.setTitle({ title: "Rate Uploader · 上传失败" });
    await saveResult(result);
    return result;
  }
}

chrome.runtime.onInstalled.addListener(async () => {
  await scheduleAlarm();
  poll();
});

chrome.runtime.onStartup.addListener(async () => {
  await scheduleAlarm();
  poll();
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === ALARM_NAME) poll();
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === "local" && changes.intervalSeconds) scheduleAlarm();
});

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message && message.type === "poll-now") {
    poll().then(sendResponse);
    return true;
  }
  if (message && message.type === "get-state") {
    getSettings().then((settings) => sendResponse(settings));
    return true;
  }
  return false;
});

poll();
