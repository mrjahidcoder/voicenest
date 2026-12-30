using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AIStudioVoiceTyper
{
    /// <summary>
    /// Ultra-low-latency RFC 6455 WebSocket + HTTP /health bridge server (127.0.0.1, TCP_NODELAY).
    /// </summary>
    public sealed class BridgeServer : IDisposable
    {
        private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const int OpCont = 0x0;
        private const int OpText = 0x1;
        private const int OpBin = 0x2;
        private const int OpClose = 0x8;
        private const int OpPing = 0x9;
        private const int OpPong = 0xA;

        private readonly int _port;
        private readonly Action<Dictionary<string, object>> _onMessage;
        private readonly Action<bool> _onConnectionChanged;
        private readonly Func<Dictionary<string, object>> _getHealth;

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        private readonly object _clientLock = new object();
        private ClientSession _activeClient;
        private int _nextId;

        private sealed class ClientSession
        {
            public readonly int Id;
            public readonly TcpClient Tcp;
            public readonly NetworkStream Stream;
            public readonly object WriteLock = new object();
            public volatile bool Closed;

            public ClientSession(int id, TcpClient tcp)
            {
                Id = id;
                Tcp = tcp;
                Stream = tcp.GetStream();
            }

            public bool SendFrame(byte[] payload, int opcode)
            {
                if (Closed) return false;
                byte[] frame = BuildServerFrame(payload, opcode);
                lock (WriteLock)
                {
                    if (Closed) return false;
                    try
                    {
                        Stream.Write(frame, 0, frame.Length);
                        Stream.Flush();
                        return true;
                    }
                    catch
                    {
                        Closed = true;
                        return false;
                    }
                }
            }

            public bool SendJson(object obj)
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 8 * 1024 * 1024;
                byte[] utf8 = Encoding.UTF8.GetBytes(ser.Serialize(obj));
                return SendFrame(utf8, OpText);
            }

            public void Close()
            {
                if (Closed) return;
                Closed = true;
                try
                {
                    byte[] closeFrame = BuildServerFrame(new byte[0], OpClose);
                    lock (WriteLock)
                    {
                        try { Stream.Write(closeFrame, 0, closeFrame.Length); } catch { }
                    }
                }
                catch { }
                try { Tcp.Close(); } catch { }
            }
        }

        public BridgeServer(
            int port,
            Action<Dictionary<string, object>> onMessage,
            Action<bool> onConnectionChanged,
            Func<Dictionary<string, object>> getHealth)
        {
            _port = port;
            _onMessage = onMessage;
            _onConnectionChanged = onConnectionChanged;
            _getHealth = getHealth;
        }

        public bool IsConnected
        {
            get
            {
                lock (_clientLock)
                {
                    return _activeClient != null && !_activeClient.Closed;
                }
            }
        }

        public void Start()
        {
            if (_running) return;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "BridgeAccept";
            _acceptThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            ClientSession cur;
            lock (_clientLock)
            {
                cur = _activeClient;
                _activeClient = null;
            }
            if (cur != null) cur.Close();
        }

        public void Dispose()
        {
            Stop();
        }

        public bool Send(Dictionary<string, object> payload)
        {
            ClientSession cur;
            lock (_clientLock)
            {
                cur = _activeClient;
            }
            if (cur == null || cur.Closed) return false;
            return cur.SendJson(payload);
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient tcp = _listener.AcceptTcpClient();
                    // Eliminate Windows TCP Nagle delay (saves 40-200ms per command!)
                    tcp.NoDelay = true;
                    tcp.SendBufferSize = 65536;
                    tcp.ReceiveBufferSize = 65536;
                    Thread t = new Thread(delegate() { HandleConnection(tcp); });
                    t.IsBackground = true;
                    t.Start();
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleConnection(TcpClient tcp)
        {
            ClientSession session = null;
            try
            {
                NetworkStream stream = tcp.GetStream();
                stream.ReadTimeout = 5000;
                string head = ReadHttpHeaders(stream);
                if (string.IsNullOrEmpty(head))
                {
                    tcp.Close();
                    return;
                }

                string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) { tcp.Close(); return; }

                string[] reqParts = lines[0].Split(' ');
                string method = reqParts.Length > 0 ? reqParts[0].ToUpperInvariant() : "";
                string path = reqParts.Length > 1 ? reqParts[1] : "/";

                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon > 0)
                    {
                        string k = lines[i].Substring(0, colon).Trim();
                        string v = lines[i].Substring(colon + 1).Trim();
                        headers[k] = v;
                    }
                }

                string upgrade;
                string wsKey;
                headers.TryGetValue("Upgrade", out upgrade);
                headers.TryGetValue("Sec-WebSocket-Key", out wsKey);

                if (!string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(wsKey))
                {
                    HandleHttp(stream, method, path);
                    tcp.Close();
                    return;
                }

                // Complete RFC 6455 Handshake
                string accept;
                using (SHA1 sha1 = SHA1.Create())
                {
                    byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(wsKey + WsGuid));
                    accept = Convert.ToBase64String(hash);
                }

                string handshake =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(handshake);
                stream.Write(hb, 0, hb.Length);
                stream.Flush();
                stream.ReadTimeout = Timeout.Infinite;

                int cid = Interlocked.Increment(ref _nextId);
                session = new ClientSession(cid, tcp);

                ClientSession previous;
                lock (_clientLock)
                {
                    previous = _activeClient;
                    _activeClient = session;
                }
                if (previous != null) previous.Close();

                Dictionary<string, object> hello = new Dictionary<string, object>();
                hello["type"] = "hello";
                hello["app"] = "VoiceNest";
                hello["version"] = "2.2.0";
                session.SendJson(hello);

                NotifyConnectionChanged(true);

                // Frame loop
                int fragOpcode = -1;
                MemoryStream fragBuf = null;

                while (_running && !session.Closed)
                {
                    int opcode;
                    bool fin;
                    byte[] payload;
                    if (!ReadFrame(stream, out opcode, out fin, out payload))
                        break;

                    if (opcode == OpClose) break;
                    if (opcode == OpPing)
                    {
                        session.SendFrame(payload, OpPong);
                        continue;
                    }
                    if (opcode == OpPong) continue;

                    if (opcode == OpText || opcode == OpBin)
                    {
                        if (fin)
                        {
                            if (opcode == OpText) DispatchText(session, payload);
                        }
                        else
                        {
                            fragOpcode = opcode;
                            fragBuf = new MemoryStream();
                            fragBuf.Write(payload, 0, payload.Length);
                        }
                    }
                    else if (opcode == OpCont && fragOpcode >= 0 && fragBuf != null)
                    {
                        fragBuf.Write(payload, 0, payload.Length);
                        if (fin)
                        {
                            byte[] full = fragBuf.ToArray();
                            int op = fragOpcode;
                            fragOpcode = -1;
                            fragBuf.Dispose();
                            fragBuf = null;
                            if (op == OpText) DispatchText(session, full);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (session != null)
                {
                    bool becameDisconnected = false;
                    lock (_clientLock)
                    {
                        if (_activeClient == session)
                        {
                            _activeClient = null;
                            becameDisconnected = true;
                        }
                    }
                    session.Close();
                    if (becameDisconnected) NotifyConnectionChanged(false);
                }
                else
                {
                    try { tcp.Close(); } catch { }
                }
            }
        }

        private void DispatchText(ClientSession session, byte[] payload)
        {
            try
            {
                string json = Encoding.UTF8.GetString(payload);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 8 * 1024 * 1024;
                Dictionary<string, object> msg = ser.Deserialize<Dictionary<string, object>>(json);
                if (msg == null) return;

                object tObj;
                if (msg.TryGetValue("type", out tObj) && string.Equals(Convert.ToString(tObj), "ping", StringComparison.Ordinal))
                {
                    Dictionary<string, object> pong = new Dictionary<string, object>();
                    pong["type"] = "pong";
                    pong["ts"] = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
                    session.SendJson(pong);
                    return;
                }

                if (_onMessage != null) _onMessage(msg);
            }
            catch { }
        }

        private void HandleHttp(NetworkStream stream, string method, string path)
        {
            try
            {
                if (method == "OPTIONS")
                {
                    byte[] opt = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 204 No Content\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, OPTIONS\r\nAccess-Control-Allow-Headers: *\r\nConnection: close\r\n\r\n");
                    stream.Write(opt, 0, opt.Length);
                    return;
                }

                if (path.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
                {
                    Dictionary<string, object> data = _getHealth != null ? _getHealth() : new Dictionary<string, object>();
                    data["ok"] = true;
                    data["engine"] = "native-win64-csharp";
                    data["port"] = _port;
                    data["extensionConnected"] = IsConnected;

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    byte[] body = Encoding.UTF8.GetBytes(ser.Serialize(data));
                    byte[] hdr = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Content-Length: " + body.Length + "\r\n" +
                        "Connection: close\r\n\r\n");
                    stream.Write(hdr, 0, hdr.Length);
                    stream.Write(body, 0, body.Length);
                    return;
                }

                byte[] nf = Encoding.ASCII.GetBytes("{\"error\":\"not_found\"}");
                byte[] nfHdr = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 404 Not Found\r\nContent-Type: application/json\r\nContent-Length: " + nf.Length + "\r\nConnection: close\r\n\r\n");
                stream.Write(nfHdr, 0, nfHdr.Length);
                stream.Write(nf, 0, nf.Length);
            }
            catch { }
        }

        private void NotifyConnectionChanged(bool connected)
        {
            try
            {
                if (_onConnectionChanged != null) _onConnectionChanged(connected);
            }
            catch { }
        }

        private static string ReadHttpHeaders(NetworkStream stream)
        {
            byte[] buf = new byte[8192];
            int total = 0;
            while (total < buf.Length)
            {
                int b = stream.ReadByte();
                if (b < 0) return null;
                buf[total++] = (byte)b;
                if (total >= 4 &&
                    buf[total - 4] == '\r' &&
                    buf[total - 3] == '\n' &&
                    buf[total - 2] == '\r' &&
                    buf[total - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(buf, 0, total);
                }
            }
            return null;
        }

        private static bool ReadExact(Stream s, byte[] buf, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = s.Read(buf, offset, count - offset);
                if (n <= 0) return false;
                offset += n;
            }
            return true;
        }

        private static bool ReadFrame(Stream s, out int opcode, out bool fin, out byte[] payload)
        {
            opcode = 0;
            fin = true;
            payload = null;

            byte[] hdr = new byte[2];
            if (!ReadExact(s, hdr, 2)) return false;

            fin = (hdr[0] & 0x80) != 0;
            opcode = hdr[0] & 0x0F;
            bool masked = (hdr[1] & 0x80) != 0;
            long len = hdr[1] & 0x7F;

            if (len == 126)
            {
                byte[] ext = new byte[2];
                if (!ReadExact(s, ext, 2)) return false;
                len = (ext[0] << 8) | ext[1];
            }
            else if (len == 127)
            {
                byte[] ext = new byte[8];
                if (!ReadExact(s, ext, 8)) return false;
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
            }

            if (len < 0 || len > 4 * 1024 * 1024) return false;

            byte[] mask = null;
            if (masked)
            {
                mask = new byte[4];
                if (!ReadExact(s, mask, 4)) return false;
            }

            payload = new byte[len];
            if (len > 0 && !ReadExact(s, payload, (int)len)) return false;

            if (masked && len > 0)
            {
                for (int i = 0; i < payload.Length; i++)
                    payload[i] = (byte)(payload[i] ^ mask[i & 3]);
            }

            return true;
        }

        private static byte[] BuildServerFrame(byte[] payload, int opcode)
        {
            int len = payload != null ? payload.Length : 0;
            int hdrLen = len < 126 ? 2 : (len < 65536 ? 4 : 10);
            byte[] frame = new byte[hdrLen + len];
            frame[0] = (byte)(0x80 | (opcode & 0x0F));

            if (len < 126)
            {
                frame[1] = (byte)len;
            }
            else if (len < 65536)
            {
                frame[1] = 126;
                frame[2] = (byte)((len >> 8) & 0xFF);
                frame[3] = (byte)(len & 0xFF);
            }
            else
            {
                frame[1] = 127;
                long l = len;
                for (int i = 0; i < 8; i++)
                    frame[9 - i] = (byte)((l >> (i * 8)) & 0xFF);
            }

            if (len > 0) Buffer.BlockCopy(payload, 0, frame, hdrLen, len);
            return frame;
        }
    }
}
