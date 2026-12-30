(() => {
  "use strict";

  const wsBadge = document.getElementById("wsBadge");
  const wsState = document.getElementById("wsState");
  const tabState = document.getElementById("tabState");
  const micState = document.getElementById("micState");
  const modeState = document.getElementById("modeState");
  const portInput = document.getElementById("portInput");
  const openWinBtn = document.getElementById("openWinBtn");
  const reconnectBtn = document.getElementById("reconnectBtn");
  const savePortBtn = document.getElementById("savePortBtn");

  function render(st) {
    if (!st) return;
    if (st.wsPort && document.activeElement !== portInput) {
      portInput.value = st.wsPort;
    }

    if (st.wsConnected) {
      wsBadge.textContent = "Connected";
      wsBadge.className = "badge ok";
      wsState.textContent = `127.0.0.1:${st.wsPort} ✓`;
      wsState.className = "val ok";
    } else {
      wsBadge.textContent = "Waiting";
      wsBadge.className = "badge";
      wsState.textContent = "Start VoiceNest";
      wsState.className = "val warn";
    }

    if (st.tabReady) {
      tabState.textContent = "Ready ✓";
      tabState.className = "val ok";
    } else if (st.tabCount > 0) {
      tabState.textContent = "Loading…";
      tabState.className = "val warn";
    } else {
      tabState.textContent = "Standby";
      tabState.className = "val warn";
    }

    const mic = st.micPermission || "unknown";
    micState.textContent = mic;
    micState.className = mic === "granted" ? "val ok" : (mic === "denied" ? "val err" : "val warn");

    modeState.textContent = st.tabCount > 0
      ? (st.isDedicated ? "Stealth Window ✓" : "Active Tab")
      : "—";
  }

  function refresh() {
    chrome.runtime.sendMessage({ type: "POPUP_GET_STATUS" }, (res) => {
      if (!chrome.runtime.lastError && res) render(res);
    });
  }

  openWinBtn.addEventListener("click", () => {
    chrome.runtime.sendMessage({ type: "POPUP_OPEN_WINDOW" }, () => {
      setTimeout(refresh, 600);
    });
  });

  reconnectBtn.addEventListener("click", () => {
    chrome.runtime.sendMessage({ type: "POPUP_RECONNECT" }, () => {
      setTimeout(refresh, 400);
    });
  });

  savePortBtn.addEventListener("click", () => {
    const port = parseInt(portInput.value, 10) || 47821;
    chrome.runtime.sendMessage({ type: "POPUP_SET_PORT", port }, () => {
      setTimeout(refresh, 400);
    });
  });

  refresh();
  setInterval(refresh, 1500);
})();
