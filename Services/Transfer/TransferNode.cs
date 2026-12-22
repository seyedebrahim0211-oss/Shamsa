using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Shamsa.Services.Transfer;

/// <summary>
/// This PC as a LocalSend peer: an HTTPS API on port 53317 (self-signed certificate, as in LocalSend),
/// UDP multicast discovery on 224.0.0.167:53317 with an HTTP subnet scan as fallback, and a plain-HTTP page
/// for phones without the app (QR code). Only private-network and loopback addresses are answered.
/// </summary>
internal sealed class TransferNode : IAsyncDisposable
{
    readonly WebApplication _server;
    readonly X509Certificate2 _cert;
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<string, Peer> _peers = new();
    readonly HttpClient _http;
    readonly int _wantedPort, _wantedWebPort;
    Socket? _multicast;
    string[] _webFiles = [];

    /// <summary>Listen address; tests use loopback so no firewall prompt appears.</summary>
    internal static IPAddress BindAddress { get; set; } = IPAddress.Any;

    public ReceiveCoordinator Receiver { get; } = new();
    public string Fingerprint { get; }
    public string WebToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(9)).ToLowerInvariant();
    public int Port { get; private set; }
    public int WebPort { get; private set; }
    public bool MulticastListening => _multicast != null;
    public event Action? PeersChanged;
    public IReadOnlyList<Peer> Peers => _peers.Values.OrderByDescending(p => p.IsMobile).ThenBy(p => p.Alias).ToList();

    /// <summary>Files offered for download on the browser page.</summary>
    public string[] WebFiles { get => _webFiles; set => _webFiles = value.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }

    public DeviceInfo Me(bool announce = false) => new()
    {
        Alias = TransferSettings.Current.Alias,
        DeviceModel = "Windows",
        DeviceType = "desktop",
        Fingerprint = Fingerprint,
        Port = Port,
        Protocol = "https",
        Download = false,
        Announce = announce ? true : null,
    };

    public TransferNode(int port = TransferProtocol.DefaultPort, int webPort = TransferProtocol.DefaultPort + 1, X509Certificate2? certificate = null)
    {
        _wantedPort = port;
        _wantedWebPort = webPort;
        _cert = certificate ?? Identity.Load();
        Fingerprint = Convert.ToHexString(SHA256.HashData(_cert.RawData)).ToLowerInvariant();
        _http = CreateClient(TimeSpan.FromSeconds(4));
        _server = Build(port, webPort);
    }

    /// <summary>
    /// HTTP client for other LocalSend devices. Current LocalSend phones only talk to senders that present a TLS
    /// client certificate (otherwise they answer with the TLS alert "certificate required"), so ours is always offered.
    /// When <paramref name="pinned"/> is a certificate fingerprint, only the device that owns it is accepted.
    /// </summary>
    HttpClient CreateClient(TimeSpan connectTimeout, string? pinned = null, Action? onMismatch = null) => new(new SocketsHttpHandler
    {
        UseProxy = false, // LAN only: a system proxy or VPN client must never see these requests
        AllowAutoRedirect = false,
        SslOptions =
        {
            LocalCertificateSelectionCallback = (_, _, _, _, _) => _cert,
            // Certificates are self-signed; identity is the fingerprint, as in the official apps.
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate == null) return false;
                if (pinned == null || MatchesFingerprint(certificate.GetRawCertData(), pinned)) return true;
                onMismatch?.Invoke();
                return false;
            },
        },
        ConnectTimeout = connectTimeout,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static bool MatchesFingerprint(byte[] certificate, string fingerprint) =>
        Convert.ToHexString(SHA256.HashData(certificate)).Equals(fingerprint, StringComparison.OrdinalIgnoreCase);

    /// <summary>The newest known address of a device (its IP may have changed since the card was drawn).</summary>
    public Peer Latest(Peer peer) => _peers.TryGetValue(peer.Fingerprint, out var current) ? current : peer;

    WebApplication Build(int port, int webPort)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(BindAddress, port, o => { o.Protocols = HttpProtocols.Http1; o.UseHttps(_cert); });
            k.Listen(BindAddress, webPort, o => o.Protocols = HttpProtocols.Http1);
            k.Limits.MaxConcurrentConnections = 64;
            k.Limits.MaxRequestBodySize = TransferProtocol.MaxFileSize;
            k.Limits.MinRequestBodyDataRate = null; // phones on weak Wi-Fi pause; size checks catch truncation
        });
        var app = builder.Build();
        app.Run(Handle);
        return app;
    }

    public async Task StartAsync()
    {
        try { await _server.StartAsync(_stop.Token); }
        catch (IOException ex)
        {
            // Port taken (often by the LocalSend desktop app itself): fall back to free ports and announce them.
            AppLog.Warn("Transfer ports busy, using free ones: " + ex.Message);
            await _server.DisposeAsync();
            _http.Dispose();
            throw new PortsBusyException();
        }
        Port = _wantedPort;
        WebPort = _wantedWebPort;
        StartMulticast();
        _ = Task.Run(() => AnnounceAsync(_stop.Token));
        _ = Task.Run(() => SweepAsync(_stop.Token));
    }

    internal sealed class PortsBusyException : Exception;

    /// <summary>Starts on the LocalSend port when free, otherwise on free ports.</summary>
    public static async Task<TransferNode> CreateAsync()
    {
        var node = new TransferNode();
        try { await node.StartAsync(); return node; }
        catch (PortsBusyException)
        {
            var other = new TransferNode(FreePort(), FreePort());
            await other.StartAsync();
            return other;
        }
    }

    static int FreePort()
    {
        using var l = new TcpListener(BindAddress, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public string? WebLink(IPAddress? host = null)
    {
        host ??= PhoneSession.Addresses().FirstOrDefault();
        return host == null ? null : $"http://{host}:{WebPort}/{WebToken}/";
    }

    // ------------------------------------------------------------------ HTTP

    async Task Handle(HttpContext c)
    {
        var req = c.Request;
        var res = c.Response;
        res.Headers.CacheControl = "no-store";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        var remote = c.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } m ? m.MapToIPv4() : c.Connection.RemoteIpAddress;
        if (!TransferProtocol.Trusted(remote)) { res.StatusCode = 403; return; }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, c.RequestAborted);
        var ct = cancel.Token;
        string path = req.Path.Value ?? "";
        try
        {
            if (path.StartsWith(TransferProtocol.Api, StringComparison.Ordinal) || path.StartsWith("/api/localsend/v1/", StringComparison.Ordinal))
                await HandleApi(c, path, remote!, ct);
            else if (!req.IsHttps)
                await HandleWeb(c, path, remote!, ct);
            else res.StatusCode = 404;
        }
        catch (OperationCanceledException) { if (!res.HasStarted) res.StatusCode = 409; }
        catch (JsonException) { if (!res.HasStarted) res.StatusCode = 400; }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException e) { if (!res.HasStarted) res.StatusCode = e.StatusCode; }
    }

    const long MaxJsonBody = 1024 * 1024;
    const int MaxPeers = 64;
    readonly Dictionary<IPAddress, (int Failures, DateTime Until)> _pinFailures = new();

    static bool rest_IsUpload(string path, string prefix) => path.Length > prefix.Length && path[prefix.Length..] == "upload";

    /// <summary>Checks the optional receive PIN in constant time; five wrong tries lock that address out for a minute.</summary>
    bool PinAccepted(string? given, IPAddress remote)
    {
        string pin = TransferSettings.Current.ReceivePin ?? "";
        if (pin.Length == 0) return true;
        lock (_pinFailures)
        {
            if (_pinFailures.TryGetValue(remote, out var f) && f.Failures >= 5 && DateTime.UtcNow < f.Until) return false;
            bool ok = given != null && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(pin));
            if (ok) { _pinFailures.Remove(remote); return true; }
            if (_pinFailures.Count > 256) _pinFailures.Clear();
            int n = (_pinFailures.TryGetValue(remote, out f) ? f.Failures : 0) + 1;
            _pinFailures[remote] = (n, DateTime.UtcNow.AddMinutes(1));
            return false;
        }
    }

    async Task HandleApi(HttpContext c, string path, IPAddress remote, CancellationToken ct)
    {
        var req = c.Request;
        var res = c.Response;
        var op = path[(path.LastIndexOf('/') + 1)..];
        // Small JSON requests must stay small; only "upload" streams a file body.
        if (op != "upload" && c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxJsonBody;
        switch (req.Method, op)
        {
            case ("GET", "info"):
                await res.WriteAsJsonAsync(Me() with { Port = null, Protocol = null }, TransferProtocol.Json, ct);
                return;
            case ("POST", "register"):
            {
                var info = await JsonSerializer.DeserializeAsync<DeviceInfo>(req.Body, TransferProtocol.Json, ct);
                if (info != null) AddPeer(info, remote, info.Port ?? TransferProtocol.DefaultPort, info.Protocol ?? "https");
                await res.WriteAsJsonAsync(Me() with { Port = null, Protocol = null }, TransferProtocol.Json, ct);
                return;
            }
            case ("POST", "prepare-upload"):
            {
                var body = await JsonSerializer.DeserializeAsync<PrepareUploadRequest>(req.Body, TransferProtocol.Json, ct);
                if (body == null) { res.StatusCode = 400; return; }
                if (!PinAccepted(req.Query["pin"], remote)) { res.StatusCode = 401; return; }
                if (body.Info.Fingerprint is { Length: > 0 } fp && fp != Fingerprint)
                    AddPeer(body.Info, remote, body.Info.Port ?? TransferProtocol.DefaultPort, body.Info.Protocol ?? "https");
                var (status, answer) = await Receiver.PrepareAsync(body, remote, false, ct);
                res.StatusCode = status;
                if (answer != null) await res.WriteAsJsonAsync(answer, TransferProtocol.Json, ct);
                return;
            }
            case ("POST", "upload"):
                res.StatusCode = await Receiver.ReceiveAsync(req.Query["sessionId"], req.Query["fileId"], req.Query["token"],
                    req.ContentLength, req.Body, remote, ct);
                return;
            case ("POST", "cancel"):
                Receiver.Cancel(req.Query["sessionId"], remote);
                res.StatusCode = 200;
                return;
            default:
                res.StatusCode = 404;
                return;
        }
    }

    async Task HandleWeb(HttpContext c, string path, IPAddress remote, CancellationToken ct)
    {
        var req = c.Request;
        var res = c.Response;
        var prefix = "/" + WebToken + "/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) { res.StatusCode = 404; return; }
        // DNS-rebinding guard: the page is only ever opened through an IP address (the QR code), never a host name.
        if (!IPAddress.TryParse(req.Host.Host, out _)) { res.StatusCode = 404; return; }
        if (c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } webLimit && !rest_IsUpload(path, prefix))
            webLimit.MaxRequestBodySize = MaxJsonBody;
        var rest = path[prefix.Length..];
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; connect-src 'self'; frame-ancestors 'none'";
        var files = _webFiles;
        if (req.Method == "GET" && rest.Length == 0)
        {
            res.ContentType = "text/html; charset=utf-8";
            await res.WriteAsync(PhoneSession.Page(TransferSettings.Current.Alias, files), ct);
            return;
        }
        if (req.Method is "GET" or "HEAD" && rest.StartsWith("f/", StringComparison.Ordinal) &&
            int.TryParse(rest[2..], out var i) && i >= 0 && i < files.Length && File.Exists(files[i]))
        {
            await Results.File(files[i], TransferProtocol.MimeOf(files[i]), Path.GetFileName(files[i]), enableRangeProcessing: true).ExecuteAsync(c);
            return;
        }
        // Writes need a same-origin request from the page itself.
        if (req.Method != "POST" || req.Headers.Origin.ToString() != "http://" + req.Host.Value) { res.StatusCode = 404; return; }
        switch (rest)
        {
            case "prepare":
            {
                var body = await JsonSerializer.DeserializeAsync<PrepareUploadRequest>(req.Body, TransferProtocol.Json, ct);
                if (body == null) { res.StatusCode = 400; return; }
                body = body with { Info = body.Info with { DeviceType = "web", Fingerprint = "" } };
                var (status, answer) = await Receiver.PrepareAsync(body, remote, true, ct);
                res.StatusCode = status;
                if (answer != null) await res.WriteAsJsonAsync(answer, TransferProtocol.Json, ct);
                return;
            }
            case "upload":
                res.StatusCode = await Receiver.ReceiveAsync(req.Query["sessionId"], req.Query["fileId"], req.Query["token"],
                    req.ContentLength, req.Body, remote, ct);
                return;
            case "cancel":
                Receiver.Cancel(req.Query["sessionId"], remote);
                res.StatusCode = 200;
                return;
            default:
                res.StatusCode = 404;
                return;
        }
    }

    // ------------------------------------------------------------------ discovery

    void AddPeer(DeviceInfo info, IPAddress address, int port, string protocol)
    {
        if (string.IsNullOrEmpty(info.Fingerprint) || info.Fingerprint == Fingerprint || info.Fingerprint.Length > 128) return;
        if (_peers.Count >= MaxPeers && !_peers.ContainsKey(info.Fingerprint)) return; // a flood of fake devices cannot grow the list
        if (port is <= 0 or > 65535 || protocol is not ("http" or "https")) return;
        var alias = string.IsNullOrWhiteSpace(info.Alias) ? "دستگاه" : info.Alias.Trim();
        var peer = new Peer(info.Fingerprint, alias[..Math.Min(alias.Length, 60)], info.DeviceModel, TransferProtocol.NormalizeType(info.DeviceType), address, port, protocol);
        _peers[info.Fingerprint] = peer;
        PeersChanged?.Invoke();
    }

    void StartMulticast()
    {
        if (IPAddress.IsLoopback(BindAddress)) return;
        try
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Bind(new IPEndPoint(IPAddress.Any, TransferProtocol.DefaultPort));
            int joined = 0;
            foreach (var local in PhoneSession.LanAddresses())
                try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(TransferProtocol.MulticastGroup, local)); joined++; }
                catch (SocketException) { }
            if (joined == 0) s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(TransferProtocol.MulticastGroup));
            _multicast = s;
            _ = Task.Run(() => ListenAsync(s, _stop.Token));
        }
        catch (SocketException ex) { AppLog.Warn("Multicast discovery unavailable: " + ex.Message); }
    }

    async Task ListenAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult r;
            try { r = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            if (r.RemoteEndPoint is not IPEndPoint from || !TransferProtocol.Trusted(from.Address)) continue;
            DeviceInfo? info;
            try { info = JsonSerializer.Deserialize<DeviceInfo>(buffer.AsSpan(0, r.ReceivedBytes), TransferProtocol.Json); }
            catch (JsonException) { continue; }
            if (info == null || info.Fingerprint == Fingerprint || string.IsNullOrEmpty(info.Fingerprint)) continue;
            int port = info.Port ?? TransferProtocol.DefaultPort;
            string protocol = info.Protocol ?? "https";
            AddPeer(info, from.Address, port, protocol);
            if (info.Announce == true) _ = Task.Run(() => AnswerAsync(from.Address, port, protocol, ct));
        }
    }

    /// <summary>Replies to an announcement the LocalSend way: HTTP register first, multicast as fallback.</summary>
    async Task AnswerAsync(IPAddress address, int port, string protocol, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var r = await _http.PostAsJsonAsync($"{protocol}://{address}:{port}{TransferProtocol.Api}/register", Me(), TransferProtocol.Json, timeout.Token);
            if (r.IsSuccessStatusCode) return;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        await SendMulticastAsync(Me() with { Announce = false });
    }

    async Task SendMulticastAsync(DeviceInfo info)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(info, TransferProtocol.Json);
        foreach (var local in PhoneSession.LanAddresses())
        {
            try
            {
                using var u = new UdpClient(new IPEndPoint(local, 0));
                u.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
                await u.SendAsync(bytes, new IPEndPoint(TransferProtocol.MulticastGroup, TransferProtocol.DefaultPort));
            }
            catch (SocketException) { }
        }
    }

    async Task AnnounceAsync(CancellationToken ct)
    {
        foreach (var delay in new[] { 0, 600, 2500 })
        {
            try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { return; }
            await SendMulticastAsync(Me(announce: true));
        }
    }

    /// <summary>Clears the list and asks everyone on the network to answer again.</summary>
    public void Refresh()
    {
        _peers.Clear();
        PeersChanged?.Invoke();
        _ = Task.Run(() => AnnounceAsync(_stop.Token));
    }

    async Task SweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
            var old = _peers.Values.Where(p => DateTime.UtcNow - p.LastSeen > TimeSpan.FromMinutes(15)).ToList();
            foreach (var p in old) _peers.TryRemove(p.Fingerprint, out _);
            if (old.Count > 0) PeersChanged?.Invoke();
        }
    }

    /// <summary>
    /// Fallback when the router blocks multicast: asks every address of each local /24 (or smaller) subnet.
    /// </summary>
    public async Task ScanAsync(IProgress<double>? progress, CancellationToken ct)
    {
        var targets = new List<IPAddress>();
        foreach (var (local, mask) in PhoneSession.Subnets())
            targets.AddRange(PhoneSession.Hosts(local, mask));
        int done = 0;
        var me = Me();
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 48, CancellationToken = ct }, async (target, token) =>
        {
            foreach (var protocol in new[] { "https", "http" })
            {
                try
                {
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(token);
                    t.CancelAfter(TimeSpan.FromMilliseconds(1200));
                    using var r = await _http.PostAsJsonAsync($"{protocol}://{target}:{TransferProtocol.DefaultPort}{TransferProtocol.Api}/register", me, TransferProtocol.Json, t.Token);
                    if (!r.IsSuccessStatusCode) continue;
                    var info = await r.Content.ReadFromJsonAsync<DeviceInfo>(TransferProtocol.Json, t.Token);
                    if (info != null) AddPeer(info, target, TransferProtocol.DefaultPort, protocol);
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
                {
                    if (token.IsCancellationRequested) return;
                }
            }
            progress?.Report((double)Interlocked.Increment(ref done) / targets.Count);
        });
    }

    // ------------------------------------------------------------------ sending

    public sealed class PinRequiredException : Exception;

    /// <summary>
    /// Sends files to a peer. <paramref name="entries"/> pairs each local file with the name the receiver sees
    /// (relative paths keep folder structure). The session is updated live for the progress view.
    /// </summary>
    public async Task SendAsync(Peer peer, TransferSession session, IReadOnlyList<(string Path, string Name)> entries, string? pin = null)
    {
        bool mismatch = false;
        bool pinnable = peer.Protocol == "https" && peer.Fingerprint.Length == 64 && peer.Fingerprint.All(Uri.IsHexDigit);
        using var http = CreateClient(TimeSpan.FromSeconds(8), pinnable ? peer.Fingerprint : null, () => mismatch = true);
        try { await SendCoreAsync(http, peer, session, entries, pin); }
        catch (OperationCanceledException) when (session.Cancel.IsCancellationRequested) { End(session, TransferState.Cancelled, "ارسال لغو شد"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or UnauthorizedAccessException or OperationCanceledException)
        {
            AppLog.Warn($"Send to {peer.BaseUrl} failed: " + Describe(ex));
            End(session, TransferState.Failed, mismatch
                ? "هویت این دستگاه با چیزی که در شبکه اعلام شده یکی نیست؛ برای امنیت چیزی ارسال نشد. «تازه‌سازی» را بزنید."
                : Explain(ex));
        }
    }

    // The message goes first: the UI timer reads both as soon as the state says "finished".
    static void End(TransferSession session, TransferState state, string message) { session.Message = message; session.State = state; }

    static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e != null; e = e.InnerException) parts.Add($"{e.GetType().Name}: {e.Message}");
        return string.Join(" <- ", parts);
    }

    /// <summary>What went wrong, in words the user can act on.</summary>
    internal static string Explain(Exception ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException) return "فایل انتخاب‌شده دیگر سر جایش نیست؛ دوباره انتخابش کنید.";
        if (ex is UnauthorizedAccessException) return "اجازهٔ خواندن فایل داده نشد. شاید برنامهٔ دیگری آن را باز کرده باشد.";
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return "گوشی پیدا شد ولی برنامهٔ انتقال روی آن باز نیست. آن را باز و روشن نگه دارید و دوباره بزنید.";
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted })
                return "گوشی وسط کار اتصال را بست. صفحهٔ گوشی را روشن نگه دارید و دوباره بزنید.";
            if (e is SocketException or TimeoutException)
                return "گوشی پاسخ نداد. هر دو باید روی یک وای‌فای باشند؛ اگر VPN روشن است، دسترسی به شبکهٔ محلی را در آن باز کنید.";
            if (e is System.Security.Authentication.AuthenticationException)
                return "اتصال امن با گوشی برقرار نشد. برنامهٔ انتقال را روی گوشی به‌روز کنید و دوباره بزنید.";
        }
        if (ex is JsonException) return "پاسخ گوشی خوانا نبود. برنامهٔ انتقال را روی گوشی به‌روز کنید.";
        if (ex is IOException) return "فایل خوانده نشد. شاید برنامهٔ دیگری آن را باز کرده باشد.";
        return "ارتباط با گوشی قطع شد. دوباره امتحان کنید.";
    }

    async Task SendCoreAsync(HttpClient http, Peer peer, TransferSession session, IReadOnlyList<(string Path, string Name)> entries, string? pin)
    {
        var ct = session.Cancel.Token;
        var files = new Dictionary<string, FileDto>();
        for (int i = 0; i < entries.Count; i++)
        {
            var item = session.Items[i];
            var fi = new FileInfo(entries[i].Path);
            files[item.Id] = new FileDto
            {
                Id = item.Id, FileName = entries[i].Name.Replace('\\', '/'), Size = fi.Length, FileType = TransferProtocol.MimeOf(fi.Name),
                Preview = item.Preview,
                Metadata = new FileMetadata { Modified = fi.LastWriteTimeUtc.ToString("O"), Accessed = fi.LastAccessTimeUtc.ToString("O") }
            };
        }
        session.State = TransferState.Waiting;
        session.Message = "منتظر تأیید روی " + peer.Alias + "…";
        var url = $"{peer.BaseUrl}{TransferProtocol.Api}/prepare-upload" + (pin != null ? "?pin=" + Uri.EscapeDataString(pin) : "");
        using var prepare = await http.PostAsJsonAsync(url, new PrepareUploadRequest { Info = Me(), Files = files }, TransferProtocol.Json, ct);
        switch ((int)prepare.StatusCode)
        {
            case 204:
                foreach (var it in session.Items) { it.Done = it.Size; it.State = TransferState.Done; }
                End(session, TransferState.Done, "ارسال شد");
                return;
            case 401: throw new PinRequiredException();
            case 403: End(session, TransferState.Declined, peer.Alias + " درخواست را رد کرد"); return;
            case 409: End(session, TransferState.Failed, peer.Alias + " مشغول انتقال دیگری است"); return;
            case 429: End(session, TransferState.Failed, "درخواست‌ها زیاد بود؛ کمی بعد دوباره امتحان کنید"); return;
        }
        if (!prepare.IsSuccessStatusCode) { End(session, TransferState.Failed, $"گیرنده خطا داد ({(int)prepare.StatusCode})"); return; }
        var answer = await prepare.Content.ReadFromJsonAsync<PrepareUploadResponse>(TransferProtocol.Json, ct)
                     ?? throw new HttpRequestException("empty answer");
        session.Message = null;
        session.Start();
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var item = session.Items[i];
                if (!answer.Files.TryGetValue(item.Id, out var token)) { item.Done = item.Size; item.State = TransferState.Done; continue; }
                item.State = TransferState.Running;
                await using var stream = new FileStream(entries[i].Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, true);
                using var content = new ProgressContent(stream, item, session);
                var upload = $"{peer.BaseUrl}{TransferProtocol.Api}/upload?sessionId={Uri.EscapeDataString(answer.SessionId)}&fileId={Uri.EscapeDataString(item.Id)}&token={Uri.EscapeDataString(token)}";
                using var r = await http.PostAsync(upload, content, ct);
                item.State = r.IsSuccessStatusCode ? TransferState.Done : TransferState.Failed;
                if (!r.IsSuccessStatusCode && (int)r.StatusCode is 403 or 409)
                {
                    End(session, TransferState.Cancelled, "گیرنده انتقال را متوقف کرد"); return;
                }
            }
            if (session.Items.Any(i => i.State == TransferState.Failed)) End(session, TransferState.Failed, "برخی فایل‌ها ارسال نشدند");
            else End(session, TransferState.Done, "همهٔ فایل‌ها ارسال شد");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            End(session, TransferState.Cancelled, "ارسال لغو شد");
            try
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var _ = await http.PostAsync($"{peer.BaseUrl}{TransferProtocol.Api}/cancel?sessionId={Uri.EscapeDataString(answer.SessionId)}", null, t.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        }
    }

    sealed class ProgressContent(Stream source, TransferItem item, TransferSession session) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            var buffer = new byte[1 << 17];
            int read;
            item.Done = 0;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), ct);
                item.Add(read);
                session.LastActivity = DateTime.UtcNow;
            }
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override bool TryComputeLength(out long length) { length = source.Length; return true; }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { _multicast?.Dispose(); } catch (SocketException) { }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await _server.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await _server.DisposeAsync();
        _http.Dispose();
        _stop.Dispose();
    }

    // ------------------------------------------------------------------ identity

    /// <summary>A persistent self-signed certificate, stored DPAPI-protected for the current user.</summary>
    internal static class Identity
    {
        static string FilePath => Path.Combine(AppPaths.DataDir, "transfer-identity.bin");

        public static X509Certificate2 Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var pfx = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
                    var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
                    if (cert.HasPrivateKey && cert.NotAfter > DateTime.Now.AddDays(30)) return cert;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { AppLog.Warn("Transfer identity reset: " + ex.Message); }
            // Keep the PFX bytes themselves: the imported key is not exportable, so exporting it again always failed and
            // the PC showed up on phones as a new, unknown device after every start.
            var created = CreatePfx();
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllBytes(FilePath, ProtectedData.Protect(created, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { AppLog.Warn("Transfer identity not saved: " + ex.Message); }
            return Import(created);
        }

        // Re-import so SChannel can use the private key for TLS.
        static X509Certificate2 Import(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);

        public static X509Certificate2 Create() => Import(CreatePfx());

        internal static byte[] CreatePfx()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Negarkhaneh", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            return cert.Export(X509ContentType.Pfx);
        }
    }
}
