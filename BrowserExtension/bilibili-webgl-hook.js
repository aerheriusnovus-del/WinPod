(() => {
  if (window.__airtossWebglHooked) return;
  window.__airtossWebglHooked = true;

  const STORAGE_KEY = "__airtoss_sync_webgl_active";
  const STATE_EVENT = "airtoss-webgl-hook-state";
  const origGetContext = HTMLCanvasElement.prototype.getContext;
  let hookActive = true;

  try {
    if (window.localStorage?.getItem(STORAGE_KEY) === "0") {
      hookActive = false;
    }
  } catch {}

  function patchedGetContext(type, attrs) {
    if (hookActive && (type === "webgl" || type === "webgl2" || type === "experimental-webgl")) {
      const merged = attrs && typeof attrs === "object"
        ? { ...attrs, preserveDrawingBuffer: true }
        : { preserveDrawingBuffer: true };
      return origGetContext.call(this, type, merged);
    }
    return origGetContext.call(this, type, attrs);
  }

  function applyHookState(active) {
    hookActive = Boolean(active);
    if (hookActive) {
      if (HTMLCanvasElement.prototype.getContext === origGetContext) {
        HTMLCanvasElement.prototype.getContext = patchedGetContext;
      }
    } else if (HTMLCanvasElement.prototype.getContext === patchedGetContext) {
      HTMLCanvasElement.prototype.getContext = origGetContext;
    }
  }

  applyHookState(hookActive);

  window.addEventListener(STATE_EVENT, (ev) => {
    applyHookState(ev?.detail?.active);
  });
})();
