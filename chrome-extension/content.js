(() => {
  "use strict";

  if (window.__aistudioVoiceBridgeContentInit) return;
  window.__aistudioVoiceBridgeContentInit = true;

  const IS_DEDICATED = location.hash.includes("voice-bridge");
  let port = null;
  let reconnectTimer = null;
  let voiceSession = null;
  let micPermission = "unknown";
  let lastStatusSig = "";

  // Cached DOM references (auto-refreshed if detached)
  let cachedSttBtn = null;
  let cachedPromptInput = null;

  try {
    navigator.locks?.request(
      "aistudio_voice_bridge_content_lock",
      { mode: "shared" },
      () => new Promise(() => {})
    ).catch(() => {});
  } catch (_) {}

  // --- AI Studio DOM Helpers ---

  function isSystemInstructionTarget(el) {
    if (!el || !(el instanceof Element)) return false;
    return Boolean(
      el.closest(
        "ms-system-instructions, ms-system-instruction, .system-instructions, ms-tune-system-instructions, ms-chunk-editor[aria-label*='system' i], [class*='system-instruction' i], [id*='system-instruction' i]"
      ) ||
      el.getAttribute("formcontrolname") === "systemInstructions" ||
      el.getAttribute("formcontrolname") === "systemInstruction" ||
      el.getAttribute("aria-label")?.toLowerCase().includes("system instruction") ||
      el.getAttribute("placeholder")?.toLowerCase().includes("system instruction")
    );
  }

  function getActivePromptInput() {
    if (cachedPromptInput && cachedPromptInput.isConnected && !cachedPromptInput.disabled) {
      return cachedPromptInput;
    }
    const bottomPromptBox = document.querySelector("ms-prompt-box");
    if (bottomPromptBox && !isSystemInstructionTarget(bottomPromptBox)) {
      const ta = bottomPromptBox.querySelector("textarea:not([disabled])");
      if (ta && !isSystemInstructionTarget(ta)) {
        cachedPromptInput = ta;
        return ta;
      }
    }

    const textareas = Array.from(document.querySelectorAll("textarea:not([disabled])"));
    for (let i = textareas.length - 1; i >= 0; i--) {
      const ta = textareas[i];
      if (isSystemInstructionTarget(ta)) continue;
      if (ta.closest("ms-chat-turn, .chat-turn-container, #gas-notes-drawer, #gas-agent-drawer, #gas-agent-modal, mat-dialog-container")) {
        continue;
      }
      cachedPromptInput = ta;
      return ta;
    }
    cachedPromptInput = null;
    return null;
  }

  function findSttButton() {
    if (cachedSttBtn && cachedSttBtn.isConnected && !cachedSttBtn.disabled && cachedSttBtn.getAttribute("aria-disabled") !== "true") {
      return cachedSttBtn;
    }
    const list = document.querySelectorAll(
      "ms-stt-button button[aria-label='Speech to text'], button[aria-label='Speech to text'], ms-stt-button button"
    );
    for (const b of list) {
      if (b.disabled || b.getAttribute("aria-disabled") === "true") continue;
      cachedSttBtn = b;
      return b;
    }
    cachedSttBtn = null;
    return null;
  }

  function isSttRecording(btn) {
    if (!btn) return false;
    if (btn.classList.contains("visible")) return true;
    if (btn.getAttribute("aria-pressed") === "true") return true;
    const label = (btn.getAttribute("aria-label") || "").toLowerCase();
    if (/\bstop\b|listening|recording/.test(label)) return true;
    return false;
  }

  function readPromptText(input) {
    if (!input) return "";
    return typeof input.value === "string" ? input.value : (input.textContent || "");
  }

  function setNativeValue(element, value) {
    const valueSetter = Object.getOwnPropertyDescriptor(element, "value")?.set;
    const prototype = Object.getPrototypeOf(element);
    const prototypeValueSetter = Object.getOwnPropertyDescriptor(prototype, "value")?.set;

    if (prototypeValueSetter && valueSetter !== prototypeValueSetter) {
      prototypeValueSetter.call(element, value);
    } else if (valueSetter) {
      valueSetter.call(element, value);
    } else {
      element.value = value;
    }
  }

  function restorePromptValue(input, targetText) {
    if (!input) return;
    if (readPromptText(input) === targetText) return;
    setNativeValue(input, targetText);
    input.dispatchEvent(new Event("input", { bubbles: true, cancelable: true }));
    input.dispatchEvent(new Event("change", { bubbles: true }));
  }

  function extractVoiceDelta(base, current) {
    if (!current || current === base) return "";
    if (base && current.startsWith(base)) return current.slice(base.length).trim();
    if (base && current.endsWith(base)) return current.slice(0, current.length - base.length).trim();
    return current.trim();
  }

  function setMainWorldWatch(active) {
    try {
      window.postMessage({ type: "__ASVB_WATCH__", active: Boolean(active) }, "*");
    } catch (_) {}
  }

  // --- Permission & Status Reporting ---

  async function refreshMicPermission() {
    try {
      if (navigator.permissions?.query) {
        const res = await navigator.permissions.query({ name: "microphone" });
        micPermission = res.state || "unknown";
        res.onchange = () => {
          micPermission = res.state || "unknown";
          sendStatus(true);
        };
      }
    } catch (_) {}
  }

  function getStatusPayload() {
    const stt = findSttButton();
    const input = getActivePromptInput();
    return {
      type: "tab_status",
      tabReady: Boolean(stt && input),
      sttFound: Boolean(stt),
      inputFound: Boolean(input),
      micPermission,
      isDedicated: IS_DEDICATED,
      hasBeenActive: Boolean(navigator.userActivation?.hasBeenActive),
      url: location.href,
    };
  }

  function sendPort(msg) {
    if (!port) return;
    try {
      port.postMessage(msg);
    } catch (_) {
      port = null;
      scheduleReconnect();
    }
  }

  function sendStatus(force = false) {
    const payload = getStatusPayload();
    const sig = JSON.stringify([
      payload.tabReady,
      payload.sttFound,
      payload.micPermission,
      payload.isDedicated,
      payload.hasBeenActive,
    ]);
    if (!force && sig === lastStatusSig) return;
    lastStatusSig = sig;
    sendPort(payload);
  }

  // --- Ultra-Low-Latency Voice Session Controller ---

  function clearVoiceSession() {
    if (!voiceSession) return;
    setMainWorldWatch(false);
    window.clearInterval(voiceSession.poll);
    window.clearTimeout(voiceSession.settleTimer);
    if (voiceSession.sttObserver) {
      try { voiceSession.sttObserver.disconnect(); } catch (_) {}
    }
    if (voiceSession.inputEl && voiceSession.onInput) {
      voiceSession.inputEl.removeEventListener("input", voiceSession.onInput);
    }
    voiceSession = null;
    updateDedicatedBanner("ready");
  }

  function finishWithTranscript(spoken) {
    const session = voiceSession;
    if (!session) return;
    const sessionId = session.sessionId;
    const promptInput = getActivePromptInput() || session.inputEl;
    const baseVal = session.baseVal;
    const transcribeMs = session.transcribeAt ? Math.max(0, Math.round(performance.now() - session.transcribeAt)) : 0;
    const userFocusedInThisPrompt = Boolean(
      document.hasFocus() &&
      promptInput &&
      document.activeElement === promptInput
    );

    clearVoiceSession();

    // Send transcript FIRST (0ms delay before DOM cleanup!)
    sendPort({
      type: "transcript",
      sessionId,
      text: spoken || "",
      alreadyInFocusedBox: userFocusedInThisPrompt,
      transcribeMs,
    });

    // Clean AI Studio prompt box immediately afterwards so typing starts without waiting on Angular
    if (!userFocusedInThisPrompt && promptInput) {
      restorePromptValue(promptInput, baseVal);
      window.setTimeout(() => {
        const p = getActivePromptInput() || promptInput;
        if (p && readPromptText(p) !== baseVal) {
          restorePromptValue(p, baseVal);
        }
      }, 90);
    }
  }

  function enterTranscribingState(session) {
    if (!session || session.state === "transcribing") return;
    session.state = "transcribing";
    session.transcribeAt = performance.now();
    updateDedicatedBanner("transcribing");
    sendPort({
      type: "state",
      sessionId: session.sessionId,
      state: "transcribing",
      message: "Transcribing…",
    });
  }

  function handleSttStateCheck(session) {
    if (!session || voiceSession !== session) return;
    const liveBtn = findSttButton();
    const activeNow = isSttRecording(liveBtn);

    if (activeNow && !session.sawVisible) {
      session.sawVisible = true;
      session.state = "recording";
      const startMs = Math.max(0, Math.round(performance.now() - session.startedPerf));
      updateDedicatedBanner("recording");
      sendPort({
        type: "state",
        sessionId: session.sessionId,
        state: "recording",
        startMs,
        message: "",
      });
    } else if (session.state === "recording" && session.sawVisible && !activeNow) {
      enterTranscribingState(session);
    }
  }

  function handlePromptDelta(session, directVal) {
    if (!session || voiceSession !== session) return;
    const curVal = typeof directVal === "string"
      ? directVal
      : readPromptText(getActivePromptInput() || session.inputEl);

    if (curVal !== session.baseVal && curVal.trim()) {
      if (curVal !== session.lastSeen) {
        session.lastSeen = curVal;
        window.clearTimeout(session.settleTimer);
        // Ultra-fast settle: 35ms (default) vs user-configured settleMs
        const delay = Math.max(15, Math.min(350, Number(session.settleMs) || 35));
        session.settleTimer = window.setTimeout(() => {
          if (voiceSession !== session) return;
          const latestInput = getActivePromptInput() || session.inputEl;
          const spoken = extractVoiceDelta(session.baseVal, readPromptText(latestInput));
          if (spoken) finishWithTranscript(spoken);
        }, delay);
      }
    }
  }

  // Zero-poll value notification from MAIN world HTMLTextAreaElement.prototype.value hook
  window.addEventListener("message", (e) => {
    if (e.source === window && e.data && e.data.type === "__ASVB_VAL_SET__" && voiceSession) {
      handlePromptDelta(voiceSession, e.data.value);
    }
  });

  function startVoiceSession(sessionId, opts = {}) {
    if (voiceSession) {
      cancelVoiceSession(voiceSession.sessionId, true);
    }

    const sttBtn = findSttButton();
    const inputEl = getActivePromptInput();
    if (!sttBtn || !inputEl) {
      sendPort({
        type: "state",
        sessionId,
        state: "error",
        message: "Voice engine not ready",
      });
      return;
    }

    const baseVal = readPromptText(inputEl);
    const alreadyActive = isSttRecording(sttBtn);

    const session = {
      sessionId,
      state: alreadyActive ? "transcribing" : "starting",
      baseVal,
      lastSeen: baseVal,
      inputEl,
      sawVisible: alreadyActive,
      autoWake: Boolean(opts.autoWake),
      settleMs: Number(opts.settleMs) || 35,
      nudged: false,
      startedAt: Date.now(),
      startedPerf: performance.now(),
      transcribeAt: alreadyActive ? performance.now() : 0,
      poll: null,
      settleTimer: null,
      onInput: null,
      sttObserver: null,
    };
    voiceSession = session;

    setMainWorldWatch(true);

    // 1) Zero-poll MutationObserver directly on ms-stt-button host (detects start/stop in <1ms)
    const sttHost = sttBtn.closest("ms-stt-button") || sttBtn;
    try {
      const obs = new MutationObserver(() => handleSttStateCheck(session));
      obs.observe(sttHost, {
        attributes: true,
        subtree: true,
        attributeFilter: ["class", "aria-pressed", "aria-label"],
      });
      session.sttObserver = obs;
    } catch (_) {}

    // 2) Instant DOM input listener
    session.onInput = () => handlePromptDelta(session);
    inputEl.addEventListener("input", session.onInput);

    // 3) Lightweight 25ms safety watchdog (handles edge cases + timeout + auto-wake)
    session.poll = window.setInterval(() => {
      if (voiceSession !== session) return;
      handleSttStateCheck(session);
      handlePromptDelta(session);

      if (session.state === "starting") {
        const elapsed = Date.now() - session.startedAt;
        if (!session.sawVisible && elapsed > 5500) {
          clearVoiceSession();
          const hint = micPermission === "denied" || micPermission === "prompt"
            ? "Allow Microphone (Tray → Show Setup Window)"
            : "Mic did not start — click Tray → Show Setup Window";
          sendPort({
            type: "state",
            sessionId: session.sessionId,
            state: "error",
            message: hint,
          });
        }
      } else if (session.state === "transcribing") {
        if (performance.now() - session.transcribeAt > 20000 && !session.settleTimer) {
          clearVoiceSession();
          sendPort({
            type: "transcript",
            sessionId: session.sessionId,
            text: "",
          });
        }
      }
    }, 25);

    updateDedicatedBanner("starting");
    sttBtn.click();
    // Immediate synchronous check in case Angular toggled synchronously
    handleSttStateCheck(session);
  }

  function retryClickAfterNudge(sessionId) {
    if (!voiceSession || voiceSession.sessionId !== sessionId) return;
    if (voiceSession.sawVisible) return;
    const sttBtn = findSttButton();
    if (sttBtn && !isSttRecording(sttBtn)) {
      sttBtn.click();
      handleSttStateCheck(voiceSession);
    }
  }

  function stopVoiceSession(sessionId) {
    if (!voiceSession || (sessionId && voiceSession.sessionId !== sessionId)) return;
    const sttBtn = findSttButton();
    if (sttBtn && isSttRecording(sttBtn)) {
      sttBtn.click();
    }
    enterTranscribingState(voiceSession);
  }

  function cancelVoiceSession(sessionId, silent = false) {
    if (!voiceSession || (sessionId && voiceSession.sessionId !== sessionId)) return;
    const inputEl = getActivePromptInput() || voiceSession.inputEl;
    const baseVal = voiceSession.baseVal;
    const sid = voiceSession.sessionId;
    const sttBtn = findSttButton();
    if (sttBtn && isSttRecording(sttBtn)) {
      sttBtn.click();
    }
    clearVoiceSession();
    const cleanUntil = Date.now() + 3000;
    const cleanTimer = window.setInterval(() => {
      if (voiceSession || Date.now() > cleanUntil) {
        window.clearInterval(cleanTimer);
        return;
      }
      const p = getActivePromptInput() || inputEl;
      if (p && readPromptText(p) !== baseVal) {
        restorePromptValue(p, baseVal);
      }
    }, 100);

    if (!silent) {
      sendPort({ type: "state", sessionId: sid, state: "idle", message: "Cancelled" });
    }
  }

  // --- Minimal Status Banner ONLY in Dedicated Voice Window (#voice-bridge) ---

  let bannerEl = null;

  function ensureDedicatedBanner() {
    if (!IS_DEDICATED || bannerEl || !document.body) return;
    const div = document.createElement("div");
    div.id = "asvb-dedicated-banner";
    div.style.cssText = [
      "position:fixed",
      "top:8px",
      "left:50%",
      "transform:translateX(-50%)",
      "z-index:2147483647",
      "background:#0f172a",
      "color:#f8fafc",
      "border:1px solid #334155",
      "border-radius:999px",
      "padding:6px 14px",
      "font:600 12px/1.3 'Segoe UI',system-ui,sans-serif",
      "box-shadow:0 6px 20px rgba(0,0,0,0.45)",
      "display:flex",
      "align-items:center",
      "gap:8px",
      "pointer-events:auto",
      "cursor:pointer",
      "user-select:none",
    ].join(";");
    div.title = "VoiceNest Backend";
    div.addEventListener("click", () => {
      sendStatus(true);
      updateDedicatedBanner("ready");
    });
    document.body.appendChild(div);
    bannerEl = div;
    updateDedicatedBanner("ready");
  }

  function updateDedicatedBanner(mode) {
    if (!IS_DEDICATED) return;
    ensureDedicatedBanner();
    if (!bannerEl) return;
    const map = {
      ready: ["#10b981", "VoiceNest Ready"],
      starting: ["#f59e0b", "VoiceNest Starting…"],
      recording: ["#ef4444", "VoiceNest Listening…"],
      transcribing: ["#3b82f6", "VoiceNest Transcribing…"],
    };
    const [dotColor, label] = map[mode] || map.ready;
    bannerEl.innerHTML = `<span style="width:9px;height:9px;border-radius:50%;background:${dotColor};display:inline-block"></span><span>${label}</span>`;
  }

  // --- Port Connection to background.js ---

  function scheduleReconnect() {
    if (reconnectTimer) return;
    reconnectTimer = window.setTimeout(() => {
      reconnectTimer = null;
      connectPort();
    }, 1500);
  }

  function connectPort() {
    try {
      if (!chrome.runtime?.id || port) return;
      const p = chrome.runtime.connect({ name: "voice-bridge-tab" });
      port = p;

      p.onMessage.addListener((msg) => {
        if (!msg || typeof msg !== "object") return;
        if (msg.type === "query_status") {
          sendStatus(true);
        } else if (msg.type === "start_voice") {
          startVoiceSession(msg.sessionId, { autoWake: msg.autoWake, settleMs: msg.settleMs });
        } else if (msg.type === "retry_after_nudge") {
          retryClickAfterNudge(msg.sessionId);
        } else if (msg.type === "stop_voice") {
          stopVoiceSession(msg.sessionId);
        } else if (msg.type === "cancel_voice") {
          cancelVoiceSession(msg.sessionId);
        }
      });

      p.onDisconnect.addListener(() => {
        if (port === p) port = null;
        scheduleReconnect();
      });

      sendStatus(true);
    } catch (_) {
      port = null;
      scheduleReconnect();
    }
  }

  const onUserActivate = () => sendStatus(false);
  window.addEventListener("pointerdown", onUserActivate, { capture: true, passive: true });
  window.addEventListener("keydown", onUserActivate, { capture: true, passive: true });

  refreshMicPermission();
  connectPort();
  if (IS_DEDICATED) ensureDedicatedBanner();

  window.setInterval(() => {
    if (!port) connectPort();
    sendStatus(false);
    if (IS_DEDICATED && !bannerEl) ensureDedicatedBanner();
  }, 1500);
})();
