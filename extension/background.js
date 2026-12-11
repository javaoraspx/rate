const DEFAULTS = {
  serverUrl: "",
  token: "",
  pair: "USD_CNY",
  digits: 3,
  intervalSeconds: 60,
  refreshSeconds: 600,
  balanceSelector: "",
  enabled: true,
  lastResult: null
};

const ALARM_NAME = "rate-poll";
const REFRESH_ALARM = "rate-page-refresh";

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

// Chrome 120+ 打包扩展的 alarm 最小间隔约 30 秒。
function normalizeInterval(value) {
  const n = Number(value);
  if (!Number.isFinite(n)) return 60;
  return Math.min(86400, Math.max(30, Math.round(n)));
}

// 页面自动刷新：0 = 关闭；否则 60 ~ 86400 秒，默认 10 分钟。
function normalizeRefresh(value) {
  const n = Number(value);
  if (!Number.isFinite(n) || n === 0) return 0;
  return Math.min(86400, Math.max(60, Math.round(n)));
}

async function scheduleAlarms() {
  const settings = await getSettings();
  await chrome.alarms.clear(ALARM_NAME);
  await chrome.alarms.create(ALARM_NAME, {
    periodInMinutes: normalizeInterval(settings.intervalSeconds) / 60
  });
  await chrome.alarms.clear(REFRESH_ALARM);
  const refresh = normalizeRefresh(settings.refreshSeconds);
  if (refresh > 0) {
    await chrome.alarms.create(REFRESH_ALARM, { periodInMinutes: refresh / 60 });
  }
}

function formatRate(value, digits) {
  const n = Number(value);
  if (!Number.isFinite(n)) return "--";
  return n.toFixed(normalizeDigits(digits));
}

// Chrome 角标最多 4 个字符；放不下时四舍五入，而不是直接截断。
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

// 此函数会被序列化后注入页面，必须自包含，不能引用外部变量。
function scrapePage(balanceSelector) {
  function clean(value) {
    return String(value || "").replace(/\s+/g, " ").trim();
  }

  function parseMoney(text) {
    const source = clean(text).replace(/[¥￥$€£]/g, " ");
    const match = source.match(/([+-]?\d[\d,]*(?:\.\d+)?)\s*([A-Z]{3})?/);
    if (!match) return "";
    const currency = match[2] ? " " + match[2].toUpperCase() : "";
    return match[1] + currency;
  }

  function looksLikeRate(text) {
    return /[≈~]/.test(String(text || "")) || /^\d\s*[A-Z]{3}/i.test(String(text || "").trim());
  }

  // ---- 汇率 ----
  let text = "";
  const rateSelectors = [".inverse-rate-text", ".rate-p", ".rate-info"];
  for (const selector of rateSelectors) {
    const el = document.querySelector(selector);
    if (el && clean(el.innerText)) {
      text = clean(el.innerText);
      break;
    }
  }
  if (!text && document.body) text = clean(document.body.innerText);
  const rateMatch = text.match(/1\s*([A-Z]{3})\s*[≈~]\s*(\d+(?:\.\d+)?)\s*([A-Z]{3})/i);
  const rate = rateMatch
    ? {
        pair: rateMatch[1].toUpperCase() + "_" + rateMatch[3].toUpperCase(),
        rate: rateMatch[2],
        raw: rateMatch[0]
      }
    : null;

  // ---- 余额 ----
  let balance = "";
  let balanceRaw = "";
  const candidates = [];

  // 1) 用户在设置里指定的 CSS 选择器（最高优先级）
  if (balanceSelector) {
    try {
      document.querySelectorAll(balanceSelector).forEach((el) => candidates.push(el));
    } catch (error) {
      // 选择器非法时忽略，走后面的自动识别
    }
  }

  // 2) 「总余额 / 可用金额 / 账户余额 / 余额」文字锚点
  const keywords = ["总余额", "可用金额", "账户余额", "余额"];
  const blocks = document.querySelectorAll("div,span,li,p,td,section,aside,label");
  for (const keyword of keywords) {
    for (const el of blocks) {
      const ownText = clean(
        Array.from(el.childNodes)
          .filter((node) => node.nodeType === 3)
          .map((node) => node.textContent)
          .join(" ")
      );
      if (ownText !== keyword && ownText !== keyword + "：" && ownText !== keyword + ":") continue;
      candidates.push(el.parentElement || el);
      if (el.nextElementSibling) candidates.push(el.nextElementSibling);
    }
  }

  // 3) class / id 含 balance 的元素
  try {
    document.querySelectorAll("[class*=balance i],[id*=balance i]").forEach((el) => candidates.push(el));
  } catch (error) {
    // 老浏览器不支持 i 修饰符时忽略
  }

  for (const el of candidates) {
    if (!el || !el.innerText) continue;
    const value = clean(el.innerText);
    if (!value || value.length > 200 || looksLikeRate(value) || !/\d/.test(value)) continue;
    const parsed = parseMoney(value);
    if (!parsed) continue;
    balance = parsed;
    balanceRaw = value.slice(0, 120);
    break;
  }

  return { ...rate, balance, balanceRaw };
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
      func: scrapePage,
      args: [settings.balanceSelector || ""]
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
        balance: scraped.balance || "",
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
      balance: String(body.balance || scraped.balance || ""),
      balanceRaw: scraped.balanceRaw || "",
      raw: scraped.raw,
      ts: now,
      serverKey: body.key || "",
      changed: Boolean(body.changed)
    };
    const displayRate = formatRate(result.rate, settings.digits);
    setBadge(badgeText(result.rate, settings.digits), "#16a34a");
    chrome.action.setTitle({
      title: `${result.pair} ${displayRate}${result.balance ? " · 余额 " + result.balance : ""} · 已上传`
    });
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

async function refreshTab() {
  const tab = await findRateTab();
  if (tab && tab.id) {
    try {
      await chrome.tabs.reload(tab.id);
    } catch (error) {
      logRefreshError(error);
    }
  }
}

// 日志只写到浏览器控制台。
function logRefreshError(error) {
  console.warn("rate page refresh failed", error);
}

chrome.runtime.onInstalled.addListener(async () => {
  await scheduleAlarms();
  poll();
});

chrome.runtime.onStartup.addListener(async () => {
  await scheduleAlarms();
  poll();
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === ALARM_NAME) poll();
  if (alarm.name === REFRESH_ALARM) refreshTab();
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === "local" && (changes.intervalSeconds || changes.refreshSeconds)) scheduleAlarms();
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
  if (message && message.type === "refresh-now") {
    refreshTab().then(() => sendResponse({ ok: true }));
    return true;
  }
  return false;
});

poll();
