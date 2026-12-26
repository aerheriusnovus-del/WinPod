const STATUS_URL = "http://127.0.0.1:47891/status";
const POLL_MS = 1500;
const MAX_DELAY_MS = 2000;

const DEFAULT_PREFS = {
  enabled: true,
  autoFollow: true,
  manualOffsetMs: 0,
  manualDelayMs: 200,
  disabledHosts: {}
};

let prefs = { ...DEFAULT_PREFS, disabledHosts: {} };
let airtossStatus = {
  online: false,
  active: false,
  status: "未检测到 AirToss",
  device: "",
  latency_ms: 0,
  calibrated_offset_ms: null,
  effective_delay_ms: 0
};

const ports = new Map();
let pollTimer = null;
let currentPollPromise = null;
let hasPolled = false;
let prefsLoadPromise = null;

function ensurePrefsLoaded() {
  if (!prefsLoadPromise) {
    prefsLoadPromise = (async () => {
      const saved = await chrome.storage.local.get(DEFAULT_PREFS);
      prefs = {
        enabled: Boolean(saved.enabled),
        autoFollow: Boolean(saved.autoFollow),
        manualOffsetMs: Number.isFinite(saved.manualOffsetMs) ? saved.manualOffsetMs : 0,
        manualDelayMs: Number.isFinite(saved.manualDelayMs) ? saved.manualDelayMs : 200,
        disabledHosts: saved.disabledHosts && typeof saved.disabledHosts === "object" ? saved.disabledHosts : {}
      };
    })();
  }
  return prefsLoadPromise;
}

function clamp(v, min, max) {
  return Math.max(min, Math.min(max, Math.round(v)));
}

function computeDelayForHost(host) {
  if (!prefs.enabled) return 0;
  if (host && prefs.disabledHosts[host]) return 0;
  if (prefs.autoFollow) {
    if (!airtossStatus.online || !airtossStatus.active) return 0;
    const base = airtossStatus.effective_delay_ms ?? 0;
    return clamp(base + prefs.manualOffsetMs, 0, MAX_DELAY_MS);
  }
  return clamp(prefs.manualDelayMs, 0, MAX_DELAY_MS);
}

function updateBadge() {
  let badgeDelay = 0;
  if (prefs.enabled) {
    if (prefs.autoFollow) {
      badgeDelay = airtossStatus.online && airtossStatus.active
        ? clamp((airtossStatus.effective_delay_ms ?? 0) + prefs.manualOffsetMs, 0, MAX_DELAY_MS)
        : 0;
    } else {
      badgeDelay = clamp(prefs.manualDelayMs, 0, MAX_DELAY_MS);
    }
  }
  const text = badgeDelay > 0 ? String(badgeDelay) : "";
  chrome.action.setBadgeText({ text });
  chrome.action.setBadgeBackgroundColor({ color: badgeDelay > 0 ? "#2FAE94" : "#6B7280" });
}

function pushStateToPort(port, meta) {
  try {
    port.postMessage({
      type: "state",
      delayMs: computeDelayForHost(meta.host),
      prefs,
      airtoss: airtossStatus
    });
  } catch {
    ports.delete(port);
  }
}

function broadcastState() {
  updateBadge();
  for (const [port, meta] of ports.entries()) {
    pushStateToPort(port, meta);
  }
}

async function pollAirToss() {
  if (currentPollPromise) return currentPollPromise;
  currentPollPromise = (async () => {
    try {
      await ensurePrefsLoaded();
      const controller = new AbortController();
      const timer = setTimeout(() => controller.abort(), 900);
      try {
        const resp = await fetch(STATUS_URL, { cache: "no-store", signal: controller.signal });
        if (!resp.ok) throw new Error("HTTP " + resp.status);
        const data = await resp.json();
        airtossStatus = {
          online: true,
          active: Boolean(data.active),
          status: data.status || "就绪",
          device: data.device || "",
          latency_ms: Number(data.latency_ms) || 0,
          calibrated_offset_ms: data.calibrated_offset_ms ?? null,
          effective_delay_ms: Number(data.effective_delay_ms) || 0
        };
      } finally {
        clearTimeout(timer);
      }
    } catch {
      airtossStatus = {
        online: false,
        active: false,
        status: "未运行 AirToss",
        device: "",
        latency_ms: 0,
        calibrated_offset_ms: null,
        effective_delay_ms: 0
      };
    } finally {
      hasPolled = true;
      currentPollPromise = null;
      broadcastState();
    }
  })();
  return currentPollPromise;
}

