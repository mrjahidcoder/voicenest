using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AIStudioVoiceTyper
{
    /// <summary>
    /// Sub-millisecond global low-level Windows keyboard hook (Toggle + Push-to-Talk + Esc cancel).
    /// Runs directly on the WinForms UI message loop for instant response with zero extra hops.
    /// </summary>
    public sealed class GlobalHotkeyHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint LLKHF_INJECTED = 0x10;

        private const int VK_ESCAPE = 0x1B;
        private const int VK_CAPITAL = 0x14;
        private const int VK_SPACE = 0x20;
        private const int VK_V = 0x56;
        private const int VK_F8 = 0x77;
        private const int VK_F9 = 0x78;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        private readonly Action _onToggle;
        private readonly Action _onHoldStart;
        private readonly Action _onHoldStop;
        private readonly Action _onCancel;
        private readonly Func<bool> _isSessionActive;

        private readonly LowLevelKeyboardProc _proc;
        private IntPtr _hookHandle = IntPtr.Zero;
        private string _presetId;
        private bool _toggleLatched;
        private bool _holdActive;
        private long _lastTriggerTicks;

        public GlobalHotkeyHook(
            string presetId,
            Action onToggle,
            Action onHoldStart,
            Action onHoldStop,
            Action onCancel,
            Func<bool> isSessionActive)
        {
            _presetId = presetId ?? "ctrl_alt_v";
            _onToggle = onToggle;
            _onHoldStart = onHoldStart;
            _onHoldStop = onHoldStop;
            _onCancel = onCancel;
            _isSessionActive = isSessionActive;
            _proc = HookCallback;
        }

        public void SetPreset(string presetId)
        {
            _presetId = presetId ?? "ctrl_alt_v";
            _toggleLatched = false;
            _holdActive = false;
        }

        public void Install()
        {
            if (_hookHandle != IntPtr.Zero) return;
            IntPtr hMod = GetModuleHandleW(null);
            _hookHandle = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, hMod, 0);
        }

        public void Dispose()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }

        private static bool IsDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if ((kb.flags & LLKHF_INJECTED) == 0)
                {
                    int wp = wParam.ToInt32();
                    bool isDown = wp == WM_KEYDOWN || wp == WM_SYSKEYDOWN;
                    bool isUp = wp == WM_KEYUP || wp == WM_SYSKEYUP;
                    if (HandleKey((int)kb.vkCode, isDown, isUp))
                        return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private bool HandleKey(int vk, bool isDown, bool isUp)
        {
            if (vk == VK_ESCAPE && isDown && _isSessionActive != null && _isSessionActive())
            {
                _holdActive = false;
                if (_onCancel != null) _onCancel();
                return true;
            }

            bool ctrl = IsDown(VK_LCONTROL) || IsDown(VK_RCONTROL);
            bool alt = IsDown(VK_LMENU) || IsDown(VK_RMENU);
            bool shift = IsDown(VK_LSHIFT) || IsDown(VK_RSHIFT);
            bool win = IsDown(VK_LWIN) || IsDown(VK_RWIN);

            // Toggle presets
            if (_presetId == "ctrl_alt_v")
            {
                if (vk == VK_V)
                {
                    if (isDown && ctrl && alt && !shift && !win)
                    {
                        if (!_toggleLatched)
                        {
                            _toggleLatched = true;
                            FireToggleDebounced();
                        }
                        return true;
                    }
                    if (isUp && _toggleLatched)
                    {
                        _toggleLatched = false;
                        return true;
                    }
                }
                return false;
            }

            if (_presetId == "ctrl_shift_space")
            {
                if (vk == VK_SPACE)
                {
                    if (isDown && ctrl && shift && !alt && !win)
                    {
                        if (!_toggleLatched)
                        {
                            _toggleLatched = true;
                            FireToggleDebounced();
                        }
                        return true;
                    }
                    if (isUp && _toggleLatched)
                    {
                        _toggleLatched = false;
                        return true;
                    }
                }
                return false;
            }

            if (_presetId == "f9_toggle")
            {
                if (vk == VK_F9)
                {
                    if (isDown && !ctrl && !alt && !shift && !win)
                    {
                        if (!_toggleLatched)
                        {
                            _toggleLatched = true;
                            FireToggleDebounced();
                        }
                        return true;
                    }
                    if (isUp && _toggleLatched)
                    {
                        _toggleLatched = false;
                        return true;
                    }
                }
                return false;
            }

            // Hold-to-Talk presets
            int holdVk = -1;
            if (_presetId == "ralt_hold") holdVk = VK_RMENU;
            else if (_presetId == "capslock_hold") holdVk = VK_CAPITAL;
            else if (_presetId == "f9_hold") holdVk = VK_F9;
            else if (_presetId == "f8_hold") holdVk = VK_F8;

            if (holdVk != -1 && vk == holdVk)
            {
                if (isDown)
                {
                    if (!_holdActive)
                    {
                        _holdActive = true;
                        if (_onHoldStart != null) _onHoldStart();
                    }
                    return true;
                }
                if (isUp && _holdActive)
                {
                    _holdActive = false;
                    if (_onHoldStop != null) _onHoldStop();
                    return true;
                }
            }

            return false;
        }

        private void FireToggleDebounced()
        {
            long now = Stopwatch.GetTimestamp();
            long elapsedMs = (now - _lastTriggerTicks) * 1000 / Stopwatch.Frequency;
            if (elapsedMs < 180) return;
            _lastTriggerTicks = now;
            if (_onToggle != null) _onToggle();
        }
    }
}
