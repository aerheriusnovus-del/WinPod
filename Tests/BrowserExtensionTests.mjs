import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const extDir = path.join(repoRoot, "BrowserExtension");

function loadScript(relPath, sandbox) {
  const code = fs.readFileSync(path.join(extDir, relPath), "utf8");
  vm.runInNewContext(code, sandbox, { filename: relPath });
}

// ---------------------------------------------------------------------------
// 1. background.js: delay range unified to 2000 ms
// ---------------------------------------------------------------------------
{
  let storageData = {
    enabled: true,
    autoFollow: true,
    manualOffsetMs: 0,
    manualDelayMs: 200,
    disabledHosts: {}
  };
  let messageListener = null;
  let badgeText = "";
  const sandbox = {
    console,
    Number,
    Math,
    Object,
    Boolean,
    String,
    Map,
    Set,
    JSON,
    AbortController,
    setTimeout,
    clearTimeout,
    setInterval: () => 1,
    clearInterval: () => {},
    fetch: async () => ({
      ok: true,
      json: async () => ({
        active: true,
        status: "正在播放",
        device: "Test HomePod",
        latency_ms: 1200,
        calibrated_offset_ms: 1200,
        effective_delay_ms: 1200
      })
    }),
    chrome: {
      storage: {
        local: {
          get: async (defaults) => ({ ...defaults, ...storageData }),
          set: async (next) => { storageData = { ...storageData, ...next }; }
        }
      },
      action: {
        setBadgeText: ({ text }) => { badgeText = text; },
        setBadgeBackgroundColor: () => {}
      },
      runtime: {
        onInstalled: { addListener: () => {} },
        onStartup: { addListener: () => {} },
        onConnect: { addListener: () => {} },
        onMessage: { addListener: (fn) => { messageListener = fn; } }
      }
    }
  };

  loadScript("background.js", sandbox);

  const sendMsg = (msg) => new Promise((resolve) => messageListener(msg, {}, resolve));

  const state1200 = await sendMsg({ type: "get-state", host: "www.bilibili.com" });
  assert.equal(state1200.delayMs, 1200, "autoFollow should preserve 1200 ms");
  assert.equal(badgeText, "1200");

  // Manual delay 1200, 2000, and clamp >2000 to 2000
  const m1200 = await sendMsg({ type: "update-prefs", prefs: { autoFollow: false, manualDelayMs: 1200 }, host: "www.youtube.com" });
  assert.equal(m1200.delayMs, 1200);
  const m2000 = await sendMsg({ type: "update-prefs", prefs: { manualDelayMs: 2000 }, host: "www.youtube.com" });
  assert.equal(m2000.delayMs, 2000);
  assert.equal(badgeText, "2000");
  const m2500 = await sendMsg({ type: "update-prefs", prefs: { manualDelayMs: 2500 }, host: "www.youtube.com" });
  assert.equal(m2500.delayMs, 2000);
  const nudged = await sendMsg({ type: "nudge-offset", delta: 10, host: "www.youtube.com" });
  assert.equal(nudged.delayMs, 2000);

  // AutoFollow + positive manualOffsetMs above 800 up to 2000
  await sendMsg({ type: "update-prefs", prefs: { autoFollow: true, manualOffsetMs: 500 }, host: "www.bilibili.com" });
  const state1700 = await sendMsg({ type: "get-state", host: "www.bilibili.com" });
  assert.equal(state1700.delayMs, 1700);
}

