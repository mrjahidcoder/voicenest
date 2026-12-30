using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace AIStudioVoiceTyper
{
    /// <summary>
    /// 100% offline, zero-Python native Windows Wake-Word Engine ("Hey Google").
    /// Uses Win32 winmm.dll (16kHz mono PCM, shared WASAPI mode - never conflicts with Chrome mic)
    /// + native 64-bit libvosk.dll grammar-constrained recognizer (~1% CPU, <250ms detection).
    /// </summary>
    public sealed class WakeWordEngine : IDisposable
    {
        private const int SampleRate = 16000;
        private const int BufferCount = 4;
        private const int BufferBytes = 3200; // 100ms of 16kHz 16-bit mono PCM
        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WHDR_DONE = 0x00000001;
        private const int CooldownMs = 1700;

        // Grammar: "hey google" plus single-word distractors + [unk] to eliminate false triggers during Bangla speech
        private const string WakeGrammarJson =
            "[\"hey google\", \"google\", \"hey\", \"hello\", \"okay\", \"ok\", \"yes\", \"no\", \"the\", \"[unk]\"]";

        private static readonly Regex MatchWakeWordRe =
            new Regex(@"\bhey\s+google\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Strips trailing (or accidental leading) "Hey Google" / Bangla transliterations while preserving sentence punctuation (। . ? !)
        private static readonly Regex TrailingWakeRe = new Regex(
            @"(?:(?<=[\s,।.!?;\-])|^)[\s,\-]*(?:hey|hay|he|ei|হেই|হে|হ্যাই|হাই|এ)[\s,।.\-]*(?:google|gugol|গুগল|গুগোল|গুগ্?ল)[\s।.!?,'""]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex LeadingWakeRe = new Regex(
            @"^[\s,।.\-]*(?:hey|hay|he|হেই|হে|হ্যাই|হাই)[\s,।.\-]*(?:google|gugol|গুগল|গুগোল)[\s,।.\-!?]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectoryW(string lpPathName);

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(
            out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx,
            IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr hwi);

        // Native libvosk.dll C API (Cdecl)
        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_set_log_level(int logLevel);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_model_new(byte[] modelPathUtf8);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_model_free(IntPtr model);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_new_grm(IntPtr model, float sampleRate, byte[] grammarUtf8);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_recognizer_free(IntPtr recognizer);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_recognizer_reset(IntPtr recognizer);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int vosk_recognizer_accept_waveform(IntPtr recognizer, IntPtr data, int length);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_result(IntPtr recognizer);

        [DllImport("libvosk.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_partial_result(IntPtr recognizer);

        private readonly string _wakeDir;
        private readonly Action _onWakeWordDetected;
        private readonly Action<string> _onStatusChanged;

        private readonly object _stateLock = new object();
        private IntPtr _model = IntPtr.Zero;
        private IntPtr _recognizer = IntPtr.Zero;
        private IntPtr _hWaveIn = IntPtr.Zero;

        private Thread _workerThread;
        private AutoResetEvent _audioEvent;
        private ManualResetEvent _stopEvent;
        private volatile bool _running;
        private volatile bool _disposed;
        private long _lastTriggerTick;
        private string _statusText = "Off";

        public WakeWordEngine(string wakeDir, Action onWakeWordDetected, Action<string> onStatusChanged)
        {
            _wakeDir = wakeDir;
            _onWakeWordDetected = onWakeWordDetected;
            _onStatusChanged = onStatusChanged;
        }

        public bool IsRunning { get { return _running; } }
        public string StatusText { get { return _statusText; } }

        public bool IsInstalled
        {
            get
            {
                return File.Exists(Path.Combine(_wakeDir, "libvosk.dll")) &&
                       Directory.Exists(Path.Combine(_wakeDir, "model"));
            }
        }

        public static string StripWakePhrase(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string s = text.Trim();

            // Strip up to 2 trailing wake-word occurrences (e.g. if echoed/repeated at end)
            for (int i = 0; i < 2; i++)
            {
                string next = TrailingWakeRe.Replace(s, "").Trim();
                if (next == s) break;
                s = next;
            }

            // Strip accidental leading wake-word echo if mic opened mid-phrase
            s = LeadingWakeRe.Replace(s, "").Trim();

            // Clean dangling trailing comma left right before "Hey Google"
            s = Regex.Replace(s, @"[\s,]+$", "").Trim();
            return s;
        }

        public void StartAsync()
        {
            if (_disposed || _running) return;
            if (!IsInstalled)
            {
                SetStatus("Not installed (missing wakeword pack)");
                return;
            }
            if (waveInGetNumDevs() == 0)
            {
                SetStatus("No microphone detected");
                return;
            }

            _running = true;
            SetStatus("Loading offline model…");

            _workerThread = new Thread(RunLoop);
            _workerThread.IsBackground = true;
            _workerThread.Name = "VoiceNestWakeWord";
            _workerThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { if (_stopEvent != null) _stopEvent.Set(); } catch { }
            try { if (_audioEvent != null) _audioEvent.Set(); } catch { }
            Thread t = _workerThread;
            if (t != null && t.IsAlive)
            {
                t.Join(1800);
            }
            _workerThread = null;
            if (!_disposed) SetStatus("Off");
        }

        public void ResetRecognizer()
        {
            lock (_stateLock)
            {
                if (_recognizer != IntPtr.Zero)
                {
                    try { vosk_recognizer_reset(_recognizer); } catch { }
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            lock (_stateLock)
            {
                if (_recognizer != IntPtr.Zero)
                {
                    try { vosk_recognizer_free(_recognizer); } catch { }
                    _recognizer = IntPtr.Zero;
                }
                if (_model != IntPtr.Zero)
                {
                    try { vosk_model_free(_model); } catch { }
                    _model = IntPtr.Zero;
                }
            }
        }

        private void SetStatus(string s)
        {
            _statusText = s;
            try
            {
                if (_onStatusChanged != null) _onStatusChanged(s);
            }
            catch { }
        }

        private bool EnsureModelLoaded()
        {
            lock (_stateLock)
            {
                if (_model != IntPtr.Zero && _recognizer != IntPtr.Zero)
                    return true;

                try
                {
                    SetDllDirectoryW(_wakeDir);
                    vosk_set_log_level(-1);

                    string modelPath = Path.Combine(_wakeDir, "model");
                    byte[] pathBytes = Encoding.UTF8.GetBytes(modelPath + "\0");
                    if (_model == IntPtr.Zero)
                    {
                        _model = vosk_model_new(pathBytes);
                        if (_model == IntPtr.Zero)
                        {
                            SetStatus("Failed to load wakeword model");
                            return false;
                        }
                    }

                    if (_recognizer == IntPtr.Zero)
                    {
                        byte[] grmBytes = Encoding.UTF8.GetBytes(WakeGrammarJson + "\0");
                        _recognizer = vosk_recognizer_new_grm(_model, (float)SampleRate, grmBytes);
                        if (_recognizer == IntPtr.Zero)
                        {
                            SetStatus("Failed to init recognizer");
                            return false;
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    SetStatus("Wake-word init error: " + ex.Message);
                    return false;
                }
            }
        }

        private void RunLoop()
        {
            if (!EnsureModelLoaded() || !_running)
            {
                _running = false;
                return;
            }

            _audioEvent = new AutoResetEvent(false);
            _stopEvent = new ManualResetEvent(false);

            byte[][] pcmBuffers = new byte[BufferCount][];
            GCHandle[] pcmPins = new GCHandle[BufferCount];
            IntPtr[] hdrPtrs = new IntPtr[BufferCount];
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));

            try
            {
                WAVEFORMATEX fmt = new WAVEFORMATEX();
                fmt.wFormatTag = 1; // WAVE_FORMAT_PCM
                fmt.nChannels = 1;
                fmt.nSamplesPerSec = SampleRate;
                fmt.wBitsPerSample = 16;
                fmt.nBlockAlign = 2;
                fmt.nAvgBytesPerSec = SampleRate * 2;
                fmt.cbSize = 0;

                IntPtr evHandle = _audioEvent.SafeWaitHandle.DangerousGetHandle();
                uint rc = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, evHandle, IntPtr.Zero, CALLBACK_EVENT);
                if (rc != 0 || _hWaveIn == IntPtr.Zero)
                {
                    SetStatus("Microphone open failed (code " + rc + ")");
                    _running = false;
                    return;
                }

                for (int i = 0; i < BufferCount; i++)
                {
                    pcmBuffers[i] = new byte[BufferBytes];
                    pcmPins[i] = GCHandle.Alloc(pcmBuffers[i], GCHandleType.Pinned);
                    hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);

                    WAVEHDR hdr = new WAVEHDR();
                    hdr.lpData = pcmPins[i].AddrOfPinnedObject();
                    hdr.dwBufferLength = (uint)BufferBytes;
                    hdr.dwBytesRecorded = 0;
                    hdr.dwFlags = 0;
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);

                    waveInPrepareHeader(_hWaveIn, hdrPtrs[i], (uint)hdrSize);
                    waveInAddBuffer(_hWaveIn, hdrPtrs[i], (uint)hdrSize);
                }

                waveInStart(_hWaveIn);
                SetStatus("Listening for \"Hey Google\" ✓");

                WaitHandle[] handles = new WaitHandle[] { _audioEvent, _stopEvent };
                JavaScriptSerializer ser = new JavaScriptSerializer();

                while (_running)
                {
                    int signaled = WaitHandle.WaitAny(handles, 250);
                    if (!_running || signaled == 1) break;

                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (!_running) break;
                        WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(hdrPtrs[i], typeof(WAVEHDR));
                        if ((hdr.dwFlags & WHDR_DONE) == 0) continue;

                        int recorded = (int)hdr.dwBytesRecorded;
                        if (recorded > 0)
                        {
                            ProcessPcmChunk(hdr.lpData, recorded, ser);
                        }

                        if (_running)
                        {
                            hdr.dwBytesRecorded = 0;
                            hdr.dwFlags &= ~WHDR_DONE;
                            Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                            waveInAddBuffer(_hWaveIn, hdrPtrs[i], (uint)hdrSize);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus("Audio error: " + ex.Message);
            }
            finally
            {
                if (_hWaveIn != IntPtr.Zero)
                {
                    try { waveInStop(_hWaveIn); } catch { }
                    try { waveInReset(_hWaveIn); } catch { }
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (hdrPtrs[i] != IntPtr.Zero)
                        {
                            try { waveInUnprepareHeader(_hWaveIn, hdrPtrs[i], (uint)hdrSize); } catch { }
                        }
                    }
                    try { waveInClose(_hWaveIn); } catch { }
                    _hWaveIn = IntPtr.Zero;
                }

                for (int i = 0; i < BufferCount; i++)
                {
                    if (hdrPtrs[i] != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(hdrPtrs[i]);
                        hdrPtrs[i] = IntPtr.Zero;
                    }
                    if (pcmPins[i].IsAllocated) pcmPins[i].Free();
                }

                if (_audioEvent != null) { _audioEvent.Close(); _audioEvent = null; }
                if (_stopEvent != null) { _stopEvent.Close(); _stopEvent = null; }
                _running = false;
            }
        }

        private void ProcessPcmChunk(IntPtr pcmPtr, int byteLen, JavaScriptSerializer ser)
        {
            string spoken = null;
            lock (_stateLock)
            {
                if (_recognizer == IntPtr.Zero) return;
                int isFinal = vosk_recognizer_accept_waveform(_recognizer, pcmPtr, byteLen);
                IntPtr jsonPtr = isFinal != 0
                    ? vosk_recognizer_result(_recognizer)
                    : vosk_recognizer_partial_result(_recognizer);

                string json = PtrToUtf8(jsonPtr);
                if (!string.IsNullOrEmpty(json))
                {
                    spoken = ExtractVoskText(json, isFinal != 0, ser);
                }

                if (!string.IsNullOrEmpty(spoken) && MatchWakeWordRe.IsMatch(spoken))
                {
                    long now = Stopwatch.GetTimestamp();
                    long elapsedMs = (_lastTriggerTick > 0)
                        ? ((now - _lastTriggerTick) * 1000 / Stopwatch.Frequency)
                        : CooldownMs + 1;

                    if (elapsedMs >= CooldownMs)
                    {
                        _lastTriggerTick = now;
                        vosk_recognizer_reset(_recognizer);
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                if (_onWakeWordDetected != null) _onWakeWordDetected();
                            }
                            catch { }
                        });
                    }
                }
            }
        }

        private static string PtrToUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return "";
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        private static string ExtractVoskText(string json, bool isFinal, JavaScriptSerializer ser)
        {
            try
            {
                System.Collections.Generic.Dictionary<string, object> obj =
                    ser.Deserialize<System.Collections.Generic.Dictionary<string, object>>(json);
                if (obj == null) return "";
                object val;
                if (isFinal && obj.TryGetValue("text", out val) && val != null) return Convert.ToString(val);
                if (!isFinal && obj.TryGetValue("partial", out val) && val != null) return Convert.ToString(val);
            }
            catch { }
            return "";
        }
    }
}
