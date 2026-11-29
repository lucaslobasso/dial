// Settings page server: a tiny HTTP/1.1 server on a loopback TcpListener (no http.sys, no ASP.NET), Native AOT friendly.
// Guards: loopback only, Host header must be 127.0.0.1:<port> or localhost:<port> (DNS rebinding), non-GET needs X-Dial: 1.
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dial;

static class Server
{
    static TcpListener? listener;
    static int port;
    static readonly object gate = new();
    static readonly List<Stream> sse = new();
    static Timer? pinger;

    public static string Url => $"http://127.0.0.1:{port}/";

    /// <summary>Vendored transit-ui files (web/transit, synced from transit-ui): the only static paths served besides "/".
    /// The embedded resource name is the path without the leading slash (see Dial.csproj).</summary>
    static readonly Dictionary<string, string> Vendored = new(StringComparer.Ordinal)
    {
        ["/transit/src/fonts.css"] = "text/css; charset=utf-8",
        ["/transit/src/tokens.css"] = "text/css; charset=utf-8",
        ["/transit/src/accent.css"] = "text/css; charset=utf-8",
        ["/transit/src/light.css"] = "text/css; charset=utf-8",
        ["/transit/src/base.css"] = "text/css; charset=utf-8",
        ["/transit/fonts/FiraCode-400.woff2"] = "font/woff2",
        ["/transit/fonts/FiraCode-500.woff2"] = "font/woff2",
        ["/transit/fonts/FiraCode-600.woff2"] = "font/woff2",
        ["/transit/fonts/FiraCode-700.woff2"] = "font/woff2",
    };

    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    public static void Start(int p)
    {
        lock (gate)
        {
            if (listener is not null) return;
            try
            {
                port = p;
                listener = new TcpListener(IPAddress.Loopback, p);
                listener.Start();
                var l = listener;
                new Thread(() => AcceptLoop(l)) { IsBackground = true, Name = "dial-http" }.Start();
                pinger = new Timer(_ => Ping(), null, 20000, 20000);
                Log.Write($"server: listening on {Url}");
            }
            catch (Exception e)
            {
                Log.Write($"server: cannot listen on port {p}: {e.Message}");
                try { listener?.Stop(); } catch { }
                listener = null;
            }
        }
    }

    public static void Stop()
    {
        lock (gate)
        {
            try { listener?.Stop(); } catch { }
            listener = null;
            pinger?.Dispose(); pinger = null;
            foreach (var s in sse) try { s.Dispose(); } catch { }
            sse.Clear();
            clients = 0;
        }
    }

    // Publish runs on the UI thread (key edges, fires): socket writes to a slow or stuck page must never stall it, so
    // events go through a bounded queue drained by one sender thread. Full = the page fell behind: drop the event.
    static readonly System.Collections.Concurrent.BlockingCollection<byte[]> outbox = new(256);
    static volatile int clients;
    static int senderStarted;

    static void Enqueue(byte[] data)
    {
        if (Interlocked.Exchange(ref senderStarted, 1) == 0)
            new Thread(() => { foreach (var d in outbox.GetConsumingEnumerable()) try { Broadcast(d); } catch { } })
                { IsBackground = true, Name = "dial-sse" }.Start();
        outbox.TryAdd(data);
    }

    public static void Publish(string json)
    {
        if (clients == 0) return; // nobody listening: skip the encode too
        Enqueue(Encoding.UTF8.GetBytes("data: " + json.Replace("\r", "").Replace("\n", " ") + "\n\n"));
    }

    static void Ping() { if (clients > 0) Enqueue(": ping\n\n"u8.ToArray()); }

    /// <summary>Sender thread only.</summary>
    static void Broadcast(byte[] data)
    {
        lock (gate)
        {
            for (int i = sse.Count - 1; i >= 0; i--)
            {
                try { sse[i].Write(data); sse[i].Flush(); }
                catch { try { sse[i].Dispose(); } catch { } sse.RemoveAt(i); }
            }
            clients = sse.Count;
        }
    }

