(() => {
  "use strict";

  const AI_STUDIO_ORIGIN = "https://aistudio.google.com/";
  const VOICE_WINDOW_URL = "https://aistudio.google.com/prompts/new_chat#voice-bridge";
  const DEFAULT_PORT = 47821;
  const ALARM_NAME = "asvb-keepalive-alarm";

  let ws = null;
  let wsConnected = false;
  let wsPort = DEFAULT_PORT;
  let reconnectTimer = null;
  let pingTimer = null;

  // tabId -> { port, windowId, tabReady, sttFound, micPermission, isDedicated, hasBeenActive, url, updatedAt }
  const tabRegistry = new Map();
  let dedicatedTabId = null;
  let activeVoiceTabId = null;
  let activeSessionId = null;
  let pendingStart = null; // { sessionId, autoWake, timer }
  const recentLogs = [];

  function log(msg) {
    recentLogs.unshift({ ts: Date.now(), msg });
    if (recentLogs.length > 30) recentLogs.length = 30;
  }

  async function loadPort() {
    return new Promise((resolve) => {
      chrome.storage.local.get({ wsPort: DEFAULT_PORT }, (res) => {
        wsPort = Number(res?.wsPort) || DEFAULT_PORT;
        resolve(wsPort);
      });
    });
  }

  // --- WebSocket Bridge to Windows App ---

  function sendWs(payload) {
    if (!ws || ws.readyState !== WebSocket.OPEN) return false;
    try {
      ws.send(JSON.stringify(payload));
      return true;
    } catch (_) {
      return false;
    }
  }

  function scheduleWsReconnect(delayMs = 2500) {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(() => {
      reconnectTimer = null;
      connectWs();
    }, delayMs);
  }

  function stopPingLoop() {
    if (pingTimer) {
      clearInterval(pingTimer);
      pingTimer = null;
    }
  }

  function startPingLoop() {
    stopPingLoop();
    // 15s WebSocket heartbeat keeps MV3 service worker alive while connected
    pingTimer = setInterval(() => {
      if (ws && ws.readyState === WebSocket.OPEN) {
        sendWs({ type: "ping", ts: Date.now() });
      }
    }, 15000);
  }

  async function connectWs() {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
      return;
    }
    await loadPort();
    try {
      const socket = new WebSocket(`ws://127.0.0.1:${wsPort}/ws`);
      ws = socket;

      socket.onopen = () => {
        if (ws !== socket) return;
        wsConnected = true;
        log(`Connected to Windows app on 127.0.0.1:${wsPort}`);
        startPingLoop();
        pushStatusToWindows();
      };

      socket.onmessage = (event) => {
        if (ws !== socket) return;
        let msg = null;
        try {
          msg = JSON.parse(event.data);
        } catch (_) {
          return;
        }
        handleWindowsCommand(msg);
      };

      socket.onerror = () => {
        // onclose will handle reconnect
      };

      socket.onclose = () => {
        if (ws === socket) {
          ws = null;
          wsConnected = false;
          stopPingLoop();
          scheduleWsReconnect(2500);
        }
      };
    } catch (_) {
      ws = null;
      wsConnected = false;
      scheduleWsReconnect(3000);
    }
  }

  // --- AI Studio Tab Management ---

  function markNonDiscardable(tabId) {
    if (!tabId) return;
    chrome.tabs.update(tabId, { autoDiscardable: false }, () => {
      void chrome.runtime.lastError;
    });
  }

  function pickBestTab() {
    const entries = Array.from(tabRegistry.entries()).map(([tabId, info]) => ({ tabId, ...info }));
    if (!entries.length) return null;

    // 1. Dedicated voice window tab that is ready
    const dedReady = entries.find((e) => (e.isDedicated || e.tabId === dedicatedTabId) && e.tabReady);
    if (dedReady) return dedReady;

    // 2. Any ready AI Studio tab, preferring interacted/active ones
    const ready = entries.filter((e) => e.tabReady);
    if (ready.length) {
      ready.sort((a, b) => Number(b.hasBeenActive) - Number(a.hasBeenActive) || b.updatedAt - a.updatedAt);
      return ready[0];
    }

    // 3. Dedicated tab still loading, or newest AI Studio tab
    const dedAny = entries.find((e) => e.isDedicated || e.tabId === dedicatedTabId);
    if (dedAny) return dedAny;
    return entries[0];
  }

  function buildStatusSummary() {
    const best = pickBestTab();
    return {
      type: "status",
      wsConnected,
      wsPort,
      tabCount: tabRegistry.size,
      tabId: best?.tabId || null,
      tabReady: Boolean(best?.tabReady),
      sttFound: Boolean(best?.sttFound),
      micPermission: best?.micPermission || "unknown",
      isDedicated: Boolean(best && (best.isDedicated || best.tabId === dedicatedTabId)),
      hasBeenActive: Boolean(best?.hasBeenActive),
    };
  }

  function pushStatusToWindows() {
    sendWs(buildStatusSummary());
  }

  function openDedicatedVoiceWindow({ stealth = true, focused = false } = {}) {
    return new Promise((resolve) => {
      // Reuse existing dedicated tab if still alive
      if (dedicatedTabId && tabRegistry.has(dedicatedTabId)) {
        const info = tabRegistry.get(dedicatedTabId);
        if (focused && !stealth && info?.windowId) {
          chrome.windows.update(info.windowId, { focused: true }, () => {
            void chrome.runtime.lastError;
          });
        }
        resolve(dedicatedTabId);
        return;
      }

      // In stealth mode, create minimized (Chrome forbids width/height/focused with state:"minimized")
      // so there is ZERO visible popup flash before Win32Stealth cloaks it!
      const createOpts = stealth
        ? { url: VOICE_WINDOW_URL, type: "popup", state: "minimized" }
        : { url: VOICE_WINDOW_URL, type: "popup", width: 500, height: 620, focused: Boolean(focused) };

      chrome.windows.create(createOpts, (win) => {
        const err = chrome.runtime.lastError;
        const tid = win?.tabs?.[0]?.id || null;
        if (!err && tid) {
          dedicatedTabId = tid;
          markNonDiscardable(tid);
          log(`Opened ${stealth ? "stealth" : "visible"} voice window (tab ${tid})`);
        }
        resolve(tid);
      });
    });
  }

  function closeDedicatedVoiceWindow() {
    if (!dedicatedTabId) return;
    const tid = dedicatedTabId;
    const entry = tabRegistry.get(tid);
    dedicatedTabId = null;
    if (entry?.windowId) {
      chrome.windows.remove(entry.windowId, () => { void chrome.runtime.lastError; });
    } else {
      chrome.tabs.remove(tid, () => { void chrome.runtime.lastError; });
    }
  }

  function injectExistingTabs() {
    chrome.tabs.query({ url: `${AI_STUDIO_ORIGIN}*` }, (tabs) => {
      if (chrome.runtime.lastError || !Array.isArray(tabs)) return;
      for (const tab of tabs) {
        if (!tab.id) continue;
        markNonDiscardable(tab.id);
        if (tab.url?.includes("#voice-bridge")) {
          dedicatedTabId = tab.id;
        }
        if (!tabRegistry.has(tab.id) && chrome.scripting) {
          chrome.scripting.executeScript(
            { target: { tabId: tab.id }, files: ["keepalive-main.js"], world: "MAIN" },
            () => { void chrome.runtime.lastError; }
          );
          chrome.scripting.executeScript(
            { target: { tabId: tab.id }, files: ["content.js"] },
            () => { void chrome.runtime.lastError; }
          );
        }
      }
    });
  }

  // --- Commands from Windows App ---

  async function handleWindowsCommand(msg) {
    if (!msg || typeof msg !== "object") return;

    if (msg.type === "get_status" || msg.type === "hello") {
      pushStatusToWindows();
      return;
    }

    if (msg.type === "open_voice_window") {
      const stealth = Boolean(msg.stealth);
      await openDedicatedVoiceWindow({ stealth, focused: !stealth });
      pushStatusToWindows();
      return;
    }

    if (msg.type === "ensure_stealth_backend") {
      if (!pickBestTab()?.tabReady) {
        await openDedicatedVoiceWindow({ stealth: true, focused: false });
      }
      pushStatusToWindows();
      return;
    }

    if (msg.type === "close_voice_window") {
      closeDedicatedVoiceWindow();
      return;
    }

    if (msg.type === "start_voice") {
      const sessionId = msg.sessionId;
      const autoWake = Boolean(msg.autoWake);
      const stealthMode = msg.stealthMode !== false;
      const settleMs = Number(msg.settleMs) || 35;
      activeSessionId = sessionId;

      if (pendingStart?.timer) {
        clearTimeout(pendingStart.timer);
        pendingStart = null;
      }

      let target = pickBestTab();
      if (target && target.tabReady) {
        activeVoiceTabId = target.tabId;
        try {
          target.port.postMessage({ type: "start_voice", sessionId, autoWake, settleMs });
          log(`Start voice #${sessionId} on tab ${target.tabId}`);
        } catch (_) {
          sendWs({ type: "state", sessionId, state: "error", message: "Voice engine disconnected" });
        }
        return;
      }

      // No ready tab — open stealth minimized window silently (ZERO popup on screen!)
      sendWs({ type: "state", sessionId, state: "opening", message: "" });
      await openDedicatedVoiceWindow({ stealth: stealthMode, focused: false });

      pendingStart = {
        sessionId,
        autoWake,
        settleMs,
        timer: setTimeout(() => {
          if (pendingStart?.sessionId === sessionId) {
            pendingStart = null;
            sendWs({
              type: "state",
              sessionId,
              state: "error",
              message: "Voice engine timed out — check sign-in",
            });
          }
        }, 12000),
      };
      return;
    }

    if (msg.type === "stop_voice") {
      const sessionId = msg.sessionId;
      if (pendingStart?.sessionId === sessionId) {
        clearTimeout(pendingStart.timer);
        pendingStart = null;
      }
      const entry = (activeVoiceTabId && tabRegistry.get(activeVoiceTabId)) || pickBestTab();
      if (entry?.port) {
        try {
          entry.port.postMessage({ type: "stop_voice", sessionId });
        } catch (_) {}
      }
      return;
    }

    if (msg.type === "cancel_voice") {
      const sessionId = msg.sessionId;
      if (pendingStart?.sessionId === sessionId) {
        clearTimeout(pendingStart.timer);
        pendingStart = null;
      }
      const entry = (activeVoiceTabId && tabRegistry.get(activeVoiceTabId)) || pickBestTab();
      if (entry?.port) {
        try {
          entry.port.postMessage({ type: "cancel_voice", sessionId });
        } catch (_) {}
      }
    }
  }

  // --- Content Script Port Wiring ---

  chrome.runtime.onConnect.addListener((port) => {
    if (port.name !== "voice-bridge-tab") return;
    const tab = port.sender?.tab;
    if (!tab?.id) return;
    const tabId = tab.id;

    markNonDiscardable(tabId);
    const isDedicated = Boolean(tab.url?.includes("#voice-bridge") || tabId === dedicatedTabId);
    if (isDedicated) dedicatedTabId = tabId;

    tabRegistry.set(tabId, {
      port,
      windowId: tab.windowId,
      tabReady: false,
      sttFound: false,
      micPermission: "unknown",
      isDedicated,
      hasBeenActive: false,
      url: tab.url || "",
      updatedAt: Date.now(),
    });

    connectWs();

    port.onMessage.addListener((msg) => {
      if (!msg || typeof msg !== "object") return;

      if (msg.type === "tab_status") {
        const entry = tabRegistry.get(tabId);
        if (entry) {
          entry.tabReady = Boolean(msg.tabReady);
          entry.sttFound = Boolean(msg.sttFound);
          entry.micPermission = msg.micPermission || entry.micPermission;
          entry.isDedicated = Boolean(msg.isDedicated || tabId === dedicatedTabId);
          entry.hasBeenActive = Boolean(msg.hasBeenActive);
          entry.url = msg.url || entry.url;
          entry.updatedAt = Date.now();
          if (entry.isDedicated) dedicatedTabId = tabId;
        }
        pushStatusToWindows();

        // Fulfill pending auto-open start_voice request as soon as STT is ready
        if (pendingStart && msg.tabReady) {
          const req = pendingStart;
          pendingStart = null;
          clearTimeout(req.timer);
          activeVoiceTabId = tabId;
          try {
            port.postMessage({ type: "start_voice", sessionId: req.sessionId, autoWake: req.autoWake, settleMs: req.settleMs });
          } catch (_) {}
        }
        return;
      }

      if (msg.type === "mic_nudge_request") {
        const entry = tabRegistry.get(tabId);
        if (!entry) return;
        log(`Nudging tab ${tabId} to wake background mic`);
        sendWs({ type: "state", sessionId: msg.sessionId, state: "nudged" });
        if (entry.windowId) {
          chrome.windows.update(entry.windowId, { focused: true }, () => {
            void chrome.runtime.lastError;
            chrome.tabs.update(tabId, { active: true }, () => {
              void chrome.runtime.lastError;
              setTimeout(() => {
                try {
                  port.postMessage({ type: "retry_after_nudge", sessionId: msg.sessionId });
                } catch (_) {}
              }, 160);
            });
          });
        }
        return;
      }

      if (msg.type === "state") {
        sendWs({
          type: "state",
          sessionId: msg.sessionId,
          state: msg.state,
          startMs: msg.startMs || 0,
          message: msg.message || "",
        });
        return;
      }

      if (msg.type === "transcript") {
        log(`Transcript (${(msg.text || "").length} chars, ${msg.transcribeMs || 0}ms)`);
        sendWs({
          type: "transcript",
          sessionId: msg.sessionId,
          text: msg.text || "",
          alreadyInFocusedBox: Boolean(msg.alreadyInFocusedBox),
          transcribeMs: msg.transcribeMs || 0,
        });
      }
    });

    port.onDisconnect.addListener(() => {
      tabRegistry.delete(tabId);
      if (dedicatedTabId === tabId) dedicatedTabId = null;
      if (activeVoiceTabId === tabId) activeVoiceTabId = null;
      pushStatusToWindows();
    });
  });

  // --- Popup Messages ---

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    if (msg?.type === "POPUP_GET_STATUS") {
      sendResponse({
        ...buildStatusSummary(),
        logs: recentLogs.slice(0, 10),
      });
      return;
    }
    if (msg?.type === "POPUP_OPEN_WINDOW") {
      openDedicatedVoiceWindow({ stealth: false, focused: true }).then((tid) => {
        sendResponse({ ok: Boolean(tid), tabId: tid });
      });
      return true;
    }
    if (msg?.type === "POPUP_RECONNECT") {
      if (ws) {
        try { ws.close(); } catch (_) {}
        ws = null;
        wsConnected = false;
      }
      connectWs().then(() => sendResponse({ ok: true }));
      return true;
    }
    if (msg?.type === "POPUP_SET_PORT") {
      const nextPort = Number(msg.port) || DEFAULT_PORT;
      chrome.storage.local.set({ wsPort: nextPort }, () => {
        wsPort = nextPort;
        if (ws) {
          try { ws.close(); } catch (_) {}
          ws = null;
          wsConnected = false;
        }
        connectWs();
        sendResponse({ ok: true, port: nextPort });
      });
      return true;
    }
    if (msg?.type === "POPUP_TEST_TOGGLE") {
      const target = pickBestTab();
      if (!target?.tabReady) {
        sendResponse({ ok: false, error: "No ready AI Studio tab found" });
        return;
      }
      const sid = Date.now();
      activeVoiceTabId = target.tabId;
      target.port.postMessage({ type: "start_voice", sessionId: sid, autoWake: true });
      sendResponse({ ok: true });
    }
  });

  // --- Keepalive Alarm & Lifecycle ---

  function ensureAlarm() {
    chrome.alarms?.get(ALARM_NAME, (alarm) => {
      if (!alarm) {
        chrome.alarms.create(ALARM_NAME, { periodInMinutes: 1 });
      }
    });
  }

  chrome.alarms?.onAlarm.addListener((alarm) => {
    if (alarm?.name === ALARM_NAME) {
      connectWs();
      pushStatusToWindows();
    }
  });

  chrome.runtime.onInstalled.addListener(() => {
    ensureAlarm();
    injectExistingTabs();
    connectWs();
  });

  chrome.runtime.onStartup.addListener(() => {
    ensureAlarm();
    injectExistingTabs();
    connectWs();
  });

  chrome.tabs.onRemoved.addListener((tabId) => {
    tabRegistry.delete(tabId);
    if (dedicatedTabId === tabId) dedicatedTabId = null;
    if (activeVoiceTabId === tabId) activeVoiceTabId = null;
    pushStatusToWindows();
  });

  ensureAlarm();
  injectExistingTabs();
  connectWs();
})();