function ensurePolling() {
  if (ports.size > 0 && !pollTimer) {
    pollAirToss();
    pollTimer = setInterval(pollAirToss, POLL_MS);
  } else if (ports.size === 0 && pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
}

function summarizeTabTelemetry(tabId) {
  let pageConnected = false;
  let mediaCount = 0;
  let activeCount = 0;
  let framesDrawn = 0;
  let drmBlocked = false;
  let kind = "";

  for (const [port, meta] of ports.entries()) {
    if (Number.isInteger(tabId) && port.sender?.tab?.id !== tabId) continue;
    pageConnected = true;
    mediaCount += meta.mediaCount || 0;
    activeCount += meta.activeCount || 0;
    framesDrawn += meta.framesDrawn || 0;
    if (meta.drmBlocked) drmBlocked = true;
    if (!kind && meta.kind) kind = meta.kind;
  }

  return { pageConnected, mediaCount, activeCount, framesDrawn, drmBlocked, kind };
}

chrome.runtime.onInstalled.addListener(async () => {
  await ensurePrefsLoaded();
  await pollAirToss();
});

chrome.runtime.onStartup.addListener(async () => {
  await ensurePrefsLoaded();
  await pollAirToss();
});

chrome.runtime.onConnect.addListener((port) => {
  if (port.name !== "airtoss-video") return;

  const meta = {
    host: "",
    mediaCount: 0,
    activeCount: 0,
    framesDrawn: 0,
    kind: "",
    drmBlocked: false
  };
  ports.set(port, meta);

  // Attach listeners synchronously before any await so the initial "hello" message is never missed.
  port.onMessage.addListener((msg) => {
    if (msg?.type === "hello") {
      meta.host = typeof msg.host === "string" ? msg.host : "";
      meta.mediaCount = Number(msg.mediaCount) || 0;
      meta.activeCount = Number(msg.activeCount) || 0;
      meta.framesDrawn = Number(msg.framesDrawn) || 0;
      meta.kind = typeof msg.kind === "string" ? msg.kind : "";
      meta.drmBlocked = Boolean(msg.drmBlocked);
      ensurePrefsLoaded().then(async () => {
        if (!hasPolled) await pollAirToss();
        if (ports.has(port)) pushStateToPort(port, meta);
      });
    } else if (msg?.type === "telemetry") {
      meta.mediaCount = Number(msg.mediaCount) || 0;
      meta.activeCount = Number(msg.activeCount) || 0;
      meta.framesDrawn = Number(msg.framesDrawn) || 0;
      meta.kind = typeof msg.kind === "string" ? msg.kind : meta.kind;
      meta.drmBlocked = Boolean(msg.drmBlocked);
    } else if (msg?.type === "drm-status") {
      meta.drmBlocked = Boolean(msg.blocked);
    }
  });

  port.onDisconnect.addListener(() => {
    ports.delete(port);
    ensurePolling();
  });

  ensurePrefsLoaded().then(async () => {
    if (!hasPolled) await pollAirToss();
    if (ports.has(port)) {
      pushStateToPort(port, meta);
      ensurePolling();
    }
  });
});

chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  (async () => {
    await ensurePrefsLoaded();
    if (msg?.type === "get-state") {
      await pollAirToss();
      const host = typeof msg.host === "string" ? msg.host : "";
      const telemetry = summarizeTabTelemetry(msg.tabId);
      sendResponse({
        prefs,
        airtoss: airtossStatus,
        delayMs: computeDelayForHost(host),
        ...telemetry
      });
      return;
    }

    if (msg?.type === "update-prefs") {
      const next = msg.prefs || {};
      if (typeof next.enabled === "boolean") prefs.enabled = next.enabled;
      if (typeof next.autoFollow === "boolean") prefs.autoFollow = next.autoFollow;
      if (Number.isFinite(next.manualOffsetMs)) prefs.manualOffsetMs = clamp(next.manualOffsetMs, -300, 500);
      if (Number.isFinite(next.manualDelayMs)) prefs.manualDelayMs = clamp(next.manualDelayMs, 0, MAX_DELAY_MS);
      if (next.disabledHosts && typeof next.disabledHosts === "object") prefs.disabledHosts = next.disabledHosts;
      await chrome.storage.local.set(prefs);
      broadcastState();
      const host = typeof msg.host === "string" ? msg.host : "";
      sendResponse({ prefs, airtoss: airtossStatus, delayMs: computeDelayForHost(host) });
      return;
    }

    if (msg?.type === "nudge-offset") {
      const delta = Number(msg.delta) || 0;
      if (prefs.autoFollow) {
        prefs.manualOffsetMs = clamp(prefs.manualOffsetMs + delta, -300, 500);
      } else {
        prefs.manualDelayMs = clamp(prefs.manualDelayMs + delta, 0, MAX_DELAY_MS);
      }
      await chrome.storage.local.set(prefs);
      broadcastState();
      const host = typeof msg.host === "string" ? msg.host : "";
      sendResponse({ delayMs: computeDelayForHost(host), prefs });
    }
  })();
  return true;
});
