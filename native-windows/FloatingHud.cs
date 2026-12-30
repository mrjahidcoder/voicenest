using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIStudioVoiceTyper
{
    /// <summary>
    /// 60 FPS per-pixel alpha glassmorphic floating pill HUD (WS_EX_LAYERED | WS_EX_NOACTIVATE).
    /// Smooth anti-aliased edges, zero focus stealing, crisp Bangla + English rendering.
    /// </summary>
    public sealed class FloatingHud : Form
    {
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        private const int SW_HIDE = 0;
        private const int SW_SHOWNOACTIVATE = 4;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x02;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private readonly Action _onPrimaryClick;
        private readonly Action _onCancelClick;
        private readonly Action<int, int> _onPositionSaved;

        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly System.Windows.Forms.Timer _hideTimer;

        private string _state = "idle";
        private string _title = "VoiceNest";
        private string _subtitle = "";
        private bool _alwaysShow;
        private bool _isShown;
        private double _phase;

        private int _hudX;
        private int _hudY;
        private int _hudW = 240;
        private int _hudH = 52;

        private bool _dragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private Point _dragStartPos;

        public FloatingHud(
            Action onPrimaryClick,
            Action onCancelClick,
            Action<int, int> onPositionSaved,
            int initialX,
            int initialY,
            bool alwaysShow)
        {
            _onPrimaryClick = onPrimaryClick;
            _onCancelClick = onCancelClick;
            _onPositionSaved = onPositionSaved;
            _alwaysShow = alwaysShow;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            _hudX = (initialX >= 0 && initialX < area.Right - 80) ? initialX : area.Left + (area.Width - _hudW) / 2;
            _hudY = (initialY >= 0 && initialY < area.Bottom - 60) ? initialY : area.Bottom - _hudH - 18;
            Bounds = new Rectangle(_hudX, _hudY, _hudW, _hudH);

            // Force handle creation so UpdateLayeredWindow works immediately
            IntPtr _ = Handle;

            _animTimer = new System.Windows.Forms.Timer();
            _animTimer.Interval = 16; // ~60 FPS silky animation
            _animTimer.Tick += delegate(object s, EventArgs e)
            {
                if (_isShown && (_state == "recording" || _state == "transcribing" || _state == "starting"))
                {
                    _phase += 0.14;
                    RenderLayered();
                }
            };
            _animTimer.Start();

            _hideTimer = new System.Windows.Forms.Timer();
            _hideTimer.Tick += delegate(object s, EventArgs e)
            {
                _hideTimer.Stop();
                if (_state == "done" || _state == "error" || _state == "info")
                {
                    _state = "idle";
                    if (_alwaysShow)
                    {
                        SetState("idle", "VoiceNest", "", 0);
                    }
                    else
                    {
                        HideNative();
                    }
                }
            };

            MouseDown += OnHudMouseDown;
            MouseMove += OnHudMouseMove;
            MouseUp += OnHudMouseUp;

            if (_alwaysShow)
            {
                SetState("idle", "VoiceNest", "", 0);
            }
            else
            {
                HideNative();
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        public void SetAlwaysShow(bool always, string hint)
        {
            _alwaysShow = always;
            if (_alwaysShow && _state == "idle")
            {
                SetState("idle", "VoiceNest", "", 0);
            }
            else if (!_alwaysShow && _state == "idle")
            {
                HideNative();
            }
        }

        public void SetState(string state, string title, string subtitle, int autoHideMs)
        {
            _hideTimer.Stop();
            _state = state ?? "idle";
            _title = title ?? "VoiceNest";
            _subtitle = subtitle ?? "";

            bool compactIdle = (_state == "idle" && _alwaysShow);
            bool hasSub = !string.IsNullOrEmpty(_subtitle);
            int nextW = compactIdle ? 156 : (hasSub ? 356 : 226);
            int nextH = compactIdle ? 46 : (hasSub ? 60 : 50);
            if (nextW != _hudW || nextH != _hudH)
            {
                int dx = (_hudW - nextW) / 2;
                _hudX = Math.Max(8, _hudX + dx);
                _hudW = nextW;
                _hudH = nextH;
            }

            if (_state == "idle" && !_alwaysShow)
            {
                HideNative();
                return;
            }

            RenderLayered();
            ShowNative();

            if (autoHideMs > 0)
            {
                _hideTimer.Interval = autoHideMs;
                _hideTimer.Start();
            }
        }

        private void ShowNative()
        {
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
            SetWindowPos(Handle, HWND_TOPMOST, _hudX, _hudY, _hudW, _hudH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            _isShown = true;
        }

        private void HideNative()
        {
            ShowWindow(Handle, SW_HIDE);
            _isShown = false;
        }

        private void RenderLayered()
        {
            if (IsDisposed) return;

            using (Bitmap bmp = new Bitmap(_hudW, _hudH, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    Color bgTop, bgBot, borderCol, accentCol;
                    GetPalette(_state, out bgTop, out bgBot, out borderCol, out accentCol);

                    int pad = 5;
                    RectangleF pill = new RectangleF(pad, pad, _hudW - pad * 2, _hudH - pad * 2);
                    float radius = pill.Height / 2f;

                    // Subtle soft drop shadow
                    using (GraphicsPath shadowPath = RoundedRect(new RectangleF(pill.X, pill.Y + 2, pill.Width, pill.Height), radius))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                    {
                        g.FillPath(sb, shadowPath);
                    }

                    // Glassmorphic pill body
                    using (GraphicsPath bodyPath = RoundedRect(pill, radius))
                    {
                        using (LinearGradientBrush lgb = new LinearGradientBrush(pill, bgTop, bgBot, LinearGradientMode.Vertical))
                        {
                            g.FillPath(lgb, bodyPath);
                        }
                        using (Pen bp = new Pen(borderCol, 1.5f))
                        {
                            g.DrawPath(bp, bodyPath);
                        }
                    }

                    float cy = pill.Y + pill.Height / 2f;
                    float textX;

                    if (_state == "recording")
                    {
                        // 5 smooth 60 FPS equalizer bars
                        float bx = pill.X + 20f;
                        using (Pen barPen = new Pen(accentCol, 3.2f))
                        {
                            barPen.StartCap = LineCap.Round;
                            barPen.EndCap = LineCap.Round;
                            for (int i = 0; i < 5; i++)
                            {
                                float amp = 3.5f + 9.5f * (float)(0.5 + 0.5 * Math.Sin(_phase * 1.65 + i * 0.95));
                                g.DrawLine(barPen, bx + i * 5.6f, cy - amp, bx + i * 5.6f, cy + amp);
                            }
                        }
                        textX = pill.X + 56f;
                    }
                    else if (_state == "transcribing" || _state == "starting")
                    {
                        float d = 22f;
                        RectangleF arcRect = new RectangleF(pill.X + 16f, cy - d / 2f, d, d);
                        using (Pen track = new Pen(Color.FromArgb(70, 148, 163, 184), 2.8f))
                        {
                            g.DrawEllipse(track, arcRect);
                        }
                        using (Pen spin = new Pen(accentCol, 2.8f))
                        {
                            spin.StartCap = LineCap.Round;
                            spin.EndCap = LineCap.Round;
                            float startAngle = (float)((_phase * 52.0) % 360.0);
                            g.DrawArc(spin, arcRect, startAngle, 120f);
                        }
                        textX = pill.X + 48f;
                    }
                    else
                    {
                        float d = 22f;
                        RectangleF dotRect = new RectangleF(pill.X + 15f, cy - d / 2f, d, d);
                        using (SolidBrush ab = new SolidBrush(accentCol))
                        {
                            g.FillEllipse(ab, dotRect);
                        }
                        string sym = _state == "done" ? "✓" : (_state == "error" ? "!" : "●");
                        using (Font sf = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                        using (SolidBrush darkB = new SolidBrush(Color.FromArgb(255, 11, 17, 32)))
                        using (StringFormat fmt = new StringFormat())
                        {
                            fmt.Alignment = StringAlignment.Center;
                            fmt.LineAlignment = StringAlignment.Center;
                            g.DrawString(sym, sf, darkB, dotRect, fmt);
                        }
                        textX = pill.X + 46f;
                    }

                    bool showCancel = (_state == "recording" || _state == "transcribing" || _state == "starting");
                    float rightMargin = showCancel ? 44f : 16f;
                    float textW = Math.Max(40f, (pill.Right - rightMargin) - textX);

                    using (StringFormat tfmt = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        tfmt.Trimming = StringTrimming.EllipsisCharacter;
                        tfmt.LineAlignment = StringAlignment.Center;

                        using (Font titleFont = new Font("Nirmala UI", 9.5f, FontStyle.Bold))
                        using (Font subFont = new Font("Nirmala UI", 8.2f, FontStyle.Regular))
                        using (SolidBrush whiteB = new SolidBrush(Color.FromArgb(255, 248, 250, 252)))
                        using (SolidBrush mutedB = new SolidBrush(Color.FromArgb(230, 148, 163, 184)))
                        {
                            if (!string.IsNullOrEmpty(_subtitle))
                            {
                                g.DrawString(_title, titleFont, whiteB, new RectangleF(textX, pill.Y + 6f, textW, 20f), tfmt);
                                g.DrawString(_subtitle, subFont, mutedB, new RectangleF(textX, pill.Y + 25f, textW, 18f), tfmt);
                            }
                            else
                            {
                                g.DrawString(_title, titleFont, whiteB, new RectangleF(textX, pill.Y + 4f, textW, pill.Height - 8f), tfmt);
                            }
                        }
                    }

                    if (showCancel)
                    {
                        float d = 22f;
                        RectangleF cb = new RectangleF(pill.Right - 32f, cy - d / 2f, d, d);
                        using (SolidBrush bgb = new SolidBrush(Color.FromArgb(190, 30, 41, 59)))
                        using (Pen cp = new Pen(Color.FromArgb(150, 71, 85, 105), 1f))
                        {
                            g.FillEllipse(bgb, cb);
                            g.DrawEllipse(cp, cb);
                        }
                        using (Font xf = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                        using (SolidBrush xb = new SolidBrush(Color.FromArgb(240, 203, 213, 225)))
                        using (StringFormat xfmt = new StringFormat())
                        {
                            xfmt.Alignment = StringAlignment.Center;
                            xfmt.LineAlignment = StringAlignment.Center;
                            g.DrawString("✕", xf, xb, cb, xfmt);
                        }
                    }
                }

                ApplyBitmapToLayeredWindow(bmp);
            }
        }

        private void ApplyBitmapToLayeredWindow(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                POINT src = new POINT { x = 0, y = 0 };
                POINT dst = new POINT { x = _hudX, y = _hudY };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 250,
                    AlphaFormat = AC_SRC_ALPHA
                };

                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static void GetPalette(string state, out Color top, out Color bot, out Color border, out Color accent)
        {
            if (state == "recording")
            {
                top = Color.FromArgb(242, 30, 14, 22);
                bot = Color.FromArgb(242, 18, 10, 16);
                border = Color.FromArgb(230, 239, 68, 68);
                accent = Color.FromArgb(255, 248, 113, 113);
            }
            else if (state == "transcribing")
            {
                top = Color.FromArgb(242, 15, 24, 46);
                bot = Color.FromArgb(242, 11, 18, 34);
                border = Color.FromArgb(230, 59, 130, 246);
                accent = Color.FromArgb(255, 96, 165, 250);
            }
            else if (state == "starting")
            {
                top = Color.FromArgb(242, 26, 22, 14);
                bot = Color.FromArgb(242, 16, 15, 12);
                border = Color.FromArgb(220, 245, 158, 11);
                accent = Color.FromArgb(255, 251, 191, 36);
            }
            else if (state == "done")
            {
                top = Color.FromArgb(242, 11, 34, 26);
                bot = Color.FromArgb(242, 9, 24, 19);
                border = Color.FromArgb(225, 16, 185, 129);
                accent = Color.FromArgb(255, 52, 211, 153);
            }
            else if (state == "error")
            {
                top = Color.FromArgb(242, 38, 14, 18);
                bot = Color.FromArgb(242, 24, 10, 14);
                border = Color.FromArgb(225, 248, 113, 113);
                accent = Color.FromArgb(255, 248, 113, 113);
            }
            else
            {
                top = Color.FromArgb(238, 18, 25, 42);
                bot = Color.FromArgb(238, 11, 17, 32);
                border = Color.FromArgb(200, 71, 85, 105);
                accent = Color.FromArgb(255, 16, 185, 129);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            GraphicsPath gp = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private void OnHudMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragMoved = false;
            _dragStartScreen = Cursor.Position;
            _dragStartPos = new Point(_hudX, _hudY);
        }

        private void OnHudMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point cur = Cursor.Position;
            int dx = cur.X - _dragStartScreen.X;
            int dy = cur.Y - _dragStartScreen.Y;
            if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            {
                _dragMoved = true;
                _hudX = Math.Max(0, _dragStartPos.X + dx);
                _hudY = Math.Max(0, _dragStartPos.Y + dy);
                SetWindowPos(Handle, HWND_TOPMOST, _hudX, _hudY, _hudW, _hudH, SWP_NOACTIVATE);
            }
        }

        private void OnHudMouseUp(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            bool moved = _dragMoved;
            _dragging = false;
            _dragMoved = false;

            if (moved)
            {
                if (_onPositionSaved != null) _onPositionSaved(_hudX, _hudY);
                return;
            }

            bool showCancel = (_state == "recording" || _state == "transcribing" || _state == "starting");
            if (showCancel && e.X >= _hudW - 44)
            {
                if (_onCancelClick != null) _onCancelClick();
                return;
            }

            if (_onPrimaryClick != null) _onPrimaryClick();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
                _hideTimer.Stop();
                _hideTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
