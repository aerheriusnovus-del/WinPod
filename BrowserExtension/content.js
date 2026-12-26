(() => {
  if (window.__airtossSyncInjected) return;
  window.__airtossSyncInjected = true;

  let port = null;
  let reconnectTimer = null;
  let scanTimer = null;
  let pollInterval = null;
  let desiredDelayMs = 0;
  let hudTimer = null;
  const controllers = new Map();
  const observedRoots = new WeakSet();

  const MAX_TOTAL_BUFFER_BYTES = 256 * 1024 * 1024;
  const MIN_PER_MEDIA_BUDGET_BYTES = 32 * 1024 * 1024;
  const BYTES_PER_PIXEL = 4;
  const MAX_QUEUE_FRAMES = 240;
  const WEBGL_HOOK_STORAGE_KEY = "__airtoss_sync_webgl_active";
  const WEBGL_HOOK_EVENT = "airtoss-webgl-hook-state";
  const IS_BILIBILI = /(^|\.)bilibili\.com$/i.test(location.hostname || "");

  function estimateBitmapBytes(w, h) {
    return Math.max(0, (w | 0) * (h | 0) * BYTES_PER_PIXEL);
  }

  function computeCaptureDimensions(sw, sh, delayMs, estimatedFps, budgetBytes) {
    const baseW = sw > 1920 ? 1920 : Math.max(2, sw | 0);
    const baseH = sw > 1920
      ? Math.max(2, Math.round((1920 * sh) / sw))
      : Math.max(2, sh | 0);
    const fps = Math.min(240, Math.max(15, Number(estimatedFps) || 60));
    const targetFrames = Math.max(4, Math.ceil((Math.max(0, delayMs) / 1000) * fps) + 4);
    const safeBudget = Math.max(MIN_PER_MEDIA_BUDGET_BYTES, Number(budgetBytes) || MAX_TOTAL_BUFFER_BYTES);
    const maxBytesPerFrame = Math.max(160 * 90 * BYTES_PER_PIXEL, Math.floor(safeBudget / targetFrames));
    const baseBytes = estimateBitmapBytes(baseW, baseH);
    if (baseBytes <= maxBytesPerFrame) {
      return { width: baseW, height: baseH, resize: baseW !== sw || baseH !== sh };
    }
    const scale = Math.sqrt(maxBytesPerFrame / baseBytes);
    const width = Math.max(160, Math.floor((baseW * scale) / 2) * 2);
    const height = Math.max(90, Math.floor((baseH * scale) / 2) * 2);
    return { width, height, resize: width !== sw || height !== sh };
  }

  function updateWebglHookState(active) {
    if (!IS_BILIBILI) return;
    const enabled = Boolean(active);
    try {
      window.localStorage?.setItem(WEBGL_HOOK_STORAGE_KEY, enabled ? "1" : "0");
    } catch {}
    try {
      window.dispatchEvent(new CustomEvent(WEBGL_HOOK_EVENT, { detail: { active: enabled } }));
    } catch {}
  }

  function isExtensionAlive() {
    try {
      return typeof chrome !== "undefined" && Boolean(chrome.runtime?.id);
    } catch {
      return false;
    }
  }

  function showHud(text) {
    let hud = document.getElementById("airtoss-sync-hud");
    if (!hud) {
      hud = document.createElement("div");
      hud.id = "airtoss-sync-hud";
      Object.assign(hud.style, {
        position: "fixed",
        top: "20px",
        right: "20px",
        zIndex: "2147483647",
        padding: "8px 14px",
        borderRadius: "8px",
        background: "rgba(20, 22, 28, 0.88)",
        color: "#F4F6FA",
        fontSize: "13px",
        fontFamily: "Microsoft YaHei UI, Segoe UI, sans-serif",
        boxShadow: "0 4px 16px rgba(0, 0, 0, 0.35)",
        pointerEvents: "none",
        transition: "opacity 160ms ease"
      });
      document.documentElement.appendChild(hud);
    }
    hud.textContent = text;
    hud.style.opacity = "1";
    clearTimeout(hudTimer);
    hudTimer = setTimeout(() => {
      if (hud) hud.style.opacity = "0";
    }, 1300);
  }

  class MediaDelayer {
    constructor(el, kind) {
      this.el = el;
      this.kind = kind; // "video" | "canvas"
      this.hostEl = kind === "canvas" ? (el.closest?.("bwp-video, .bpx-player-video-wrap") || el.getRootNode?.().host || null) : null;
      this.queue = [];
      this.queueBytes = 0;
      this.lastCaptureTs = 0;
      this.estimatedFps = 60;
      this.canvas = null;
      this.ctx = null;
      this.delayMs = 0;
      this.active = false;
      this.drmBlocked = false;
      this.capturing = false;
      this.hiddenSource = false;
      this.originalOpacity = null;
      this.originalOpacityPriority = "";
      this.objectFit = "contain";
      this.lastBoundsCheck = 0;
      this.lastDrawn = null;
      this.framesDrawn = 0;
      this.captureMode = null;
      this.captureHandle = null;
      this.rafHandle = null;
      this.resizeObserver = null;

      this.onStopEvent = () => {
        this.resetStream();
        if (this.kind === "video") this.syncState();
      };
      this.onPlayEvent = () => this.syncState();

      if (this.kind === "video") {
        el.addEventListener("pause", this.onStopEvent);
        el.addEventListener("seeking", this.onStopEvent);
        el.addEventListener("ended", this.onStopEvent);
        el.addEventListener("emptied", this.onStopEvent);
        el.addEventListener("play", this.onPlayEvent);
        el.addEventListener("playing", this.onPlayEvent);
        el.addEventListener("loadeddata", this.onPlayEvent);
      } else if (this.hostEl) {
        this.hostEl.addEventListener("pause", this.onStopEvent);
        this.hostEl.addEventListener("seeking", this.onStopEvent);
        this.hostEl.addEventListener("play", this.onPlayEvent);
        this.hostEl.addEventListener("playing", this.onPlayEvent);
      }
    }

    setDelay(ms) {
      this.delayMs = Math.max(0, ms | 0);
      if (this.delayMs === 0) {
        this.stop();
      } else {
        this.syncState();
      }
    }

    isReadyAndPlaying() {
      if (this.drmBlocked || this.delayMs <= 0 || document.hidden) return false;
      if (this.kind === "video") {
        return !this.el.paused && !this.el.ended && this.el.readyState >= 2;
      }
      if (this.hostEl && typeof this.hostEl.paused === "boolean" && this.hostEl.paused) {
        return false;
      }
      return this.el.width > 0 && this.el.height > 0;
    }

    syncState() {
      if (!this.isReadyAndPlaying()) {
        this.stop();
        return;
      }
      if (!this.active) {
        this.start();
      }
    }

    ensureCanvas() {
      if (this.canvas && this.canvas.isConnected) return;
      const parent = this.el.parentElement || this.el.parentNode;
      if (!parent) return;

      const canvas = document.createElement("canvas");
      canvas.setAttribute("data-airtoss-sync", "1");
      Object.assign(canvas.style, {
        position: "absolute",
        pointerEvents: "none",
        background: "transparent",
        display: "none"
      });
      this.el.insertAdjacentElement("afterend", canvas);
      this.canvas = canvas;
      this.ctx = canvas.getContext("2d", { alpha: false });
      this.resizeObserver = new ResizeObserver(() => this.syncCanvasBounds());
      this.resizeObserver.observe(this.el);
      this.syncCanvasBounds();
    }

    syncCanvasBounds() {
      if (!this.canvas || !this.el.isConnected) return;
      const vRect = this.el.getBoundingClientRect();
      const parent = this.canvas.offsetParent || this.el.parentElement;
      if (!parent || vRect.width <= 0 || vRect.height <= 0) return;
      const pRect = parent.getBoundingClientRect();

      const vStyle = getComputedStyle(this.el);
      this.objectFit = vStyle.objectFit || "contain";
      this.lastBoundsCheck = performance.now();
      this.canvas.style.setProperty("left", `${vRect.left - pRect.left}px`, "important");
      this.canvas.style.setProperty("top", `${vRect.top - pRect.top}px`, "important");
      this.canvas.style.setProperty("width", `${vRect.width}px`, "important");
      this.canvas.style.setProperty("height", `${vRect.height}px`, "important");
      const baseZ = Number(vStyle.zIndex);
      this.canvas.style.setProperty("z-index", Number.isFinite(baseZ) ? String(baseZ + 1) : "2", "important");

      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      const targetW = Math.max(2, Math.round(vRect.width * dpr));
      const targetH = Math.max(2, Math.round(vRect.height * dpr));
      if (this.canvas.width !== targetW || this.canvas.height !== targetH) {
        this.canvas.width = targetW;
        this.canvas.height = targetH;
      }
    }

    hideOriginalSource() {
      if (this.hiddenSource) return;
      this.originalOpacity = this.el.style.getPropertyValue("opacity");
      this.originalOpacityPriority = this.el.style.getPropertyPriority("opacity");
      // Keep non-zero opacity (0.001) so Chromium does not treat the video as occluded and throttle frame decoding.
      this.el.style.setProperty("opacity", "0.001", "important");
      this.hiddenSource = true;
    }

    restoreOriginalSource() {
      if (!this.hiddenSource) return;
      if (this.originalOpacity) {
        this.el.style.setProperty("opacity", this.originalOpacity, this.originalOpacityPriority || "");
      } else {
        this.el.style.removeProperty("opacity");
      }
      this.hiddenSource = false;
    }

    flushQueue() {
      while (this.queue.length > 0) {
        const entry = this.queue.shift();
        try { entry.bitmap.close(); } catch {}
      }
      this.queueBytes = 0;
      this.lastCaptureTs = 0;
      this.lastDrawn = null;
    }

    resetStream() {
      this.flushQueue();
      if (this.canvas) this.canvas.style.setProperty("display", "none", "important");
      this.restoreOriginalSource();
    }

    start() {
      if (this.active || this.drmBlocked) return;
      this.ensureCanvas();
      if (!this.canvas || !this.ctx) return;
      this.active = true;
      this.scheduleCapture();
      this.scheduleRender();
    }

    stop() {
      if (!this.active && this.queue.length === 0 && !this.hiddenSource) return;
      this.active = false;
      if (this.captureHandle !== null) {
        if (this.captureMode === "vfc" && typeof this.el.cancelVideoFrameCallback === "function") {
          this.el.cancelVideoFrameCallback(this.captureHandle);
        } else {
          cancelAnimationFrame(this.captureHandle);
        }
        this.captureHandle = null;
      }
      if (this.rafHandle !== null) {
        cancelAnimationFrame(this.rafHandle);
        this.rafHandle = null;
      }
      this.resetStream();
    }

    destroy() {
      this.stop();
      if (this.kind === "video") {
        this.el.removeEventListener("pause", this.onStopEvent);
        this.el.removeEventListener("seeking", this.onStopEvent);
        this.el.removeEventListener("ended", this.onStopEvent);
        this.el.removeEventListener("emptied", this.onStopEvent);
        this.el.removeEventListener("play", this.onPlayEvent);
        this.el.removeEventListener("playing", this.onPlayEvent);
        this.el.removeEventListener("loadeddata", this.onPlayEvent);
      } else if (this.hostEl) {
        this.hostEl.removeEventListener("pause", this.onStopEvent);
        this.hostEl.removeEventListener("seeking", this.onStopEvent);
        this.hostEl.removeEventListener("play", this.onPlayEvent);
        this.hostEl.removeEventListener("playing", this.onPlayEvent);
      }
      this.resizeObserver?.disconnect();
      this.canvas?.remove();
      this.canvas = null;
      this.ctx = null;
    }

    scheduleCapture() {
      if (!this.active) return;
      const step = async () => {
        if (!this.active) return;
        await this.captureFrame();
        if (this.active) this.scheduleCapture();
      };
      if (this.kind === "video" && typeof this.el.requestVideoFrameCallback === "function") {
        this.captureMode = "vfc";
        this.captureHandle = this.el.requestVideoFrameCallback(step);
      } else {
        this.captureMode = "raf";
        this.captureHandle = requestAnimationFrame(step);
      }
    }

    getBudgetBytes() {
      let activeControllers = 0;
      for (const ctrl of controllers.values()) {
        if (ctrl.active) activeControllers++;
      }
      const divisor = Math.max(1, activeControllers);
      return Math.max(MIN_PER_MEDIA_BUDGET_BYTES, Math.floor(MAX_TOTAL_BUFFER_BYTES / divisor));
    }

    async captureFrame() {
      if (this.capturing) return;
      const sw = this.kind === "video" ? this.el.videoWidth : this.el.width;
      const sh = this.kind === "video" ? this.el.videoHeight : this.el.height;
      if (sw === 0 || sh === 0) return;
      if (this.kind === "video" && this.el.readyState < 2) return;

      this.capturing = true;
      const capturedAt = performance.now();
      if (this.lastCaptureTs > 0) {
        const dt = capturedAt - this.lastCaptureTs;
        if (dt >= 3 && dt <= 250) {
          const instFps = 1000 / dt;
          this.estimatedFps = Math.min(240, Math.max(15, this.estimatedFps * 0.8 + instFps * 0.2));
        }
      }
      this.lastCaptureTs = capturedAt;
      try {
        const budgetBytes = this.getBudgetBytes();
        const target = computeCaptureDimensions(sw, sh, this.delayMs, this.estimatedFps, budgetBytes);
        const bitmap = target.resize
          ? await createImageBitmap(this.el, {
              resizeWidth: target.width,
              resizeHeight: target.height,
              resizeQuality: "medium"
            })
          : await createImageBitmap(this.el);

        if (!this.active) {
          bitmap.close();
          return;
        }
        const bytes = estimateBitmapBytes(bitmap.width || target.width, bitmap.height || target.height);
        this.queue.push({ time: capturedAt, bitmap, bytes });
        this.queueBytes += bytes;
        const maxQueue = Math.min(MAX_QUEUE_FRAMES, Math.max(16, Math.ceil((this.delayMs / 1000) * Math.max(60, this.estimatedFps)) + 16));
        while (this.queue.length > 1 && (this.queueBytes > budgetBytes || this.queue.length > maxQueue)) {
          const evicted = this.queue.shift();
          this.queueBytes = Math.max(0, this.queueBytes - (evicted.bytes || 0));
          try { evicted.bitmap.close(); } catch {}
        }
      } catch (err) {
        if (err && (err.name === "SecurityError" || err.name === "NotSupportedError")) {
          this.drmBlocked = true;
          notifyTelemetry();
          this.stop();
        }
      } finally {
        this.capturing = false;
      }
    }

    scheduleRender() {
      if (!this.active) return;
      this.rafHandle = requestAnimationFrame(() => {
        this.renderFrame();
        if (this.active) this.scheduleRender();
      });
    }

    renderFrame() {
      if (!this.active || !this.canvas || !this.ctx) return;
      if (this.queue.length === 0) return;

      const targetTime = performance.now() - this.delayMs;
      if (this.queue[0].time > targetTime) return;

      while (this.queue.length >= 2 && this.queue[1].time <= targetTime) {
        const obsolete = this.queue.shift();
        this.queueBytes = Math.max(0, this.queueBytes - (obsolete.bytes || 0));
        try { obsolete.bitmap.close(); } catch {}
      }

      const current = this.queue[0];
      if (!current || current === this.lastDrawn) return;
      this.lastDrawn = current;

      this.canvas.style.setProperty("display", "block", "important");
      const now = performance.now();
      if (!this.canvas.width || !this.canvas.height || now - this.lastBoundsCheck >= 500) {
        this.syncCanvasBounds();
      }
      const cw = this.canvas.width;
      const ch = this.canvas.height;
      const bw = current.bitmap.width;
      const bh = current.bitmap.height;
      if (cw <= 0 || ch <= 0 || bw <= 0 || bh <= 0) return;

      const fit = this.objectFit;
      const scale = fit === "cover" ? Math.max(cw / bw, ch / bh) : Math.min(cw / bw, ch / bh);
      const dw = bw * scale;
      const dh = bh * scale;
      const dx = (cw - dw) / 2;
      const dy = (ch - dh) / 2;

      this.ctx.fillStyle = "#000";
      this.ctx.fillRect(0, 0, cw, ch);
      this.ctx.drawImage(current.bitmap, dx, dy, dw, dh);
      this.hideOriginalSource();
      this.framesDrawn++;
    }
  }

  function findMediaTargets(root, out) {
    if (!root) return;
    if (root.querySelectorAll) {
      for (const video of root.querySelectorAll("video")) {
        out.set(video, "video");
      }
      for (const bwp of root.querySelectorAll("bwp-video, .bpx-player-video-wrap")) {
        const searchRoot = bwp.shadowRoot || bwp;
        const hasVideo = searchRoot.querySelector?.("video");
        if (!hasVideo) {
          for (const c of searchRoot.querySelectorAll("canvas:not([data-airtoss-sync])")) {
            out.set(c, "canvas");
          }
        }
      }
      for (const hostEl of root.querySelectorAll("*")) {
        if (hostEl.shadowRoot) {
          observeRoot(hostEl.shadowRoot);
          findMediaTargets(hostEl.shadowRoot, out);
        }
      }
    }
  }

  function snapshotTelemetry() {
    let activeCount = 0;
    let framesDrawn = 0;
    let drmBlocked = false;
    let kind = "";
    for (const ctrl of controllers.values()) {
      if (ctrl.active) activeCount++;
      framesDrawn += ctrl.framesDrawn;
      if (ctrl.drmBlocked) drmBlocked = true;
      if (!kind) kind = ctrl.kind;
    }
    return {
      host: location.hostname,
      mediaCount: controllers.size,
      activeCount,
      framesDrawn,
      kind,
      drmBlocked
    };
  }

  function notifyTelemetry() {
    try {
      port?.postMessage({ type: "telemetry", ...snapshotTelemetry() });
    } catch {}
  }

  function connectPort() {
    if (port || !isExtensionAlive()) return;
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
    try {
      port = chrome.runtime.connect({ name: "airtoss-video" });
      port.postMessage({ type: "hello", ...snapshotTelemetry() });
      port.onMessage.addListener((msg) => {
        if (msg?.type === "state") {
          desiredDelayMs = Number(msg.delayMs) || 0;
          const appStatus = msg.airtoss ?? msg.winpod;
          const hookActive = Boolean(
            msg.prefs?.enabled &&
            !(location.hostname && msg.prefs?.disabledHosts?.[location.hostname]) &&
            (!msg.prefs?.autoFollow || (appStatus?.online && appStatus?.active))
          );
          updateWebglHookState(hookActive);
          for (const ctrl of controllers.values()) {
            ctrl.setDelay(desiredDelayMs);
          }
          notifyTelemetry();
        }
      });
      port.onDisconnect.addListener(() => {
        port = null;
        if (!isExtensionAlive()) {
          shutdown();
          return;
        }
        if (controllers.size > 0 && !reconnectTimer) {
          reconnectTimer = setTimeout(connectPort, 1500);
        }
      });
    } catch {
      port = null;
    }
  }

  function scanMedia() {
    if (!isExtensionAlive()) {
      shutdown();
      return;
    }
    const found = new Map();
    findMediaTargets(document, found);

    let changed = false;
    for (const [el, ctrl] of controllers.entries()) {
      if (!found.has(el) || !el.isConnected) {
        ctrl.destroy();
        controllers.delete(el);
        changed = true;
      }
    }
    for (const [el, kind] of found.entries()) {
      if (!controllers.has(el)) {
        const ctrl = new MediaDelayer(el, kind);
        controllers.set(el, ctrl);
        ctrl.setDelay(desiredDelayMs);
        changed = true;
      }
    }
    if (controllers.size > 0) {
      connectPort();
      if (changed) notifyTelemetry();
    }
  }

  function scheduleScan(delay = 250) {
    if (scanTimer || !isExtensionAlive()) return;
    scanTimer = setTimeout(() => {
      scanTimer = null;
      scanMedia();
    }, delay);
  }

  function nodeMayContainMedia(node) {
    if (!node || node.nodeType !== 1) return false;
    const tag = node.tagName;
    if (tag === "VIDEO" || tag === "CANVAS" || tag === "BWP-VIDEO") return true;
    if (node.shadowRoot) return true;
    if (node.classList?.contains("bpx-player-video-wrap")) return true;
    return Boolean(node.querySelector?.("video, canvas, bwp-video, .bpx-player-video-wrap"));
  }

  function observeRoot(root) {
    if (!root || observedRoots.has(root)) return;
    observedRoots.add(root);
    const observer = new MutationObserver((mutations) => {
      let relevant = false;
      for (const m of mutations) {
        for (const removed of m.removedNodes) {
          if (controllers.has(removed) || nodeMayContainMedia(removed)) {
            relevant = true;
            break;
          }
        }
        if (relevant) break;
        for (const added of m.addedNodes) {
          if (nodeMayContainMedia(added)) {
            relevant = true;
            break;
          }
        }
        if (relevant) break;
      }
      if (relevant) scheduleScan(200);
    });
    observer.observe(root, { childList: true, subtree: true });
  }

  function syncAllBounds() {
    for (const ctrl of controllers.values()) {
      if (ctrl.active) ctrl.syncCanvasBounds();
    }
  }

  function shutdown() {
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
    clearTimeout(scanTimer);
    scanTimer = null;
    if (pollInterval) {
      clearInterval(pollInterval);
      pollInterval = null;
    }
    for (const ctrl of controllers.values()) {
      ctrl.destroy();
    }
    controllers.clear();
    updateWebglHookState(false);
    if (port) {
      try { port.disconnect(); } catch {}
      port = null;
    }
  }

  function ensurePollLoop() {
    if (pollInterval || !isExtensionAlive()) return;
    pollInterval = setInterval(() => {
      if (!isExtensionAlive()) {
        shutdown();
        return;
      }
      if (document.hidden) return;
      scanMedia();
      if (port && controllers.size > 0) notifyTelemetry();
    }, 1500);
  }

  document.addEventListener("visibilitychange", () => {
    for (const ctrl of controllers.values()) {
      ctrl.syncState();
    }
  });
  window.addEventListener("resize", syncAllBounds);
  document.addEventListener("fullscreenchange", syncAllBounds);
  window.addEventListener("pagehide", shutdown);
  window.addEventListener("pageshow", () => {
    if (isExtensionAlive()) {
      scanMedia();
      ensurePollLoop();
    }
  });

  window.addEventListener("keydown", (e) => {
    if (e.defaultPrevented || !isExtensionAlive()) return;
    if (!e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
    if (e.code !== "BracketLeft" && e.code !== "BracketRight") return;
    if (e.target && (/^(INPUT|TEXTAREA|SELECT)$/i.test(e.target.tagName) || e.target.isContentEditable)) return;
    if (controllers.size === 0) return;
    e.preventDefault();
    const delta = e.code === "BracketLeft" ? -10 : 10;
    try {
      chrome.runtime.sendMessage({ type: "nudge-offset", delta, host: location.hostname }, (resp) => {
        if (chrome.runtime.lastError || !resp) return;
        showHud(`AirToss 画面延迟：${resp.delayMs} ms`);
      });
    } catch {}
  });

  observeRoot(document.documentElement);
  scanMedia();
  ensurePollLoop();
})();
