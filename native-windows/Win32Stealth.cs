using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace AIStudioVoiceTyper
{
    /// <summary>
    /// Cloaks the dedicated AI Studio Voice Chrome popup window via Win32 APIs so it is:
    /// - 100% invisible on screen (WS_EX_LAYERED + LWA_ALPHA=1)
    /// - 100% click-through (WS_EX_TRANSPARENT)
    /// - Removed from Taskbar & Alt+Tab (WS_EX_TOOLWINDOW, strips WS_EX_APPWINDOW)
    /// - Never steals focus (WS_EX_NOACTIVATE + HWND_BOTTOM)
    /// - Still treated as visible & non-minimized by Chromium so mic/STT never throttles!
    /// </summary>
    public static class Win32Stealth
    {
        public const string StealthTitleToken = "ASVB_STEALTH_VOICE_BACKEND";

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const uint LWA_ALPHA = 0x00000002;

        private const int SW_HIDE = 0;
        private const int SW_SHOWNORMAL = 1;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_RESTORE = 9;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private const uint WM_CLOSE = 0x0010;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private static readonly IntPtr HWND_TOP = new IntPtr(0);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        public static IntPtr FindStealthBackendWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                int len = GetWindowTextLengthW(hWnd);
                if (len <= 0) return true;
                StringBuilder sb = new StringBuilder(len + 1);
                GetWindowTextW(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (title.IndexOf(StealthTitleToken, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    StringBuilder cls = new StringBuilder(64);
                    GetClassNameW(hWnd, cls, cls.Capacity);
                    string clsName = cls.ToString();
                    if (clsName.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase))
                    {
                        found = hWnd;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static bool IsValid(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsWindow(hwnd);
        }

        public static bool IsAlreadyCloaked(IntPtr hwnd)
        {
            if (!IsValid(hwnd)) return false;
            long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
            bool hasFlags = (ex & WS_EX_TOOLWINDOW) != 0 &&
                            (ex & WS_EX_LAYERED) != 0 &&
                            (ex & WS_EX_TRANSPARENT) != 0 &&
                            (ex & WS_EX_NOACTIVATE) != 0;
            return hasFlags && IsWindowVisible(hwnd) && !IsIconic(hwnd);
        }

        /// <summary>
        /// Makes the Chrome voice window completely invisible, click-through, gone from Taskbar & Alt+Tab,
        /// while remaining non-minimized & active for Chromium's audio/mic pipeline.
        /// </summary>
        public static bool CloakWindow(IntPtr hwnd)
        {
            if (!IsValid(hwnd)) return false;
            try
            {
                IntPtr prevFg = Win32Typer.GetForegroundWindow();

                // 1) Hide briefly so Windows Taskbar immediately drops its taskbar button when WS_EX_TOOLWINDOW is applied
                ShowWindow(hwnd, SW_HIDE);

                // 2) Apply stealth extended styles (strip APPWINDOW, add TOOLWINDOW + LAYERED + TRANSPARENT + NOACTIVATE)
                long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
                ex &= ~((long)WS_EX_APPWINDOW);
                ex |= (long)(WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(ex));

                // 3) Alpha=0 (100% invisible on screen, click-through, yet IsWindowVisible=true & !IsIconic for Chromium)
                SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);

                // 4) Restore silently without activating so IsWindowVisible=true & IsIconic=false
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);

                // 5) Park cleanly at HWND_BOTTOM behind every desktop window
                SetWindowPos(
                    hwnd,
                    HWND_BOTTOM,
                    8, 8, 460, 560,
                    SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);

                // Keep user's active window untouched
                if (prevFg != IntPtr.Zero && prevFg != hwnd && Win32Typer.GetForegroundWindow() != prevFg)
                {
                    Win32Typer.RestoreForegroundWindow(prevFg);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Restores the Chrome voice window visibly on screen (e.g. for Google sign-in or granting Mic permission).
        /// </summary>
        public static bool UncloakWindow(IntPtr hwnd)
        {
            if (!IsValid(hwnd)) return false;
            try
            {
                ShowWindow(hwnd, SW_HIDE);

                long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
                ex &= ~((long)(WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE));
                ex |= (long)WS_EX_APPWINDOW;
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(ex));

                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                int w = 500;
                int h = 620;
                int x = wa.Left + (wa.Width - w) / 2;
                int y = wa.Top + (wa.Height - h) / 2;

                ShowWindow(hwnd, SW_SHOWNORMAL);
                SetWindowPos(hwnd, HWND_TOP, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                SetForegroundWindow(hwnd);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void CloseWindow(IntPtr hwnd)
        {
            if (!IsValid(hwnd)) return;
            try { PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
}
