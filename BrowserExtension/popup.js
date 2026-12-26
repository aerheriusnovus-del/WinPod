const statusPill = document.getElementById("statusPill");
const deviceLine = document.getElementById("deviceLine");
const effectiveDelay = document.getElementById("effectiveDelay");
const pageStatusLine = document.getElementById("pageStatusLine");
const drmWarn = document.getElementById("drmWarn");
const enabledToggle = document.getElementById("enabledToggle");
const autoFollowToggle = document.getElementById("autoFollowToggle");
const siteRow = document.getElementById("siteRow");
const siteLabel = document.getElementById("siteLabel");
const siteToggle = document.getElementById("siteToggle");
const sliderTitle = document.getElementById("sliderTitle");
const sliderValue = document.getElementById("sliderValue");
const delaySlider = document.getElementById("delaySlider");

let currentHost = "";
let currentTabId = null;
let state = null;

function send(message) {
  return new Promise((resolve) => {
    chrome.runtime.sendMessage(message, (resp) => {
      if (chrome.runtime.lastError) {
        resolve(null);
        return;
      }
      resolve(resp);
    });
  });
}

function render(resp) {
  if (!resp) return;
  state = resp;
  const { prefs, delayMs, drmBlocked, pageConnected, mediaCount, activeCount, framesDrawn, kind } = resp;
  const airtoss = resp.airtoss ?? resp.winpod;

  if (airtoss.online && airtoss.active) {
    statusPill.textContent = "已连接";
    statusPill.className = "pill on";
    const calText = airtoss.calibrated_offset_ms != null ? `已校准 ${airtoss.calibrated_offset_ms} ms` : `目标 ${airtoss.latency_ms} ms`;
    deviceLine.textContent = `${airtoss.device || "HomePod"} · ${calText}`;
  } else if (airtoss.online) {
    statusPill.textContent = airtoss.status || "未连接";
    statusPill.className = "pill";
    deviceLine.textContent = "AirToss 待机中（未输出到 HomePod）";
  } else {
    statusPill.textContent = "离线";
    statusPill.className = "pill";
    deviceLine.textContent = "未检测到本机 AirToss，可在下方手动设置延迟";
  }

  effectiveDelay.textContent = `${delayMs} ms`;
  drmWarn.style.display = drmBlocked ? "block" : "none";

  const kindLabel = kind === "canvas" ? "B 站画布播放器" : "HTML5 视频";
  if (!pageConnected) {
    pageStatusLine.textContent = "页面状态：尚未挂接当前标签页（重载扩展后请按 F5 刷新视频页）";
  } else if (!mediaCount) {
    pageStatusLine.textContent = "页面状态：当前页面未检测到视频播放器";
  } else if (drmBlocked) {
    pageStatusLine.textContent = "页面状态：检测到受 DRM 保护的视频流";
  } else if (delayMs > 0 && activeCount > 0) {
    pageStatusLine.textContent = `页面状态：已接管 ${mediaCount} 个${kindLabel} · 已延迟渲染 ${framesDrawn} 帧`;
  } else {
    pageStatusLine.textContent = `页面状态：已发现 ${mediaCount} 个${kindLabel}（当前延迟 0 ms 或视频已暂停）`;
  }

  enabledToggle.checked = prefs.enabled;
  autoFollowToggle.checked = prefs.autoFollow;

  if (currentHost) {
    siteRow.style.display = "flex";
    siteLabel.textContent = `在 ${currentHost} 启用`;
    siteToggle.checked = !prefs.disabledHosts?.[currentHost];
  }

  if (prefs.autoFollow) {
    sliderTitle.textContent = "网页额外微调偏移";
    delaySlider.min = "-300";
    delaySlider.max = "500";
    delaySlider.value = String(prefs.manualOffsetMs);
    sliderValue.textContent = `${prefs.manualOffsetMs >= 0 ? "+" : ""}${prefs.manualOffsetMs} ms`;
  } else {
    sliderTitle.textContent = "手动固定画面延迟";
    delaySlider.min = "0";
    delaySlider.max = "2000";
    delaySlider.value = String(prefs.manualDelayMs);
    sliderValue.textContent = `${prefs.manualDelayMs} ms`;
  }
}

async function savePatch(patch) {
  const resp = await send({ type: "update-prefs", prefs: patch, host: currentHost });
  if (resp) render({ ...state, ...resp });
}

enabledToggle.addEventListener("change", () => savePatch({ enabled: enabledToggle.checked }));
autoFollowToggle.addEventListener("change", () => savePatch({ autoFollow: autoFollowToggle.checked }));

siteToggle.addEventListener("change", () => {
  if (!currentHost) return;
  const nextHosts = { ...(state?.prefs?.disabledHosts || {}) };
  if (siteToggle.checked) delete nextHosts[currentHost];
  else nextHosts[currentHost] = true;
  savePatch({ disabledHosts: nextHosts });
});

delaySlider.addEventListener("input", () => {
  const v = Number(delaySlider.value);
  if (state?.prefs?.autoFollow) {
    sliderValue.textContent = `${v >= 0 ? "+" : ""}${v} ms`;
    savePatch({ manualOffsetMs: v });
  } else {
    sliderValue.textContent = `${v} ms`;
    savePatch({ manualDelayMs: v });
  }
});

document.getElementById("minus10").addEventListener("click", async () => {
  const resp = await send({ type: "nudge-offset", delta: -10, host: currentHost });
  render({ ...state, ...resp });
});

document.getElementById("plus10").addEventListener("click", async () => {
  const resp = await send({ type: "nudge-offset", delta: 10, host: currentHost });
  render({ ...state, ...resp });
});

document.getElementById("resetOffset").addEventListener("click", () => {
  if (state?.prefs?.autoFollow) savePatch({ manualOffsetMs: 0 });
  else savePatch({ manualDelayMs: 200 });
});

(async () => {
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  const tab = tabs?.[0];
  currentTabId = tab?.id ?? null;
  try {
    currentHost = tab?.url && tab.url.startsWith("http") ? new URL(tab.url).hostname : "";
  } catch {
    currentHost = "";
  }
  const resp = await send({ type: "get-state", host: currentHost, tabId: currentTabId });
  render(resp);
})();
