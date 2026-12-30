using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AIStudioVoiceTyper
{
    public sealed class StatusSnapshot
    {
        public bool Connected;
        public bool TabReady;
        public string MicPermission;
        public bool IsDedicated;
        public bool IsStealthHidden;
        public bool WakeWordActive;
        public string WakeWordStatus;
        public string VoiceState;
        public int Port;
        public int LastAiMs;
        public int LastPasteMs;
    }

    public sealed class DashboardForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(11, 17, 32);
        private static readonly Color Card = Color.FromArgb(17, 24, 39);
        private static readonly Color CardAlt = Color.FromArgb(30, 41, 59);
        private static readonly Color BorderCol = Color.FromArgb(51, 65, 85);
        private static readonly Color TextCol = Color.FromArgb(248, 250, 252);
        private static readonly Color MutedCol = Color.FromArgb(148, 163, 184);
        private static readonly Color AccentCol = Color.FromArgb(37, 99, 235);
        private static readonly Color GreenCol = Color.FromArgb(16, 185, 129);
        private static readonly Color AmberCol = Color.FromArgb(245, 158, 11);
        private static readonly Color RedCol = Color.FromArgb(239, 68, 68);

        private readonly string _extensionDir;
        private readonly string _exePath;
        private readonly Func<AppConfig> _getConfig;
        private readonly Func<StatusSnapshot> _getStatus;
        private readonly Func<List<HistoryItem>> _getHistory;
        private readonly Action<AppConfig> _onSaveConfig;
        private readonly Action _onToggleVoice;
        private readonly Action _onToggleStealthWindow;
        private readonly Action<string> _onCopyText;
        private readonly Action<string> _onRetypeText;
        private readonly Action _onClearHistory;

        private Label _dotLbl;
        private Label _statusLbl;
        private Label _detailLbl;
        private Label _speedLbl;
        private Label _toastLbl;
        private Button _toggleBtn;
        private Button _stealthWinBtn;

        private ComboBox _presetBox;
        private ComboBox _speedBox;
        private ComboBox _typingBox;
        private CheckBox _autoStartChk;
        private CheckBox _trailingChk;
        private CheckBox _keepClipChk;
        private CheckBox _soundChk;
        private CheckBox _alwaysPillChk;
        private CheckBox _stealthModeChk;
        private CheckBox _wakeWordChk;
        private FlowLayoutPanel _historyPanel;
        private bool _loadingUi;

        public DashboardForm(
            string extensionDir,
            string exePath,
            Func<AppConfig> getConfig,
            Func<StatusSnapshot> getStatus,
            Func<List<HistoryItem>> getHistory,
            Action<AppConfig> onSaveConfig,
            Action onToggleVoice,
            Action onToggleStealthWindow,
            Action<string> onCopyText,
            Action<string> onRetypeText,
            Action onClearHistory)
        {
            _extensionDir = extensionDir;
            _exePath = exePath;
            _getConfig = getConfig;
            _getStatus = getStatus;
            _getHistory = getHistory;
            _onSaveConfig = onSaveConfig;
            _onToggleVoice = onToggleVoice;
            _onToggleStealthWindow = onToggleStealthWindow;
            _onCopyText = onCopyText;
            _onRetypeText = onRetypeText;
            _onClearHistory = onClearHistory;

            Text = "VoiceNest — Dashboard & Settings";
            Size = new Size(640, 740);
            MinimumSize = new Size(580, 650);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            ForeColor = TextCol;
            Font = new Font("Segoe UI", 9.5f);

            BuildUi();
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        private void BuildUi()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(16);
            root.BackColor = Bg;
            Controls.Add(root);

            // Header
            Label title = new Label();
            title.Text = "VoiceNest  ⚡ Ultra";
            title.Font = new Font("Segoe UI", 14.5f, FontStyle.Bold);
            title.ForeColor = TextCol;
            title.AutoSize = true;
            title.Location = new Point(16, 12);
            root.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "বাংলা ও ইংরেজি আল্ট্রা-ফাস্ট ভয়েস টাইপিং · Native 64-bit Windows App";
            sub.Font = new Font("Nirmala UI", 9f);
            sub.ForeColor = MutedCol;
            sub.AutoSize = true;
            sub.Location = new Point(17, 42);
            root.Controls.Add(sub);

            // Status Card
            Panel scard = MakeCard(16, 70, 590, 122);
            scard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            root.Controls.Add(scard);

            _dotLbl = new Label();
            _dotLbl.Text = "●";
            _dotLbl.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            _dotLbl.ForeColor = AmberCol;
            _dotLbl.AutoSize = true;
            _dotLbl.Location = new Point(12, 10);
            scard.Controls.Add(_dotLbl);

            _statusLbl = new Label();
            _statusLbl.Text = "Waiting for Chrome Extension…";
            _statusLbl.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            _statusLbl.ForeColor = TextCol;
            _statusLbl.AutoSize = true;
            _statusLbl.Location = new Point(34, 12);
            scard.Controls.Add(_statusLbl);

            _speedLbl = new Label();
            _speedLbl.Text = "⚡ Ultra Mode";
            _speedLbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _speedLbl.ForeColor = GreenCol;
            _speedLbl.AutoSize = true;
            _speedLbl.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _speedLbl.Location = new Point(450, 14);
            scard.Controls.Add(_speedLbl);

            _detailLbl = new Label();
            _detailLbl.Text = "Load chrome-extension in chrome://extensions (Developer Mode).";
            _detailLbl.Font = new Font("Nirmala UI", 8.8f);
            _detailLbl.ForeColor = MutedCol;
            _detailLbl.Location = new Point(14, 38);
            _detailLbl.Size = new Size(560, 36);
            _detailLbl.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            scard.Controls.Add(_detailLbl);

            _toggleBtn = MakeButton("🎙 Start Voice", AccentCol, Color.White, 14, 80, 134, 30);
            _toggleBtn.Click += delegate { if (_onToggleVoice != null) _onToggleVoice(); };
            scard.Controls.Add(_toggleBtn);

            _stealthWinBtn = MakeButton("Show Setup Window", CardAlt, TextCol, 156, 80, 174, 30);
            _stealthWinBtn.Click += delegate { if (_onToggleStealthWindow != null) _onToggleStealthWindow(); };
            scard.Controls.Add(_stealthWinBtn);

            Button copyExtBtn = MakeButton("Copy Ext Path", CardAlt, MutedCol, 338, 80, 108, 30);
            copyExtBtn.Click += delegate
            {
                if (_onCopyText != null) _onCopyText(_extensionDir);
                FlashToast("Extension path copied ✓");
            };
            scard.Controls.Add(copyExtBtn);

            Button folderBtn = MakeButton("Open Folder", CardAlt, MutedCol, 454, 80, 118, 30);
            folderBtn.Click += delegate
            {
                try { Process.Start("explorer.exe", Path.GetDirectoryName(_exePath)); } catch { }
            };
            scard.Controls.Add(folderBtn);

            // Settings Card
            Panel cfgCard = MakeCard(16, 204, 590, 294);
            cfgCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            root.Controls.Add(cfgCard);

            Label cfgHead = new Label();
            cfgHead.Text = "Settings & Ultra Speed Tuning";
            cfgHead.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            cfgHead.ForeColor = TextCol;
            cfgHead.AutoSize = true;
            cfgHead.Location = new Point(14, 10);
            cfgCard.Controls.Add(cfgHead);

            AddLabel(cfgCard, "Global Hotkey:", 14, 41);
            _presetBox = MakeCombo(145, 37, 425);
            for (int i = 0; i < ConfigStore.Presets.Length; i++)
                _presetBox.Items.Add(ConfigStore.Presets[i].Label);
            _presetBox.SelectedIndexChanged += delegate { SaveFromUi(); };
            cfgCard.Controls.Add(_presetBox);

            AddLabel(cfgCard, "Response Speed:", 14, 73);
            _speedBox = MakeCombo(145, 69, 425);
            _speedBox.Items.Add("Ultra Mode — 35ms settle (Fastest, Instant)");
            _speedBox.Items.Add("Balanced — 80ms settle");
            _speedBox.Items.Add("Safe — 180ms settle (Slow networks)");
            _speedBox.SelectedIndexChanged += delegate { SaveFromUi(); };
            cfgCard.Controls.Add(_speedBox);

            AddLabel(cfgCard, "Typing Engine:", 14, 105);
            _typingBox = MakeCombo(145, 101, 425);
            _typingBox.Items.Add("Smart Paste + Async Restore (~2ms, Best for Bangla)");
            _typingBox.Items.Add("Direct Unicode SendInput (No Clipboard)");
            _typingBox.SelectedIndexChanged += delegate { SaveFromUi(); };
            cfgCard.Controls.Add(_typingBox);

            _autoStartChk = AddCheck(cfgCard, "Start automatically with Windows", 14, 138);
            _trailingChk = AddCheck(cfgCard, "Add trailing space after each phrase", 300, 138);
            _soundChk = AddCheck(cfgCard, "Subtle sound cues on start / typed", 14, 168);
            _keepClipChk = AddCheck(cfgCard, "Keep transcript on clipboard", 300, 168);
            _alwaysPillChk = AddCheck(cfgCard, "Always show compact floating mic pill", 14, 198);
            _stealthModeChk = AddCheck(cfgCard, "Stealth Invisible Backend (hide background window from screen & taskbar)", 14, 228);
            _wakeWordChk = AddCheck(cfgCard, "Always Listen — Say \"Hey Google\" to Start & Stop (100% Offline)", 14, 258);

            // History Card
            Panel hCard = MakeCard(16, 510, 590, 178);
            hCard.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            root.Controls.Add(hCard);

            Label hHead = new Label();
            hHead.Text = "Recent Transcripts";
            hHead.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            hHead.ForeColor = TextCol;
            hHead.AutoSize = true;
            hHead.Location = new Point(14, 10);
            hCard.Controls.Add(hHead);

            _toastLbl = new Label();
            _toastLbl.Text = "";
            _toastLbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _toastLbl.ForeColor = GreenCol;
            _toastLbl.AutoSize = true;
            _toastLbl.Location = new Point(155, 12);
            hCard.Controls.Add(_toastLbl);

            Button clearBtn = MakeButton("Clear", Card, MutedCol, 515, 7, 60, 24);
            clearBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            clearBtn.Click += delegate { if (_onClearHistory != null) _onClearHistory(); };
            hCard.Controls.Add(clearBtn);

            _historyPanel = new FlowLayoutPanel();
            _historyPanel.Location = new Point(12, 36);
            _historyPanel.Size = new Size(564, 158);
            _historyPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _historyPanel.AutoScroll = true;
            _historyPanel.FlowDirection = FlowDirection.TopDown;
            _historyPanel.WrapContents = false;
            _historyPanel.BackColor = Card;
            hCard.Controls.Add(_historyPanel);
        }

        private Panel MakeCard(int x, int y, int w, int h)
        {
            Panel p = new Panel();
            p.Location = new Point(x, y);
            p.Size = new Size(w, h);
            p.BackColor = Card;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(BorderCol, 1f))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                }
            };
            return p;
        }

        private void AddLabel(Control parent, string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = MutedCol;
            l.AutoSize = true;
            l.Location = new Point(x, y);
            parent.Controls.Add(l);
        }

        private ComboBox MakeCombo(int x, int y, int w)
        {
            ComboBox cb = new ComboBox();
            cb.Location = new Point(x, y);
            cb.Size = new Size(w, 26);
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = CardAlt;
            cb.ForeColor = TextCol;
            cb.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            return cb;
        }

        private CheckBox AddCheck(Control parent, string text, int x, int y)
        {
            CheckBox chk = new CheckBox();
            chk.Text = text;
            chk.Location = new Point(x, y);
            chk.AutoSize = true;
            chk.ForeColor = TextCol;
            chk.BackColor = Card;
            chk.CheckedChanged += delegate { SaveFromUi(); };
            parent.Controls.Add(chk);
            return chk;
        }

        private Button MakeButton(string text, Color bg, Color fg, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = BorderCol;
            b.FlatAppearance.BorderSize = 1;
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Cursor = Cursors.Hand;
            b.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            return b;
        }

        public void SyncAll()
        {
            SyncFromConfig();
            RefreshStatus();
            RefreshHistory();
        }

        public void SyncFromConfig()
        {
            _loadingUi = true;
            try
            {
                AppConfig cfg = _getConfig();
                HotkeyPreset p = ConfigStore.GetPreset(cfg.hotkey_preset);
                int idx = _presetBox.Items.IndexOf(p.Label);
                _presetBox.SelectedIndex = idx >= 0 ? idx : 0;

                if (cfg.settle_ms <= 50) _speedBox.SelectedIndex = 0;
                else if (cfg.settle_ms <= 120) _speedBox.SelectedIndex = 1;
                else _speedBox.SelectedIndex = 2;

                _typingBox.SelectedIndex = string.Equals(cfg.typing_method, "unicode", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                _autoStartChk.Checked = ConfigStore.IsAutoStartEnabled();
                _trailingChk.Checked = cfg.add_trailing_space;
                _keepClipChk.Checked = cfg.keep_in_clipboard;
                _soundChk.Checked = cfg.sound_feedback;
                _alwaysPillChk.Checked = cfg.always_show_pill;
                _stealthModeChk.Checked = cfg.stealth_mode;
                _wakeWordChk.Checked = cfg.wake_word_enabled;
            }
            finally
            {
                _loadingUi = false;
            }
        }

        private void SaveFromUi()
        {
            if (_loadingUi) return;
            AppConfig cfg = _getConfig();

            int pIdx = _presetBox.SelectedIndex;
            if (pIdx >= 0 && pIdx < ConfigStore.Presets.Length)
                cfg.hotkey_preset = ConfigStore.Presets[pIdx].Id;

            if (_speedBox.SelectedIndex == 0) cfg.settle_ms = 35;
            else if (_speedBox.SelectedIndex == 1) cfg.settle_ms = 80;
            else cfg.settle_ms = 180;

            cfg.typing_method = _typingBox.SelectedIndex == 1 ? "unicode" : "clipboard";
            cfg.add_trailing_space = _trailingChk.Checked;
            cfg.keep_in_clipboard = _keepClipChk.Checked;
            cfg.sound_feedback = _soundChk.Checked;
            cfg.always_show_pill = _alwaysPillChk.Checked;
            cfg.stealth_mode = _stealthModeChk.Checked;
            cfg.wake_word_enabled = _wakeWordChk.Checked;
            cfg.auto_wake_window = false;

            ConfigStore.SetAutoStart(_autoStartChk.Checked, _exePath);
            if (_onSaveConfig != null) _onSaveConfig(cfg);
            FlashToast("Saved ✓");
        }

        public void RefreshStatus()
        {
            if (IsDisposed) return;
            StatusSnapshot st = _getStatus();

            if (st.Connected && st.TabReady)
            {
                _dotLbl.ForeColor = st.VoiceState == "recording" ? RedCol : GreenCol;
                _statusLbl.Text = st.VoiceState == "recording"
                    ? "VoiceNest Listening…"
                    : "VoiceNest Ready";
                string tabKind = st.IsDedicated
                    ? (st.IsStealthHidden ? "Stealth Hidden ✓" : "Dedicated Window")
                    : "Active Tab";
                string ww = string.IsNullOrEmpty(st.WakeWordStatus) ? "Off" : st.WakeWordStatus;
                _detailLbl.Text = string.Format("Backend: {0} · Mic: {1} · Wake Word: {2}", tabKind, st.MicPermission, ww);
            }
            else if (st.Connected)
            {
                _dotLbl.ForeColor = AmberCol;
                _statusLbl.Text = "VoiceNest Extension Connected — Standby";
                string ww = string.IsNullOrEmpty(st.WakeWordStatus) ? "Off" : st.WakeWordStatus;
                _detailLbl.Text = "Say \"Hey Google\" or press your hotkey · Wake Word: " + ww;
            }
            else
            {
                _dotLbl.ForeColor = AmberCol;
                _statusLbl.Text = string.Format("Waiting for VoiceNest Extension on port {0}…", st.Port);
                _detailLbl.Text = "Load unpacked extension folder in chrome://extensions:\n" + _extensionDir;
            }

            if (_stealthWinBtn != null)
            {
                _stealthWinBtn.Text = st.IsStealthHidden
                    ? "Show Setup Window"
                    : (st.IsDedicated ? "Hide to Stealth" : "Open Setup Window");
            }

            if (st.LastPasteMs > 0 || st.LastAiMs > 0)
            {
                _speedLbl.Text = string.Format("⚡ Paste: {0}ms · AI: {1}ms", st.LastPasteMs, st.LastAiMs);
                _speedLbl.Location = new Point(Math.Max(340, _speedLbl.Parent.Width - _speedLbl.Width - 14), 14);
            }

            if (st.VoiceState == "recording" || st.VoiceState == "transcribing")
            {
                _toggleBtn.Text = "⏹ Stop Voice";
                _toggleBtn.BackColor = RedCol;
            }
            else
            {
                _toggleBtn.Text = "🎙 Start Voice";
                _toggleBtn.BackColor = AccentCol;
            }
        }

        public void RefreshHistory()
        {
            if (IsDisposed) return;
            _historyPanel.SuspendLayout();
            try
            {
                _historyPanel.Controls.Clear();
                List<HistoryItem> items = _getHistory();
                if (items == null || items.Count == 0)
                {
                    Label empty = new Label();
                    empty.Text = "No transcripts yet. Click into Notepad or any app and press your hotkey!";
                    empty.ForeColor = MutedCol;
                    empty.Font = new Font("Nirmala UI", 9f);
                    empty.AutoSize = true;
                    empty.Margin = new Padding(4, 8, 4, 4);
                    _historyPanel.Controls.Add(empty);
                    return;
                }

                int cardW = Math.Max(460, _historyPanel.ClientSize.Width - 24);
                int count = Math.Min(items.Count, 20);
                for (int i = 0; i < count; i++)
                {
                    HistoryItem item = items[i];
                    Panel row = new Panel();
                    row.Width = cardW;
                    row.BackColor = CardAlt;
                    row.Margin = new Padding(0, 0, 0, 6);
                    row.Padding = new Padding(8);

                    DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(item.ts).ToLocalTime();
                    string meta = dt.ToString("hh:mm:ss tt");
                    if (!string.IsNullOrEmpty(item.target))
                    {
                        string t = item.target.Length > 34 ? item.target.Substring(0, 34) + "…" : item.target;
                        meta += " · " + t;
                    }
                    if (item.paste_ms > 0 || item.ai_ms > 0)
                    {
                        meta += string.Format(" · ⚡ {0}ms paste / {1}ms AI", item.paste_ms, item.ai_ms);
                    }

                    Label ml = new Label();
                    ml.Text = meta;
                    ml.ForeColor = MutedCol;
                    ml.Font = new Font("Segoe UI", 7.8f);
                    ml.AutoSize = true;
                    ml.Location = new Point(8, 6);
                    row.Controls.Add(ml);

                    Label tl = new Label();
                    tl.Text = item.text;
                    tl.ForeColor = TextCol;
                    tl.Font = new Font("Nirmala UI", 9.8f);
                    tl.MaximumSize = new Size(cardW - 20, 0);
                    tl.AutoSize = true;
                    tl.Location = new Point(8, 24);
                    row.Controls.Add(tl);

                    int btnY = tl.Bottom + 6;
                    string txtCopy = item.text;

                    Button cpBtn = MakeButton("Copy", Color.FromArgb(51, 65, 85), TextCol, cardW - 156, btnY, 64, 24);
                    cpBtn.Click += delegate
                    {
                        if (_onCopyText != null) _onCopyText(txtCopy);
                        FlashToast("Copied ✓");
                    };
                    row.Controls.Add(cpBtn);

                    Button rtBtn = MakeButton("Type in 2s", AccentCol, Color.White, cardW - 86, btnY, 78, 24);
                    rtBtn.Click += delegate
                    {
                        FlashToast("Switch to app — typing in 2s…");
                        System.Windows.Forms.Timer tmr = new System.Windows.Forms.Timer();
                        tmr.Interval = 2000;
                        tmr.Tick += delegate
                        {
                            tmr.Stop();
                            tmr.Dispose();
                            if (_onRetypeText != null) _onRetypeText(txtCopy);
                        };
                        tmr.Start();
                    };
                    row.Controls.Add(rtBtn);

                    row.Height = btnY + 32;
                    _historyPanel.Controls.Add(row);
                }
            }
            finally
            {
                _historyPanel.ResumeLayout();
            }
        }

        public void FlashToast(string msg)
        {
            if (IsDisposed) return;
            _toastLbl.Text = msg;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 2000;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                if (!IsDisposed) _toastLbl.Text = "";
            };
            t.Start();
        }
    }
}
