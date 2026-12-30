# VoiceNest

Fast, stealth, system-wide **Bangla & English voice typing** for Windows — speak anywhere (Notepad, Word, VS Code, Chrome, WhatsApp, Facebook, or any app) using either **Hands-Free `"Hey Google"`** or a **Global Hotkey**, and VoiceNest types directly into your active cursor.

---

## What's Included

| File / Folder | Purpose |
|---|---|
| `VoiceNest.exe` | Standalone 64-bit native Windows app (84 KB — no Python or extra runtime required) |
| `VoiceNest-Extension.zip` | Ready-to-extract Chrome Extension package |
| `chrome-extension/` | Unpacked Chrome Extension folder (load directly in Chrome) |
| `setup_wakeword.bat` | 1-click installer for the 100% offline `"Hey Google"` wake-word pack (~52 MB) |
| `native-windows/` & `build_native.bat` | Full native C# source code and 1-second Windows rebuilder |

> Both **`VoiceNest.exe`** (Windows app) and the **VoiceNest Chrome Extension** are required to work together.

---

## Quick Setup (2 Minutes)

### Step 1 — Download
- Click **Code → Download ZIP** (or clone this repository) and extract it to a permanent folder on your PC (for example: `C:\VoiceNest`).

### Step 2 — Install the Chrome Extension
1. Open Google Chrome and go to `chrome://extensions`.
2. Turn **ON** **Developer mode** (top-right corner).
3. Click **Load unpacked** and select the **`chrome-extension`** folder (or extract `VoiceNest-Extension.zip` and select that folder).
4. Make sure you are signed into [Google AI Studio](https://aistudio.google.com/) in Chrome and have granted **Microphone** permission once.

### Step 3 — Enable Hands-Free `"Hey Google"` (Optional, Recommended)
- Double-click **`setup_wakeword.bat`** once to download the official offline Vosk runtime & English wake-word model into the local `wakeword\` folder.
- Runs **100% offline** (~1% CPU, zero internet, zero Chrome mic conflict).

### Step 4 — Run VoiceNest on Windows
1. Double-click **`VoiceNest.exe`**.
2. VoiceNest runs quietly in your **Windows System Tray** (bottom-right near the clock).
3. Click the **VoiceNest** tray icon to open the Dashboard and confirm the status shows **VoiceNest Ready** (and **Wake Word: Listening for "Hey Google" ✓** if installed).
   - *(Optional)* Enable **Start automatically with Windows** in the Dashboard or tray menu.
   - *(First time only)* If microphone permission is not granted yet, click **Show Setup Window**, allow Microphone once, then click **Hide to Stealth**.

---

## How to Use

### Mode 1 — Hands-Free `"Hey Google"` (No Keyboard Needed)
1. Click into any text box on Windows (**Notepad, Word, VS Code, Browser, WhatsApp, Messenger**, etc.).
2. Say **`"Hey Google"`** → wait for the subtle chime / red floating pill.
3. Speak naturally in **Bangla**, **English**, or **Banglish**.
4. Say **`"Hey Google"`** again → VoiceNest stops listening, strips the closing `"Hey Google"` automatically, and types your clean text into your cursor.

### Mode 2 — Global Hotkey
1. Press **`Ctrl + Alt + V`** → speak in **Bangla**, **English**, or **Banglish**.
2. Press **`Ctrl + Alt + V`** again → VoiceNest types into your active cursor.
3. Press **`Esc`** anytime while listening or transcribing to cancel.

### Available Shortcut Presets (Changeable in Dashboard)
- `Ctrl + Alt + V` — Toggle *(default)*
- `Ctrl + Shift + Space` — Toggle
- `F9` — Toggle
- `Right Alt` — Hold to Talk
- `CapsLock` — Hold to Talk
- `F9` / `F8` — Hold to Talk

---

## Key Features

- **100% Offline Hands-Free Wake Word (`"Hey Google"`)** — native Win32 `winmm.dll` + `libvosk.dll` grammar-constrained detection with automatic Bangla/English trailing wake-phrase removal.
- **System-Wide Bangla & English Unicode Typing** — works without Avro or Bijoy active, automatically restoring your clipboard asynchronously (~2ms paste).
- **Stealth Background Mode** — keeps the backend window hidden from your desktop, Taskbar, and `Alt + Tab`.
- **Non-Focus Floating Pill HUD** — sleek 60 FPS glassmorphic status pill (`WS_EX_NOACTIVATE`) that never steals cursor focus.
- **Ultra-Low-Latency Bridge** — `TCP_NODELAY` local WebSocket (`127.0.0.1:47821`), `MutationObserver` + instant value capture, configurable settle speed (`35ms` Ultra / `80ms` Balanced / `180ms` Safe).
- **Transcript History** — view, copy, or re-type recent dictations from the Dashboard.

---

## Rebuilding `VoiceNest.exe` from Source (Optional)

No external SDK or compiler install is needed on Windows 10/11 (uses the built-in 64-bit .NET Framework compiler):

```bat
build_native.bat
```
