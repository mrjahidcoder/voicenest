using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AIStudioVoiceTyper
{
    public sealed class VoiceTyperContext : ApplicationContext
    {
        [DllImport("kernel32.dll")]
        private static extern bool Beep(uint dwFreq, uint dwDuration);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly string _exePath;
        private readonly string _extensionDir;
        private readonly SynchronizationContext _uiCtx;

        private AppConfig _cfg;
        private List<HistoryItem> _history;

        private BridgeServer _bridge;
        private GlobalHotkeyHook _hook;
        private WakeWordEngine _wakeWord;
        private FloatingHud _hud;
        private DashboardForm _dashboard;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _menuStatus;
        private ToolStripMenuItem _menuToggle;
        private ToolStripMenuItem _menuWakeWord;
        private ToolStripMenuItem _menuStealthToggle;
        private ToolStripMenuItem _menuAlwaysPill;
        private ToolStripMenuItem _menuAutoStart;
        private System.Windows.Forms.Timer _watchdog;
        private System.Windows.Forms.Timer _stealthWatcher;

        private Dictionary<string, Icon> _trayIcons = new Dictionary<string, Icon>();

        private volatile bool _extConnected;
        private volatile bool _tabReady;
        private volatile bool _isDedicated;
        private volatile bool _userRequestedVisibleBackend;
        private IntPtr _stealthHwnd = IntPtr.Zero;
        private string _micPermission = "unknown";
        private string _voiceState = "idle";
        private int _sessionId;
        private long _sessionStartedTick;
        private IntPtr _targetHwnd = IntPtr.Zero;
        private string _targetTitle = "";
        private int _nudgedSessionId;
        private bool _sessionUsedWakeWord;
        private int _lastAiMs;
        private int _lastPasteMs;
        private bool _shuttingDown;

        public VoiceTyperContext(bool showDashboard)
        {
            _exePath = Application.ExecutablePath;
            string appDir = Path.GetDirectoryName(_exePath);
            string extCandidate = Path.Combine(appDir, "chrome-extension");
            if (!Directory.Exists(extCandidate))
            {
                string parentExt = Path.Combine(Path.GetDirectoryName(appDir) ?? appDir, "chrome-extension");
                if (Directory.Exists(parentExt)) extCandidate = parentExt;
            }
            _extensionDir = extCandidate;

            _cfg = ConfigStore.LoadConfig();
            _history = ConfigStore.LoadHistory();

            // Capture WinForms synchronization context right after HUD creation
            _hud = new FloatingHud(
                ToggleVoice,
                CancelVoice,
                OnHudPositionSaved,
                _cfg.hud_x,
                _cfg.hud_y,
                _cfg.always_show_pill);
            _uiCtx = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            _dashboard = new DashboardForm(
                _extensionDir,
                _exePath,
                delegate { return _cfg; },
                GetStatusSnapshot,
                delegate { return new List<HistoryItem>(_history); },
                OnSaveConfig,
                ToggleVoice,
                ToggleStealthBackendWindow,
                delegate(string text) { Win32Typer.SetClipboardText(text); },
                RetypeText,
                ClearHistory);

            InitTray();

            _bridge = new BridgeServer(
                _cfg.port,
                OnBridgeMessage,
                OnBridgeConnectionChanged,
                BuildHealthDict);
            _bridge.Start();

            _hook = new GlobalHotkeyHook(
                _cfg.hotkey_preset,
                ToggleVoice,
                StartVoice,
                StopVoice,
                CancelVoice,
                delegate { return _voiceState == "starting" || _voiceState == "recording" || _voiceState == "transcribing"; });
            _hook.Install();

            string wakeDir = Path.Combine(appDir, "wakeword");
            _wakeWord = new WakeWordEngine(wakeDir, OnWakeWordTriggered, OnWakeWordStatusChanged);
            if (_cfg.wake_word_enabled && _wakeWord.IsInstalled)
            {
                _wakeWord.StartAsync();
            }

            _watchdog = new System.Windows.Forms.Timer();
            _watchdog.Interval = 1000;
            _watchdog.Tick += WatchdogTick;
            _watchdog.Start();

            // Fast 120ms watcher that immediately cloaks any newly spawned stealth AI Studio backend window
            _stealthWatcher = new System.Windows.Forms.Timer();
            _stealthWatcher.Interval = 120;
            _stealthWatcher.Tick += StealthWatchTick;
            _stealthWatcher.Start();

            RefreshTray();

            if (showDashboard)
            {
                ShowDashboard();
            }
        }

        private void InitTray()
        {
            _trayIcons["ready"] = CreateMicIcon(Color.FromArgb(16, 185, 129));
            _trayIcons["recording"] = CreateMicIcon(Color.FromArgb(239, 68, 68));
            _trayIcons["transcribing"] = CreateMicIcon(Color.FromArgb(59, 130, 246));
            _trayIcons["waiting"] = CreateMicIcon(Color.FromArgb(245, 158, 11));

            _trayMenu = new ContextMenuStrip();
            _menuStatus = new ToolStripMenuItem("○ Waiting for Chrome Extension…");
            _menuStatus.Enabled = false;
            _trayMenu.Items.Add(_menuStatus);
            _trayMenu.Items.Add(new ToolStripSeparator());

            _menuToggle = new ToolStripMenuItem("Start Voice Typing");
            _menuToggle.Click += delegate { ToggleVoice(); };
            _trayMenu.Items.Add(_menuToggle);

            _menuWakeWord = new ToolStripMenuItem("Always Listen (\"Hey Google\")");
            _menuWakeWord.CheckOnClick = false;
            _menuWakeWord.Click += delegate
            {
                _cfg.wake_word_enabled = !_cfg.wake_word_enabled;
                OnSaveConfig(_cfg);
                _dashboard.SyncFromConfig();
            };
            _trayMenu.Items.Add(_menuWakeWord);

            _menuStealthToggle = new ToolStripMenuItem("Show Setup Window (Login / Mic)");
            _menuStealthToggle.Click += delegate { ToggleStealthBackendWindow(); };
            _trayMenu.Items.Add(_menuStealthToggle);

            _trayMenu.Items.Add(new ToolStripSeparator());

            _menuAlwaysPill = new ToolStripMenuItem("Always Show Floating Mic Pill");
            _menuAlwaysPill.CheckOnClick = false;
            _menuAlwaysPill.Click += delegate
            {
                _cfg.always_show_pill = !_cfg.always_show_pill;
                OnSaveConfig(_cfg);
                _dashboard.SyncFromConfig();
            };
            _trayMenu.Items.Add(_menuAlwaysPill);

            _menuAutoStart = new ToolStripMenuItem("Start with Windows");
            _menuAutoStart.CheckOnClick = false;
            _menuAutoStart.Click += delegate
            {
                bool next = !ConfigStore.IsAutoStartEnabled();
                ConfigStore.SetAutoStart(next, _exePath);
                RefreshTray();
                _dashboard.SyncFromConfig();
            };
            _trayMenu.Items.Add(_menuAutoStart);

            ToolStripMenuItem dash = new ToolStripMenuItem("Dashboard & Settings…");
            dash.Click += delegate { ShowDashboard(); };
            _trayMenu.Items.Add(dash);

            _trayMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { Shutdown(); };
            _trayMenu.Items.Add(exit);

            _tray = new NotifyIcon();
            _tray.Icon = _trayIcons["waiting"];
            _tray.Text = "VoiceNest";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.Visible = true;
            _tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ShowDashboard();
            };
        }

        private static Icon CreateMicIcon(Color bg)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(bg))
                {
                    g.FillEllipse(b, 1, 1, 30, 30);
                }
                using (SolidBrush w = new SolidBrush(Color.White))
                using (Pen wp = new Pen(Color.White, 2.2f))
                {
                    wp.StartCap = LineCap.Round;
                    wp.EndCap = LineCap.Round;
                    // Mic capsule
                    g.FillEllipse(w, 12.2f, 6.5f, 7.6f, 11.2f);
                    // U cradle
                    g.DrawArc(wp, 9.6f, 10.5f, 12.8f, 10.8f, 0, 180);
                    // Stem & base
                    g.DrawLine(wp, 16f, 21.5f, 16f, 25.0f);
                    g.DrawLine(wp, 12.0f, 25.5f, 20.0f, 25.5f);
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon clone = (Icon)Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return clone;
            }
        }

        private void OnUi(Action action)
        {
            if (_shuttingDown) return;
            try
            {
                _uiCtx.Post(delegate { if (!_shuttingDown) action(); }, null);
            }
            catch { }
        }

        public StatusSnapshot GetStatusSnapshot()
        {
            StatusSnapshot s = new StatusSnapshot();
            s.Connected = _extConnected;
            s.TabReady = _tabReady;
            s.MicPermission = _micPermission;
            s.IsDedicated = _isDedicated;
            s.IsStealthHidden = Win32Stealth.IsAlreadyCloaked(_stealthHwnd);
            s.WakeWordActive = _wakeWord != null && _wakeWord.IsRunning;
            s.WakeWordStatus = _wakeWord != null ? _wakeWord.StatusText : "Off";
            s.VoiceState = _voiceState;
            s.Port = _cfg.port;
            s.LastAiMs = _lastAiMs;
            s.LastPasteMs = _lastPasteMs;
            return s;
        }

        private Dictionary<string, object> BuildHealthDict()
        {
            HotkeyPreset p = ConfigStore.GetPreset(_cfg.hotkey_preset);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["app"] = "VoiceNest";
            d["version"] = "2.3.0";
            d["connected"] = _extConnected;
            d["tab_ready"] = _tabReady;
            d["mic_permission"] = _micPermission;
            d["is_dedicated"] = _isDedicated;
            d["stealth_hidden"] = Win32Stealth.IsAlreadyCloaked(_stealthHwnd);
            d["wake_word_enabled"] = _cfg.wake_word_enabled;
            d["wake_word_active"] = _wakeWord != null && _wakeWord.IsRunning;
            d["wake_word_status"] = _wakeWord != null ? _wakeWord.StatusText : "Off";
            d["voice_state"] = _voiceState;
            d["hotkey_label"] = p.Label;
            d["settle_ms"] = _cfg.settle_ms;
            d["last_ai_ms"] = _lastAiMs;
            d["last_paste_ms"] = _lastPasteMs;
            return d;
        }

        private void ShowDashboard()
        {
            _dashboard.SyncAll();
            if (!_dashboard.Visible) _dashboard.Show();
            if (_dashboard.WindowState == FormWindowState.Minimized)
                _dashboard.WindowState = FormWindowState.Normal;
            _dashboard.Activate();
        }

        private void OnWakeWordTriggered()
        {
            OnUi(delegate
            {
                if (_voiceState == "recording" || _voiceState == "starting")
                {
                    _sessionUsedWakeWord = true;
                    StopVoice();
                }
                else if (_voiceState == "idle")
                {
                    _sessionUsedWakeWord = true;
                    StartVoice();
                }
            });
        }

        private void OnWakeWordStatusChanged(string status)
        {
            OnUi(delegate
            {
                RefreshTray();
                if (_dashboard.Visible) _dashboard.RefreshStatus();
            });
        }

        // --- Voice Actions ---

        public void ToggleVoice()
        {
            if (_voiceState == "recording" || _voiceState == "starting") StopVoice();
            else if (_voiceState == "transcribing") CancelVoice();
            else
            {
                _sessionUsedWakeWord = false;
                StartVoice();
            }
        }

        public void StartVoice()
        {
            if (_voiceState == "starting" || _voiceState == "recording" || _voiceState == "transcribing")
                return;

            if (!_extConnected)
            {
                _hud.SetState("error", "VoiceNest Extension Off", "Load chrome-extension in Chrome", 3000);
                PlayCue(320, 95);
                ShowDashboard();
                return;
            }

            ForegroundInfo fg = Win32Typer.GetForegroundInfo();
            _sessionId++;
            int sid = _sessionId;
            _voiceState = "starting";
            _sessionStartedTick = Stopwatch.GetTimestamp();
            _targetHwnd = fg.Hwnd;
            _targetTitle = fg.Title;
            _nudgedSessionId = 0;

            _hud.SetState("starting", "VoiceNest", "", 0);
            RefreshTray();

            Dictionary<string, object> cmd = new Dictionary<string, object>();
            cmd["type"] = "start_voice";
            cmd["sessionId"] = sid;
            cmd["autoWake"] = false;
            cmd["stealthMode"] = _cfg.stealth_mode;
            cmd["settleMs"] = _cfg.settle_ms;
            _bridge.Send(cmd);
        }

        public void StopVoice()
        {
            if (_voiceState != "starting" && _voiceState != "recording") return;
            int sid = _sessionId;
            _voiceState = "transcribing";
            _sessionStartedTick = Stopwatch.GetTimestamp();
            _hud.SetState("transcribing", "Transcribing…", "", 0);
            RefreshTray();
            PlayCue(640, 60);

            Dictionary<string, object> cmd = new Dictionary<string, object>();
            cmd["type"] = "stop_voice";
            cmd["sessionId"] = sid;
            _bridge.Send(cmd);
        }

        public void CancelVoice()
        {
            if (_voiceState == "idle") return;
            int sid = _sessionId;
            _voiceState = "idle";
            RefreshTray();
            _hud.SetState("info", "Cancelled", "", 850);
            PlayCue(360, 60);

            Dictionary<string, object> cmd = new Dictionary<string, object>();
            cmd["type"] = "cancel_voice";
            cmd["sessionId"] = sid;
            _bridge.Send(cmd);
        }

        public void ToggleStealthBackendWindow()
        {
            IntPtr hwnd = Win32Stealth.IsValid(_stealthHwnd) ? _stealthHwnd : Win32Stealth.FindStealthBackendWindow();
            if (Win32Stealth.IsValid(hwnd))
            {
                _stealthHwnd = hwnd;
                if (Win32Stealth.IsAlreadyCloaked(hwnd))
                {
                    _userRequestedVisibleBackend = true;
                    Win32Stealth.UncloakWindow(hwnd);
                    _hud.SetState("info", "Setup Window Shown", "", 1800);
                }
                else
                {
                    _userRequestedVisibleBackend = false;
                    Win32Stealth.CloakWindow(hwnd);
                    _hud.SetState("info", "VoiceNest Hidden ✓", "", 1400);
                }
                RefreshTray();
                if (_dashboard.Visible) _dashboard.RefreshStatus();
                return;
            }

            // Not open yet -> open visibly for user login / mic setup
            _userRequestedVisibleBackend = true;
            OpenDedicatedAiStudio(true);
        }

        public void OpenDedicatedAiStudio(bool visibleForSetup)
        {
            if (_extConnected)
            {
                Dictionary<string, object> cmd = new Dictionary<string, object>();
                cmd["type"] = "open_voice_window";
                cmd["stealth"] = _cfg.stealth_mode && !visibleForSetup;
                _bridge.Send(cmd);
                if (visibleForSetup)
                {
                    _hud.SetState("info", "Opening Setup Window…", "", 2000);
                }
                return;
            }
            try
            {
                string[] chromes = new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
                };
                for (int i = 0; i < chromes.Length; i++)
                {
                    if (File.Exists(chromes[i]))
                    {
                        Process.Start(chromes[i], "--app=https://aistudio.google.com/prompts/new_chat#voice-bridge");
                        return;
                    }
                }
                Process.Start("https://aistudio.google.com/prompts/new_chat#voice-bridge");
            }
            catch { }
        }

        private void StealthWatchTick(object sender, EventArgs e)
        {
            if (_shuttingDown) return;
            if (!Win32Stealth.IsValid(_stealthHwnd))
            {
                _stealthHwnd = Win32Stealth.FindStealthBackendWindow();
            }
            if (!Win32Stealth.IsValid(_stealthHwnd)) return;

            if (_cfg.stealth_mode && !_userRequestedVisibleBackend)
            {
                if (!Win32Stealth.IsAlreadyCloaked(_stealthHwnd))
                {
                    if (Win32Stealth.CloakWindow(_stealthHwnd))
                    {
                        RefreshTray();
                        if (_dashboard.Visible) _dashboard.RefreshStatus();
                    }
                }
            }
        }

        // --- Bridge Callbacks (Background Thread -> Marshaled cleanly) ---

        private void OnBridgeConnectionChanged(bool connected)
        {
            _extConnected = connected;
            if (!connected)
            {
                _tabReady = false;
                _isDedicated = false;
                _micPermission = "unknown";
            }
            else
            {
                Dictionary<string, object> q = new Dictionary<string, object>();
                q["type"] = "get_status";
                _bridge.Send(q);
                // Silently pre-warm the invisible stealth voice backend so the very first hotkey is instant!
                if (_cfg.stealth_mode)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Thread.Sleep(500);
                        if (_extConnected && !_tabReady && _cfg.stealth_mode)
                        {
                            Dictionary<string, object> pw = new Dictionary<string, object>();
                            pw["type"] = "ensure_stealth_backend";
                            _bridge.Send(pw);
                        }
                    });
                }
            }

            OnUi(delegate
            {
                if (!connected && _voiceState != "idle")
                {
                    _voiceState = "idle";
                    _hud.SetState("error", "Extension Disconnected", "", 2200);
                }
                RefreshTray();
                if (_dashboard.Visible) _dashboard.RefreshStatus();
            });
        }

        private void OnBridgeMessage(Dictionary<string, object> msg)
        {
            string mtype = GetStr(msg, "type", "");

            if (mtype == "status")
            {
                _tabReady = GetBool(msg, "tabReady") && GetBool(msg, "sttFound");
                _isDedicated = GetBool(msg, "isDedicated");
                _micPermission = GetStr(msg, "micPermission", "unknown");
                OnUi(delegate
                {
                    RefreshTray();
                    if (_dashboard.Visible) _dashboard.RefreshStatus();
                });
                return;
            }

            if (mtype == "state")
            {
                int sid = GetInt(msg, "sessionId", -1);
                if (sid >= 0 && sid != _sessionId) return;
                string st = GetStr(msg, "state", "idle");
                string detail = GetStr(msg, "message", "");

                if (st == "nudged")
                {
                    _nudgedSessionId = _sessionId;
                    return;
                }

                OnUi(delegate
                {
                    if (st == "opening")
                    {
                        _hud.SetState("starting", "VoiceNest", "", 0);
                    }
                    else if (st == "recording")
                    {
                        _voiceState = "recording";
                        _sessionStartedTick = Stopwatch.GetTimestamp();
                        if (_nudgedSessionId == _sessionId && _targetHwnd != IntPtr.Zero)
                        {
                            IntPtr hwnd = _targetHwnd;
                            ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(90); Win32Typer.RestoreForegroundWindow(hwnd); });
                        }
                        _hud.SetState("recording", "Listening…", "", 0);
                        PlayCue(880, 55);
                    }
                    else if (st == "transcribing")
                    {
                        _voiceState = "transcribing";
                        _sessionStartedTick = Stopwatch.GetTimestamp();
                        _hud.SetState("transcribing", "Transcribing…", "", 0);
                    }
                    else if (st == "error")
                    {
                        _voiceState = "idle";
                        _hud.SetState("error", string.IsNullOrEmpty(detail) ? "Voice failed" : detail, "", 2800);
                        PlayCue(300, 100);
                    }
                    else if (st == "idle")
                    {
                        _voiceState = "idle";
                        _hud.SetState("idle", "VoiceNest", "", 0);
                    }
                    RefreshTray();
                    if (_dashboard.Visible) _dashboard.RefreshStatus();
                });
                return;
            }

            if (mtype == "transcript")
            {
                int sid = GetInt(msg, "sessionId", -1);
                if (sid >= 0 && sid != _sessionId) return;
                string text = GetStr(msg, "text", "").Trim();
                // Always strip trailing/leading "Hey Google" / "হে গুগল" when wake word is enabled or triggered
                if (_sessionUsedWakeWord || _cfg.wake_word_enabled)
                {
                    text = WakeWordEngine.StripWakePhrase(text);
                }
                _sessionUsedWakeWord = false;
                bool alreadyInBox = GetBool(msg, "alreadyInFocusedBox");
                int aiMs = GetInt(msg, "transcribeMs", 0);
                if (aiMs <= 0 && _sessionStartedTick > 0)
                {
                    aiMs = (int)((Stopwatch.GetTimestamp() - _sessionStartedTick) * 1000 / Stopwatch.Frequency);
                }

                // FAST PATH: Execute Win32 paste IMMEDIATELY on this background thread (zero UI-hop wait!)
                if (text.Length == 0)
                {
                    OnUi(delegate
                    {
                        _voiceState = "idle";
                        RefreshTray();
                        _hud.SetState("info", "No speech detected", "", 1400);
                    });
                    return;
                }

                int pasteMs = 0;
                bool ok = true;
                string modeUsed = "direct";

                if (!alreadyInBox)
                {
                    if (_nudgedSessionId == _sessionId && _targetHwnd != IntPtr.Zero)
                    {
                        if (Win32Typer.GetForegroundWindow() != _targetHwnd)
                        {
                            Win32Typer.RestoreForegroundWindow(_targetHwnd);
                            Thread.Sleep(50);
                        }
                    }
                    ok = Win32Typer.TypeTextIntoActiveWindow(
                        text,
                        _cfg.typing_method,
                        _cfg.add_trailing_space,
                        _cfg.keep_in_clipboard,
                        out pasteMs,
                        out modeUsed);
                    if (!ok) Win32Typer.SetClipboardText(text);
                }

                _lastAiMs = aiMs;
                _lastPasteMs = pasteMs;

                OnUi(delegate
                {
                    _voiceState = "idle";
                    RecordHistory(text, _targetTitle, aiMs, pasteMs);
                    if (alreadyInBox)
                    {
                        _hud.SetState("done", "Typed ✓", text, 1800);
                        PlayCue(1040, 50);
                    }
                    else if (ok)
                    {
                        _hud.SetState("done", "Typed ✓", text, 1800);
                        PlayCue(1040, 50);
                    }
                    else
                    {
                        _hud.SetState("error", "Copied to clipboard (" + modeUsed + ")", text, 3000);
                        PlayCue(360, 80);
                    }
                    RefreshTray();
                    if (_dashboard.Visible)
                    {
                        _dashboard.RefreshStatus();
                        _dashboard.RefreshHistory();
                    }
                });
            }
        }

        private void RetypeText(string text)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                int ms;
                string mode;
                bool ok = Win32Typer.TypeTextIntoActiveWindow(
                    text, _cfg.typing_method, _cfg.add_trailing_space, _cfg.keep_in_clipboard, out ms, out mode);
                OnUi(delegate
                {
                    _hud.SetState(ok ? "done" : "error", ok ? string.Format("Re-typed ✓  ⚡ {0}ms", Math.Max(1, ms)) : "Re-type failed", text, 1800);
                });
            });
        }

        private void RecordHistory(string text, string target, int aiMs, int pasteMs)
        {
            HistoryItem item = new HistoryItem();
            item.ts = (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            item.text = text;
            item.target = target;
            item.ai_ms = aiMs;
            item.paste_ms = pasteMs;
            _history.Insert(0, item);
            if (_history.Count > 50) _history.RemoveRange(50, _history.Count - 50);
            ConfigStore.SaveHistory(_history);
        }

        private void ClearHistory()
        {
            _history.Clear();
            ConfigStore.SaveHistory(_history);
            _dashboard.RefreshHistory();
        }

        private void OnSaveConfig(AppConfig cfg)
        {
            _cfg = cfg;
            ConfigStore.SaveConfig(_cfg);
            _hook.SetPreset(_cfg.hotkey_preset);
            HotkeyPreset p = ConfigStore.GetPreset(_cfg.hotkey_preset);
            _hud.SetAlwaysShow(_cfg.always_show_pill, p.Label);
            if (!_cfg.stealth_mode && Win32Stealth.IsValid(_stealthHwnd) && Win32Stealth.IsAlreadyCloaked(_stealthHwnd))
            {
                _userRequestedVisibleBackend = true;
                Win32Stealth.UncloakWindow(_stealthHwnd);
            }
            else if (_cfg.stealth_mode && Win32Stealth.IsValid(_stealthHwnd) && !Win32Stealth.IsAlreadyCloaked(_stealthHwnd))
            {
                _userRequestedVisibleBackend = false;
                Win32Stealth.CloakWindow(_stealthHwnd);
            }
            if (_wakeWord != null)
            {
                if (_cfg.wake_word_enabled && !_wakeWord.IsRunning) _wakeWord.StartAsync();
                else if (!_cfg.wake_word_enabled && _wakeWord.IsRunning) _wakeWord.Stop();
            }
            RefreshTray();
        }

        private void OnHudPositionSaved(int x, int y)
        {
            _cfg.hud_x = x;
            _cfg.hud_y = y;
            ConfigStore.SaveConfig(_cfg);
        }

        private void RefreshTray()
        {
            HotkeyPreset p = ConfigStore.GetPreset(_cfg.hotkey_preset);
            string key;
            string tip;

            if (_voiceState == "recording")
            {
                key = "recording";
                tip = "VoiceNest — Listening…";
            }
            else if (_voiceState == "transcribing")
            {
                key = "transcribing";
                tip = "VoiceNest — Transcribing…";
            }
            else if (_extConnected && _tabReady)
            {
                key = "ready";
                tip = "VoiceNest — Ready (" + p.ShortKey + ")";
            }
            else if (_extConnected)
            {
                key = "waiting";
                tip = "VoiceNest — Standby";
            }
            else
            {
                key = "waiting";
                tip = "VoiceNest — Waiting for Chrome";
            }

            _tray.Icon = _trayIcons[key];
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

            _menuStatus.Text = (_extConnected && _tabReady)
                ? "● VoiceNest Ready"
                : (_extConnected ? "◐ Extension Connected (Standby)" : "○ Waiting for VoiceNest Extension…");
            _menuToggle.Text = (_voiceState == "recording" || _voiceState == "transcribing")
                ? ("Stop VoiceNest  [" + p.ShortKey + "]")
                : ("Start VoiceNest  [" + p.ShortKey + "]");
            _menuAlwaysPill.Checked = _cfg.always_show_pill;
            _menuAutoStart.Checked = ConfigStore.IsAutoStartEnabled();
            if (_menuWakeWord != null)
            {
                _menuWakeWord.Checked = _cfg.wake_word_enabled && _wakeWord != null && _wakeWord.IsRunning;
                _menuWakeWord.Text = (_wakeWord != null && !_wakeWord.IsInstalled)
                    ? "Always Listen (\"Hey Google\") — Pack Missing"
                    : "Always Listen (\"Hey Google\")";
            }
            if (_menuStealthToggle != null)
            {
                bool hidden = Win32Stealth.IsAlreadyCloaked(_stealthHwnd);
                _menuStealthToggle.Text = hidden
                    ? "Show Setup Window (Login / Mic)"
                    : (Win32Stealth.IsValid(_stealthHwnd) ? "Hide Setup Window (Stealth)" : "Open Setup Window (Login / Mic)");
            }
        }

        private void WatchdogTick(object sender, EventArgs e)
        {
            if (_shuttingDown || _voiceState == "idle") return;
            double secs = (double)(Stopwatch.GetTimestamp() - _sessionStartedTick) / Stopwatch.Frequency;
            if (_voiceState == "starting" && secs > 12.0)
            {
                _voiceState = "idle";
                _hud.SetState("error", "VoiceNest timed out", "", 2400);
                RefreshTray();
            }
            else if (_voiceState == "transcribing" && secs > 25.0)
            {
                _voiceState = "idle";
                _hud.SetState("info", "Transcription timed out", "", 2000);
                RefreshTray();
            }
        }

        private void PlayCue(uint freq, uint durMs)
        {
            if (!_cfg.sound_feedback) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Beep(freq, durMs); } catch { }
            });
        }

        public void Shutdown()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            try { _watchdog.Stop(); } catch { }
            try { _stealthWatcher.Stop(); } catch { }
            // Cleanly close our hidden stealth backend window so no invisible Chrome window is left orphaned!
            if (Win32Stealth.IsValid(_stealthHwnd) && Win32Stealth.IsAlreadyCloaked(_stealthHwnd))
            {
                try
                {
                    Dictionary<string, object> closeCmd = new Dictionary<string, object>();
                    closeCmd["type"] = "close_voice_window";
                    _bridge.Send(closeCmd);
                }
                catch { }
                Win32Stealth.CloseWindow(_stealthHwnd);
            }
            try { _hook.Dispose(); } catch { }
            try { if (_wakeWord != null) _wakeWord.Dispose(); } catch { }
            try { _bridge.Stop(); } catch { }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            try { _hud.Dispose(); } catch { }
            try { _dashboard.Dispose(); } catch { }
            foreach (Icon ic in _trayIcons.Values) { try { ic.Dispose(); } catch { } }
            ExitThread();
        }

        private static string GetStr(Dictionary<string, object> d, string k, string fallback)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return fallback;
        }

        private static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { }
            }
            return false;
        }

        private static int GetInt(Dictionary<string, object> d, string k, int fallback)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToInt32(v); } catch { }
            }
            return fallback;
        }
    }

    internal static class Program
    {
        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int awareness);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            try { SetProcessDpiAwareness(2); }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\AIStudioVoiceTyperSingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "VoiceNest is already running in your Windows System Tray.",
                        ConfigStore.AppName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                bool showDashboard = false;
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--dashboard" || args[i] == "--show")
                        showDashboard = true;
                }

                Application.Run(new VoiceTyperContext(showDashboard));
            }
        }
    }
}