    static void AcceptLoop(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = l.AcceptTcpClient(); }
            catch { return; }
            new Thread(() => Handle(c)) { IsBackground = true, Name = "dial-conn" }.Start();
        }
    }

    sealed class Req
    {
        public string Method = "", Path = "";
        public Dictionary<string, string> H = new(StringComparer.OrdinalIgnoreCase);
        public string Body = "";
    }

    static void Handle(TcpClient c)
    {
        bool keep = false;
        try
        {
            c.ReceiveTimeout = 10000; c.SendTimeout = 10000; c.NoDelay = true;
            var ns = c.GetStream();
            var req = ReadRequest(ns, out var bad);
            if (req is null) { if (bad is not null) Send(ns, 400, "text/plain", bad); return; }

            var okHosts = new[] { $"127.0.0.1:{port}", $"localhost:{port}" };
            if (!req.H.TryGetValue("Host", out var host) || !okHosts.Contains(host.ToLowerInvariant()))
            { Send(ns, 403, "text/plain", "bad host"); return; }
            if (req.Method != "GET")
            {
                if (!req.H.TryGetValue("X-Dial", out var xd) || xd != "1") { Send(ns, 403, "text/plain", "missing X-Dial"); return; }
                if (req.H.TryGetValue("Origin", out var o) && !okHosts.Contains(o.Replace("http://", "").ToLowerInvariant()))
                { Send(ns, 403, "text/plain", "bad origin"); return; }
            }

            var path = req.Path; int q = path.IndexOf('?'); if (q >= 0) path = path[..q];
            switch (req.Method, path)
            {
                case ("GET", "/"):
                    using (var rs = typeof(Server).Assembly.GetManifestResourceStream("index.html"))
                    {
                        if (rs is null) { Send(ns, 500, "text/plain", "page missing"); break; }
                        var ms = new MemoryStream(); rs.CopyTo(ms);
                        Send(ns, 200, "text/html; charset=utf-8", ms.ToArray());
                    }
                    break;
                case ("GET", "/api/config"): Json(ns, 200, Settings.ToJson(Settings.Current)); break;
                case ("GET", "/api/defaults"): Json(ns, 200, Settings.ToJson(Settings.Defaults())); break;
                case ("PUT", "/api/config"):
                    {
                        var cfg = Settings.Parse(req.Body, out var err);
                        if (cfg is null) { Json(ns, 400, Err(err ?? "invalid config")); break; }
                        if (cfg.Profiles.Count == 0) { Json(ns, 400, Err("at least one profile is required")); break; }
                        Settings.Save(cfg);
                        Json(ns, 200, "{\"ok\":true}");
                        break;
                    }
                case ("GET", "/api/devices"): Json(ns, 200, Devices()); break;
                case ("POST", "/api/test"):
                    {
                        Act? act;
                        try { act = JsonSerializer.Deserialize(req.Body, DialJson.Default.Act); }
                        catch (JsonException e) { Json(ns, 400, Err(e.Message)); break; }
                        if (act is null) { Json(ns, 400, Err("empty action")); break; }
                        Engine.Test(act);
                        Json(ns, 200, "{\"ok\":true}");
                        break;
                    }
                case ("GET", "/api/status"): Json(ns, 200, Engine.StatusJson()); break;
                case ("GET", "/api/lock"):
                case ("POST", "/api/lock"):
                    {
                        // body: on | off | toggle (GET = status). The state lives in memory only: a restart unlocks.
                        int mode = req.Method == "GET" ? 3 : req.Body.Trim().ToLowerInvariant() switch { "on" => 1, "off" => 0, "toggle" => 2, "status" => 3, _ => -1 };
                        if (mode < 0) { Json(ns, 400, Err("body must be on, off or toggle")); break; }
                        if (Program.RequestLock(mode) is not bool locked) { Json(ns, 503, Err("Dial is busy")); break; }
                        Json(ns, 200, locked ? "{\"locked\":true}" : "{\"locked\":false}");
                        break;
                    }
                case ("GET", "/api/events"):
                    {
                        c.ReceiveTimeout = 0; c.SendTimeout = 5000;
                        var head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: keep-alive\r\nX-Content-Type-Options: nosniff\r\n\r\n: hello\n\n";
                        ns.Write(Encoding.ASCII.GetBytes(head)); ns.Flush();
                        lock (gate) { sse.Add(ns); clients = sse.Count; }
                        keep = true;
                        break;
                    }
                case ("GET", var file) when Vendored.TryGetValue(file, out var type): // whitelist, no traversal
                    using (var rs = typeof(Server).Assembly.GetManifestResourceStream(file[1..]))
                    {
                        if (rs is null) { Send(ns, 404, "text/plain", "not found"); break; }
                        var ms = new MemoryStream(); rs.CopyTo(ms);
                        Send(ns, 200, type, ms.ToArray(), type == "font/woff2" ? "public, max-age=31536000, immutable" : "no-store");
                    }
                    break;
                default:
                    Send(ns, req.Method is "GET" or "PUT" or "POST" ? 404 : 405, "text/plain", "not found");
                    break;
            }
        }
        catch (Exception e) { if (e is not IOException) Log.Write($"server: {e.Message}"); }
        finally { if (!keep) try { c.Close(); } catch { } }
    }

    static Req? ReadRequest(Stream s, out string? bad)
    {
        bad = null;
        var buf = new List<byte>(1024);
        var one = new byte[1];
        // headers: read until CRLFCRLF (cap 64 KB)
        while (true)
        {
            int n = s.Read(one, 0, 1);
            if (n == 0) return null;
            buf.Add(one[0]);
            int L = buf.Count;
            if (L >= 4 && buf[L - 1] == '\n' && buf[L - 2] == '\r' && buf[L - 3] == '\n' && buf[L - 4] == '\r') break;
            if (L > 65536) { bad = "headers too large"; return null; }
        }
        var lines = Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        if (first.Length < 3) { bad = "bad request"; return null; }
        var r = new Req { Method = first[0].ToUpperInvariant(), Path = first[1] };
        for (int i = 1; i < lines.Length; i++)
        {
            int k = lines[i].IndexOf(':');
            if (k > 0) r.H[lines[i][..k].Trim()] = lines[i][(k + 1)..].Trim();
        }
        if (r.H.TryGetValue("Content-Length", out var cl))
        {
            if (!int.TryParse(cl, out var len) || len < 0 || len > 1_000_000) { bad = "bad content-length"; return null; }
            var body = new byte[len]; int got = 0;
            while (got < len) { int n = s.Read(body, got, len - got); if (n == 0) return null; got += n; }
            r.Body = Encoding.UTF8.GetString(body);
        }
        return r;
    }

    static string Err(string m)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); w.WriteString("error", m); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static string Devices()
    {
        List<(string Name, bool IsDefault)> render = new(), capture = new();
        List<string> monitors = new();
        var t = new Thread(() =>
        {
            try { CoInitializeEx(IntPtr.Zero, 0); } catch { }
            try { render = Audio.ListDevices("render"); } catch (Exception e) { Log.Write($"devices: {e.Message}"); }
            try { capture = Audio.ListDevices("capture"); } catch (Exception e) { Log.Write($"devices: {e.Message}"); }
            try { monitors = Display.ListMonitors(); } catch (Exception e) { Log.Write($"devices: {e.Message}"); }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) t.SetApartmentState(ApartmentState.MTA);
        t.Start(); t.Join(8000);

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var (key, list) in new[] { ("render", render), ("capture", capture) })
            {
                w.WriteStartArray(key);
                foreach (var d in list) { w.WriteStartObject(); w.WriteString("name", d.Name); w.WriteBoolean("default", d.IsDefault); w.WriteEndObject(); }
                w.WriteEndArray();
            }
            w.WriteStartArray("monitors");
            foreach (var m in monitors) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static void Json(Stream s, int code, string json) => Send(s, code, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
    static void Send(Stream s, int code, string type, string body) => Send(s, code, type, Encoding.UTF8.GetBytes(body));

    static void Send(Stream s, int code, string type, byte[] body, string cache = "no-store")
    {
        var reason = code switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 503 => "Service Unavailable", _ => "Error" };
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: {cache}\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        s.Write(Encoding.ASCII.GetBytes(head));
        s.Write(body);
        s.Flush();
    }
}