// ---------------------------------------------------------------------------
// 2. bilibili-webgl-hook.js: gated startup + clean restore + safe re-enable
// ---------------------------------------------------------------------------
{
  function createHookEnv(initialStored) {
    const store = new Map();
    if (initialStored !== undefined) store.set("__airtoss_sync_webgl_active", initialStored);
    const listeners = new Map();
    const calls = [];
    const origGetContext = function (type, attrs) {
      calls.push({ type, attrs });
      return { type, attrs };
    };
    function HTMLCanvasElement() {}
    HTMLCanvasElement.prototype.getContext = origGetContext;
    const windowObj = {
      localStorage: {
        getItem: (k) => (store.has(k) ? store.get(k) : null),
        setItem: (k, v) => store.set(k, String(v))
      },
      addEventListener: (name, fn) => {
        if (!listeners.has(name)) listeners.set(name, []);
        listeners.get(name).push(fn);
      },
      dispatchEvent: (ev) => {
        for (const fn of listeners.get(ev.type) || []) fn(ev);
      }
    };
    const sandbox = {
      window: windowObj,
      HTMLCanvasElement,
      CustomEvent: class CustomEvent { constructor(type, init) { this.type = type; this.detail = init?.detail; } }
    };
    loadScript("bilibili-webgl-hook.js", sandbox);
    return { windowObj, HTMLCanvasElement, origGetContext, calls };
  }

  // Default (unset): hooks webgl/webgl2, ignores 2d, restores cleanly when disabled.
  const env = createHookEnv();
  const canvas = new env.HTMLCanvasElement();
  canvas.getContext("webgl", { alpha: true });
  assert.equal(env.calls.at(-1).attrs.preserveDrawingBuffer, true);
  assert.equal(env.calls.at(-1).attrs.alpha, true);
  canvas.getContext("2d", { alpha: false });
  assert.equal(env.calls.at(-1).attrs.preserveDrawingBuffer, undefined);

  env.windowObj.dispatchEvent({ type: "airtoss-webgl-hook-state", detail: { active: false } });
  assert.equal(env.HTMLCanvasElement.prototype.getContext, env.origGetContext, "getContext must be restored when disabled");
  canvas.getContext("webgl2", { preserveDrawingBuffer: false });
  assert.equal(env.calls.at(-1).attrs.preserveDrawingBuffer, false);

  // Re-enable works cleanly.
  env.windowObj.dispatchEvent({ type: "airtoss-webgl-hook-state", detail: { active: true } });
  assert.notEqual(env.HTMLCanvasElement.prototype.getContext, env.origGetContext);
  canvas.getContext("webgl2", { preserveDrawingBuffer: false });
  assert.equal(env.calls.at(-1).attrs.preserveDrawingBuffer, true);

  // Even if another script wrapped patchedGetContext, disabling stops overriding attrs.
  const prevFn = env.HTMLCanvasElement.prototype.getContext;
  env.HTMLCanvasElement.prototype.getContext = function (t, a) { return prevFn.call(this, t, a); };
  env.windowObj.dispatchEvent({ type: "airtoss-webgl-hook-state", detail: { active: false } });
  canvas.getContext("webgl", { preserveDrawingBuffer: false });
  assert.equal(env.calls.at(-1).attrs.preserveDrawingBuffer, false);

  // Cached "0" leaves getContext untouched from the very start.
  const offEnv = createHookEnv("0");
  assert.equal(offEnv.HTMLCanvasElement.prototype.getContext, offEnv.origGetContext);
}

