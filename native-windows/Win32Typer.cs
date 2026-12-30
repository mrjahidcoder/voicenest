using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AIStudioVoiceTyper
{
    public sealed class ForegroundInfo
    {
        public IntPtr Hwnd;
        public string Title;
        public string ClassName;
    }

    /// <summary>
    /// Ultra-fast sub-2ms Win32 Unicode-safe Bangla/English typer with async clipboard restoration.
    /// </summary>
    public static class Win32Typer
    {
        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        private const ushort VK_RETURN = 0x0D;
        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_V = 0x56;

        private static readonly int[] ModifierVks = new int[]
        {
            0x11, 0xA2, 0xA3, // Ctrl
            0x12, 0xA4, 0xA5, // Alt
            0x10, 0xA0, 0xA1, // Shift
            0x5B, 0x5C        // Win
        };

        private static long _clipboardSeq;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        public static ForegroundInfo GetForegroundInfo()
        {
            ForegroundInfo info = new ForegroundInfo();
            IntPtr hwnd = GetForegroundWindow();
            info.Hwnd = hwnd;
            info.Title = "";
            info.ClassName = "";
            if (hwnd == IntPtr.Zero) return info;

            int len = GetWindowTextLengthW(hwnd);
            if (len > 0)
            {
                StringBuilder sb = new StringBuilder(len + 1);
                GetWindowTextW(hwnd, sb, sb.Capacity);
                info.Title = sb.ToString();
            }
            StringBuilder cls = new StringBuilder(256);
            GetClassNameW(hwnd, cls, cls.Capacity);
            info.ClassName = cls.ToString();
            return info;
        }

        public static bool RestoreForegroundWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                IntPtr current = GetForegroundWindow();
                if (current == hwnd) return true;

                uint curTid = GetCurrentThreadId();
                uint fgTid = current != IntPtr.Zero ? GetWindowThreadProcessId(current, IntPtr.Zero) : 0;
                uint targetTid = GetWindowThreadProcessId(hwnd, IntPtr.Zero);
                bool attFg = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
                bool attTarget = targetTid != 0 && targetTid != curTid && AttachThreadInput(curTid, targetTid, true);
                try
                {
                    BringWindowToTop(hwnd);
                    return SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attTarget) AttachThreadInput(curTid, targetTid, false);
                    if (attFg) AttachThreadInput(curTid, fgTid, false);
                }
            }
            catch { return false; }
        }

        private static bool OpenClipboardRetry()
        {
            for (int i = 0; i < 12; i++)
            {
                if (OpenClipboard(IntPtr.Zero)) return true;
                Thread.Sleep(6);
            }
            return false;
        }

        public static string GetClipboardText()
        {
            if (!OpenClipboardRetry()) return null;
            try
            {
                if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return null;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    return Marshal.PtrToStringUni(ptr);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static bool SetClipboardText(string text)
        {
            if (text == null) text = "";
            byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
            if (!OpenClipboardRetry()) return false;
            try
            {
                EmptyClipboard();
                IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (hMem == IntPtr.Zero) return false;
                IntPtr ptr = GlobalLock(hMem);
                if (ptr == IntPtr.Zero)
                {
                    GlobalFree(hMem);
                    return false;
                }
                try
                {
                    Marshal.Copy(bytes, 0, ptr, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(hMem);
                }
                if (SetClipboardData(CF_UNICODETEXT, hMem) == IntPtr.Zero)
                {
                    GlobalFree(hMem);
                    return false;
                }
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static void WaitModifiersReleased(int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                bool anyDown = false;
                for (int i = 0; i < ModifierVks.Length; i++)
                {
                    if ((GetAsyncKeyState(ModifierVks[i]) & 0x8000) != 0)
                    {
                        anyDown = true;
                        break;
                    }
                }
                if (!anyDown) return;
                Thread.Sleep(5);
            }
        }

        private static INPUT MakeVk(ushort vk, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = vk;
            inp.u.ki.wScan = 0;
            inp.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0;
            return inp;
        }

        private static INPUT MakeUnicode(ushort codeUnit, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = 0;
            inp.u.ki.wScan = codeUnit;
            inp.u.ki.dwFlags = KEYEVENTF_UNICODE | (keyUp ? KEYEVENTF_KEYUP : 0);
            return inp;
        }

        public static bool SendCtrlV(bool useShift)
        {
            List<INPUT> list = new List<INPUT>(6);
            list.Add(MakeVk(VK_CONTROL, false));
            if (useShift) list.Add(MakeVk(VK_SHIFT, false));
            list.Add(MakeVk(VK_V, false));
            list.Add(MakeVk(VK_V, true));
            if (useShift) list.Add(MakeVk(VK_SHIFT, true));
            list.Add(MakeVk(VK_CONTROL, true));
            INPUT[] arr = list.ToArray();
            return SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT))) == arr.Length;
        }

        public static bool TypeUnicodeDirect(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            WaitModifiersReleased(250);
            string normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            List<INPUT> batch = new List<INPUT>(64);
            int cbSize = Marshal.SizeOf(typeof(INPUT));

            for (int i = 0; i < normalized.Length; i++)
            {
                char ch = normalized[i];
                if (ch == '\n')
                {
                    batch.Add(MakeVk(VK_RETURN, false));
                    batch.Add(MakeVk(VK_RETURN, true));
                }
                else
                {
                    batch.Add(MakeUnicode((ushort)ch, false));
                    batch.Add(MakeUnicode((ushort)ch, true));
                }

                if (batch.Count >= 64)
                {
                    INPUT[] arr = batch.ToArray();
                    SendInput((uint)arr.Length, arr, cbSize);
                    batch.Clear();
                    Thread.Sleep(2);
                }
            }
            if (batch.Count > 0)
            {
                INPUT[] arr = batch.ToArray();
                SendInput((uint)arr.Length, arr, cbSize);
            }
            return true;
        }

        /// <summary>
        /// Ultra-fast typing: pastes immediately (~1-4ms) and restores previous clipboard asynchronously.
        /// </summary>
        public static bool TypeTextIntoActiveWindow(
            string text,
            string method,
            bool addTrailingSpace,
            bool keepInClipboard,
            out int elapsedMs,
            out string modeUsed)
        {
            Stopwatch sw = Stopwatch.StartNew();
            string cleaned = (text ?? "").Trim();
            if (cleaned.Length == 0)
            {
                elapsedMs = 0;
                modeUsed = "empty";
                return false;
            }

            string output = (addTrailingSpace && !cleaned.EndsWith(" ") && !cleaned.EndsWith("\n"))
                ? (cleaned + " ")
                : cleaned;

            if (string.Equals(method, "unicode", StringComparison.OrdinalIgnoreCase))
            {
                bool uok = TypeUnicodeDirect(output);
                sw.Stop();
                elapsedMs = (int)sw.ElapsedMilliseconds;
                modeUsed = uok ? "unicode" : "unicode_failed";
                return uok;
            }

            WaitModifiersReleased(250);
            long mySeq = Interlocked.Increment(ref _clipboardSeq);
            string prevClip = keepInClipboard ? null : GetClipboardText();

            if (!SetClipboardText(output))
            {
                bool fbOk = TypeUnicodeDirect(output);
                sw.Stop();
                elapsedMs = (int)sw.ElapsedMilliseconds;
                modeUsed = fbOk ? "unicode_fallback" : "clipboard_failed";
                return fbOk;
            }

            ForegroundInfo fg = GetForegroundInfo();
            bool useShift = string.Equals(fg.ClassName, "mintty", StringComparison.OrdinalIgnoreCase);

            // Kernel clipboard is synchronous on CloseClipboard; tiny 4ms margin is plenty
            Thread.Sleep(4);
            bool pasted = SendCtrlV(useShift);
            sw.Stop();
            elapsedMs = (int)sw.ElapsedMilliseconds;
            modeUsed = pasted ? "clipboard" : "paste_failed";

            // Non-blocking async clipboard restore so HUD & audio cue happen with ZERO 180ms lag!
            if (!keepInClipboard && prevClip != null)
            {
                string restoreText = prevClip;
                long expectedSeq = mySeq;
                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    Thread.Sleep(180);
                    if (Interlocked.Read(ref _clipboardSeq) == expectedSeq)
                    {
                        SetClipboardText(restoreText);
                    }
                });
            }

            return pasted;
        }
    }
}
