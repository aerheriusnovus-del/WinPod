(() => {
  if (window.__winpodWebglHooked) return;
  window.__winpodWebglHooked = true;

  const origGetContext = HTMLCanvasElement.prototype.getContext;
  HTMLCanvasElement.prototype.getContext = function (type, attrs) {
    if (type === "webgl" || type === "webgl2" || type === "experimental-webgl") {
      const merged = attrs && typeof attrs === "object"
        ? { ...attrs, preserveDrawingBuffer: true }
        : { preserveDrawingBuffer: true };
      return origGetContext.call(this, type, merged);
    }
    return origGetContext.call(this, type, attrs);
  };
})();
