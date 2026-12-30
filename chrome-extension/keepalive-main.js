(() => {
  "use strict";

  // 0) Lock window title on dedicated stealth voice backend (#voice-bridge) so Win32 cloaker identifies it instantly
  if (location.hash && location.hash.includes("voice-bridge") && !window.__asvbTitleLocked) {
    window.__asvbTitleLocked = true;
    const STEALTH_TITLE = "ASVB_STEALTH_VOICE_BACKEND";
    const nativeTitleDesc = Object.getOwnPropertyDescriptor(Document.prototype, "title");
    const enforceTitle = () => {
      try {
        if (nativeTitleDesc?.set) {
          if (nativeTitleDesc.get?.call(document) !== STEALTH_TITLE) {
            nativeTitleDesc.set.call(document, STEALTH_TITLE);
          }
        } else {
          const el = document.querySelector("title");
          if (el && el.textContent !== STEALTH_TITLE) el.textContent = STEALTH_TITLE;
        }
      } catch (_) {}
    };
    enforceTitle();
    try {
      Object.defineProperty(document, "title", {
        configurable: true,
        get: () => STEALTH_TITLE,
        set: () => { enforceTitle(); },
      });
    } catch (_) {}
    const mo = new MutationObserver(enforceTitle);
    const startObs = () => {
      enforceTitle();
      try {
        mo.observe(document.head || document.documentElement, {
          childList: true,
          subtree: true,
          characterData: true,
        });
      } catch (_) {}
    };
    if (document.head) startObs();
    else document.addEventListener("DOMContentLoaded", startObs, { once: true });
    window.addEventListener("load", enforceTitle, { once: true });
    setInterval(enforceTitle, 1000);
  }

  // 1) Zero-latency HTMLTextAreaElement.value setter hook (runs even if AgentNest keepalive is active)
  if (!window.__asvbValueHookInstalled) {
    window.__asvbValueHookInstalled = true;
    let watchActive = false;

    window.addEventListener("message", (e) => {
      if (e.source === window && e.data && e.data.type === "__ASVB_WATCH__") {
        watchActive = Boolean(e.data.active);
      }
    });

    try {
      const desc = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value");
      if (desc && typeof desc.set === "function" && typeof desc.get === "function") {
        const origSet = desc.set;
        const origGet = desc.get;
        Object.defineProperty(HTMLTextAreaElement.prototype, "value", {
          configurable: true,
          enumerable: desc.enumerable,
          get: function () {
            return origGet.call(this);
          },
          set: function (val) {
            origSet.call(this, val);
            if (watchActive && typeof val === "string" && val.length > 0) {
              try {
                // Only notify for prompt-box textareas (fast parent check)
                if (this.closest && !this.closest("ms-system-instructions, ms-system-instruction, .system-instructions, #gas-agent-drawer, #gas-notes-drawer")) {
                  window.postMessage({ type: "__ASVB_VAL_SET__", value: val, ts: performance.now() }, "*");
                }
              } catch (_) {}
            }
          },
        });
      }
    } catch (_) {}
  }

  // 2) Keepalive visibility spoof (cooperate cleanly if AgentNest keepalive already installed)
  if (window.__aistudioVoiceBridgeKeepAlive || window.__gasMainKeepAliveInit) return;
  window.__aistudioVoiceBridgeKeepAlive = true;

  const nativeHiddenDesc = Object.getOwnPropertyDescriptor(Document.prototype, "hidden");
  const nativeVisDesc = Object.getOwnPropertyDescriptor(Document.prototype, "visibilityState");
  const nativeRAF = window.requestAnimationFrame.bind(window);
  const nativeCAF = window.cancelAnimationFrame.bind(window);
  const nativeSetTimeout = window.setTimeout.bind(window);
  const nativeClearTimeout = window.clearTimeout.bind(window);

  let nextRafId = 800000001;
  const rafEntries = new Map();

  function isNativelyHidden() {
    try {
      if (nativeHiddenDesc?.get) return Boolean(nativeHiddenDesc.get.call(document));
      if (nativeVisDesc?.get) return nativeVisDesc.get.call(document) !== "visible";
    } catch (_) {}
    return false;
  }

  function applyVisibilitySpoof() {
    const defineSafe = (target, prop, descriptor) => {
      try {
        Object.defineProperty(target, prop, descriptor);
      } catch (_) {}
    };

    const hiddenProp = { get: () => false, configurable: true };
    const visibleProp = { get: () => "visible", configurable: true };
    const noopProp = { get: () => null, set: () => {}, configurable: true };

    [Document.prototype, document].forEach((target) => {
      defineSafe(target, "hidden", hiddenProp);
      defineSafe(target, "webkitHidden", hiddenProp);
      defineSafe(target, "visibilityState", visibleProp);
      defineSafe(target, "webkitVisibilityState", visibleProp);
      defineSafe(target, "wasDiscarded", hiddenProp);
      defineSafe(target, "onvisibilitychange", noopProp);
      defineSafe(target, "onwebkitvisibilitychange", noopProp);
      defineSafe(target, "onfreeze", noopProp);
    });

    const stopVis = (e) => e.stopImmediatePropagation();
    ["visibilitychange", "webkitvisibilitychange", "freeze", "pagehide"].forEach((evt) => {
      window.addEventListener(evt, stopVis, true);
      document.addEventListener(evt, stopVis, true);
    });
  }

  function installHiddenRAF() {
    window.requestAnimationFrame = function (cb) {
      if (typeof cb !== "function" || !isNativelyHidden()) {
        return nativeRAF(cb);
      }
      const id = nextRafId++;
      const entry = { timerId: 0, active: true };
      rafEntries.set(id, entry);
      entry.timerId = nativeSetTimeout(() => {
        if (!entry.active) return;
        entry.active = false;
        rafEntries.delete(id);
        cb(performance.now());
      }, 16);
      return id;
    };

    window.cancelAnimationFrame = function (id) {
      const entry = rafEntries.get(id);
      if (!entry) {
        try { nativeCAF(id); } catch (_) {}
        return;
      }
      entry.active = false;
      rafEntries.delete(id);
      if (entry.timerId) nativeClearTimeout(entry.timerId);
    };
  }

  function acquireWebLock() {
    try {
      navigator.locks?.request(
        "aistudio_voice_bridge_keepalive",
        { mode: "shared" },
        () => new Promise(() => {})
      ).catch(() => {});
    } catch (_) {}
  }

  applyVisibilitySpoof();
  installHiddenRAF();
  acquireWebLock();
})();