// ---------------------------------------------------------------------------
// 3. content.js: byte budget caps memory & downscales + emits hook state
// ---------------------------------------------------------------------------
{
  const MAX_TOTAL_BUFFER_BYTES = 256 * 1024 * 1024;
  let nowMs = 0;
  let portMsgListener = null;
  const hookEvents = [];
  const storage = new Map();
  let vfcCb = null;
  let rafCbs = [];
  let closedBitmaps = 0;
  let createdBitmaps = [];

  const videoEl = {
    tagName: "VIDEO",
    isConnected: true,
    paused: false,
    ended: false,
    readyState: 4,
    videoWidth: 1920,
    videoHeight: 1080,
    style: {
      getPropertyValue: () => "",
      getPropertyPriority: () => "",
      setProperty: () => {},
      removeProperty: () => {}
    },
    addEventListener: () => {},
    removeEventListener: () => {},
    insertAdjacentElement: () => {},
    getBoundingClientRect: () => ({ left: 0, top: 0, width: 1280, height: 720 }),
    requestVideoFrameCallback: (cb) => { vfcCb = cb; return 1; },
    cancelVideoFrameCallback: () => { vfcCb = null; }
  };
  videoEl.parentElement = {
    getBoundingClientRect: () => ({ left: 0, top: 0, width: 1280, height: 720 })
  };

  const canvasStub = {
    style: { setProperty: () => {} },
    isConnected: true,
    width: 1280,
    height: 720,
    setAttribute: () => {},
    remove: () => {},
    getContext: () => ({ fillStyle: "", fillRect: () => {}, drawImage: () => {} })
  };

  const windowObj = {
    devicePixelRatio: 1,
    localStorage: {
      getItem: (k) => storage.get(k) ?? null,
      setItem: (k, v) => storage.set(k, String(v))
    },
    addEventListener: () => {},
    dispatchEvent: (ev) => { hookEvents.push(ev); }
  };

  const sandbox = {
    console,
    Math,
    Number,
    Boolean,
    String,
    Object,
    Map,
    WeakSet,
    Array,
    performance: { now: () => nowMs },
    location: { hostname: "www.bilibili.com" },
    window: windowObj,
    document: {
      hidden: false,
      documentElement: { querySelectorAll: () => [], appendChild: () => {} },
      querySelectorAll: (sel) => (sel === "video" ? [videoEl] : []),
      addEventListener: () => {},
      createElement: () => canvasStub,
      getElementById: () => null
    },
    getComputedStyle: () => ({ objectFit: "contain", zIndex: "1" }),
    MutationObserver: class { observe() {} disconnect() {} },
    ResizeObserver: class { observe() {} disconnect() {} },
    CustomEvent: class CustomEvent { constructor(type, init) { this.type = type; this.detail = init?.detail; } },
    setTimeout,
    clearTimeout,
    setInterval: () => 1,
    clearInterval: () => {},
    requestAnimationFrame: (cb) => { rafCbs.push(cb); return rafCbs.length; },
    cancelAnimationFrame: () => {},
    createImageBitmap: async (el, opts) => {
      const w = opts?.resizeWidth ?? el.videoWidth;
      const h = opts?.resizeHeight ?? el.videoHeight;
      const bm = { width: w, height: h, closed: false, close() { if (!this.closed) { this.closed = true; closedBitmaps++; } } };
      createdBitmaps.push(bm);
      return bm;
    },
    chrome: {
      runtime: {
        id: "test-ext",
        connect: () => ({
          postMessage: () => {},
          onMessage: { addListener: (fn) => { portMsgListener = fn; } },
          onDisconnect: { addListener: () => {} },
          disconnect: () => {}
        })
      }
    }
  };

  loadScript("content.js", sandbox);
  assert.ok(portMsgListener, "content.js must connect to runtime port");

  // Activate 2000ms delay at 1080p 60fps: must downscale and never exceed 256 MiB live.
  portMsgListener({
    type: "state",
    delayMs: 2000,
    prefs: { enabled: true, autoFollow: true, disabledHosts: {} },
    airtoss: { online: true, active: true }
  });
  assert.equal(storage.get("__airtoss_sync_webgl_active"), "1");
  assert.equal(hookEvents.at(-1).detail.active, true);

  // Drive 60 frames at ~16.67ms intervals without rendering obsolete frames (worst-case retention).
  for (let i = 0; i < 60; i++) {
    nowMs = i * 16.67;
    if (vfcCb) {
      const cb = vfcCb;
      vfcCb = null;
      await cb();
    }
  }
  const liveBitmaps = createdBitmaps.filter((b) => !b.closed);
  const liveBytes = liveBitmaps.reduce((sum, b) => sum + b.width * b.height * 4, 0);
  assert.ok(liveBytes <= MAX_TOTAL_BUFFER_BYTES, `liveBytes=${liveBytes} exceeded 256 MiB`);
  assert.ok(createdBitmaps.at(-1).width < 1920, `Expected downscale at 2000ms, got width=${createdBitmaps.at(-1).width}`);

  // Drive 240fps @ 800ms burst to confirm hard byte eviction.
  createdBitmaps = [];
  portMsgListener({
    type: "state",
    delayMs: 800,
    prefs: { enabled: true, autoFollow: true, disabledHosts: {} },
    airtoss: { online: true, active: true }
  });
  for (let i = 0; i < 200; i++) {
    nowMs += 4.16;
    if (vfcCb) {
      const cb = vfcCb;
      vfcCb = null;
      await cb();
    }
  }
  const live240 = createdBitmaps.filter((b) => !b.closed);
  const liveBytes240 = live240.reduce((sum, b) => sum + b.width * b.height * 4, 0);
  assert.ok(liveBytes240 <= MAX_TOTAL_BUFFER_BYTES, `240fps liveBytes=${liveBytes240} exceeded 256 MiB`);
  assert.ok(closedBitmaps > 0, "Expected obsolete/over-budget bitmaps to be closed");

  // Disable sync: must signal WebGL hook off and close all live bitmaps.
  portMsgListener({
    type: "state",
    delayMs: 0,
    prefs: { enabled: false, autoFollow: true, disabledHosts: {} },
    airtoss: { online: true, active: true }
  });
  assert.equal(storage.get("__airtoss_sync_webgl_active"), "0");
  assert.equal(hookEvents.at(-1).detail.active, false);
  assert.equal(createdBitmaps.filter((b) => !b.closed).length, 0, "All bitmaps must close when sync disabled");

  // Verify 1080p @ 60fps @ 240ms stays full 1920x1080.
  createdBitmaps = [];
  portMsgListener({
    type: "state",
    delayMs: 240,
    prefs: { enabled: true, autoFollow: true, disabledHosts: {} },
    airtoss: { online: true, active: true }
  });
  for (let i = 0; i < 12; i++) {
    nowMs += 16.67;
    if (vfcCb) {
      const cb = vfcCb;
      vfcCb = null;
      await cb();
    }
  }
  assert.equal(createdBitmaps.at(-1).width, 1920, "240ms 1080p@60fps should stay native 1920 width");
  assert.equal(createdBitmaps.at(-1).height, 1080, "240ms 1080p@60fps should stay native 1080 height");
}

console.log("BrowserExtensionTests passed (range=2000ms, WebGL hook gate/restore, 256MiB byte budget)");
