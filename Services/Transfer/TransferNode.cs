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
using Microsoft.AspNetCore.Server.Kestrel.Https;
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
    readonly CancellationToken _stopToken; // stays usable after _stop is disposed
    int _disposed;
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
    public bool Disposed => Volatile.Read(ref _disposed) != 0;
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
        _stopToken = _stop.Token;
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
        // A phone that left the Wi-Fi says nothing: these probes notice it in about half a minute instead of never.
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 12);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 4);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 5);
                await socket.ConnectAsync(context.DnsEndPoint, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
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
            k.Listen(BindAddress, port, o => { 
                o.Protocols = HttpProtocols.Http1;
                // Asked for, not required: the certificate is what proves which phone is sending. Any self-signed one will do.
                o.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = _cert,
                    ClientCertificateMode = ClientCertificateMode.AllowCertificate,
                    ClientCertificateValidation = (_, _, _) => true,
                });
            });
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
        try { await _server.StartAsync(_stopToken); }
        // SocketException: Windows (Hyper-V, WSL) has reserved the port range, so it looks free but cannot be opened.
        catch (Exception ex) when (ex is IOException or SocketException)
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
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _ = Task.Run(() => AnnounceAsync(_stopToken));
        _ = Task.Run(() => SweepAsync(_stopToken));
    }

    /// <summary>Another Wi-Fi, a hotspot or a VPN came up: listen there too and look around again.</summary>
    void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (Disposed) return;
        if (_multicast == null) StartMulticast(); else JoinGroups(_multicast);
        Refresh();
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
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stopToken, c.RequestAborted);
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nearby transfer request: " + e.Message);
            if (!res.HasStarted) res.StatusCode = 500;
        }
    }

    // The list of 5000 files with long names and dates takes a few megabytes; everything else is tiny.
    const long MaxJsonBody = 1024 * 1024, MaxListBody = 8 * 1024 * 1024;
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
            limit.MaxRequestBodySize = op == "prepare-upload" ? MaxListBody : MaxJsonBody;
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
                if (body?.Info == null || body.Files == null) { res.StatusCode = 400; return; }
                string? verified = await VerifiedAsync(c.Connection.ClientCertificate, body.Info, remote, ct);
                // A trusted device has proven its identity, which is worth more than a PIN.
                if (!TransferSettings.IsTrusted(verified) && !PinAccepted(req.Query["pin"], remote)) { res.StatusCode = 401; return; }
                if (body.Info.Fingerprint is { Length: > 0 } fp && fp != Fingerprint)
                    AddPeer(body.Info, remote, body.Info.Port ?? TransferProtocol.DefaultPort, body.Info.Protocol ?? "https");
                var (status, answer) = await Receiver.PrepareAsync(body, remote, false, ct, verified);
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

    /// <summary>
    /// The fingerprint a sender has proven: by its TLS client certificate, or, for older apps that present none, by
    /// answering at its own address with the certificate it names. A name or a number in the request proves nothing.
    /// </summary>
    async Task<string?> VerifiedAsync(X509Certificate2? certificate, DeviceInfo info, IPAddress remote, CancellationToken ct)
    {
        string claimed = info.Fingerprint ?? "";
        if (certificate != null)
        {
            string proven = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
            return claimed.Length == 0 || proven.Equals(claimed, StringComparison.OrdinalIgnoreCase) ? proven : null;
        }
        if (claimed.Length != 64 || !claimed.All(Uri.IsHexDigit) || info.Protocol == "http" || info.Port is < 1 or > 65535) return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            using var http = CreateClient(TimeSpan.FromSeconds(2), claimed);
            using var r = await http.GetAsync($"https://{remote}:{info.Port ?? TransferProtocol.DefaultPort}{TransferProtocol.Api}/info", limit.Token);
            return claimed.ToLowerInvariant();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return null; }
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
            webLimit.MaxRequestBodySize = path.EndsWith("/prepare", StringComparison.Ordinal) ? MaxListBody : MaxJsonBody;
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
        if (req.Method == "GET" && rest == "version")
        {
            await res.WriteAsync(PhoneSession.FilesVersion(files), ct);
            return;
        }
        // Named by the file itself, not by its place in the list: the list may have changed since the page was loaded.
        if (req.Method is "GET" or "HEAD" && rest.StartsWith("f/", StringComparison.Ordinal) &&
            files.FirstOrDefault(f => PhoneSession.FileKey(f) == rest[2..]) is { } file && File.Exists(file))
        {
            await Results.File(file, TransferProtocol.MimeOf(file), Path.GetFileName(file), enableRangeProcessing: true).ExecuteAsync(c);
            return;
        }
        if (req.Method == "GET" && rest == "all.zip" && files.Length > 0)
        {
            res.ContentType = "application/zip";
            res.Headers.ContentDisposition = "attachment; filename=\"Negarkhaneh.zip\"";
            // The end of the archive is still written synchronously by .NET.
            if (c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>() is { } body) body.AllowSynchronousIO = true;
            await PhoneSession.WriteZipAsync(files, res.Body, ct);
            return;
        }
        // Writes need a same-origin request from the page itself.
        if (req.Method != "POST" || req.Headers.Origin.ToString() != "http://" + req.Host.Value) { res.StatusCode = 404; return; }
        switch (rest)
        {
            case "prepare":
            {
                var body = await JsonSerializer.DeserializeAsync<PrepareUploadRequest>(req.Body, TransferProtocol.Json, ct);
                if (body?.Info == null || body.Files == null) { res.StatusCode = 400; return; }
                body = body with { Info = body.Info with { DeviceType = "web", Fingerprint = "" } };
                var asking = Receiver.PrepareAsync(body, remote, true, ct);
                // Safari gives up on a request that stays silent for a minute: send a blank now and then while the
                // question is on the screen. The status line is gone by then, so the answer carries it.
                while (await Task.WhenAny(asking, Task.Delay(TimeSpan.FromSeconds(15), ct)) != asking && !ct.IsCancellationRequested)
                {
                    if (!res.HasStarted) res.ContentType = "application/json; charset=utf-8";
                    await res.WriteAsync(" ", ct);
                    await res.Body.FlushAsync(ct);
                }
                var (status, answer) = await asking;
                if (res.HasStarted)
                {
                    await res.WriteAsync(JsonSerializer.Serialize(new { status, sessionId = answer?.SessionId, files = answer?.Files }), ct);
                    return;
                }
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
        _peers.TryGetValue(info.Fingerprint, out var known);
        // Nobody may talk this PC into sending unencrypted to a device it already knows as encrypted.
        if (protocol == "http" && known is { Protocol: "https" }) return;
        _peers[info.Fingerprint] = peer;
        // A device that only says "still here" must not redraw the list under the user's mouse.
        if (known == null || known with { LastSeen = peer.LastSeen } != peer) PeersChanged?.Invoke();
    }

    void StartMulticast()
    {
        if (IPAddress.IsLoopback(BindAddress)) return;
        try
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            try { s.Bind(new IPEndPoint(IPAddress.Any, TransferProtocol.DefaultPort)); }
            catch (SocketException) { s.Dispose(); throw; }
            JoinGroups(s);
            _multicast = s;
            _ = Task.Run(() => ListenAsync(s, _stopToken));
        }
        catch (SocketException ex) { AppLog.Warn("Multicast discovery unavailable: " + ex.Message); }
    }

    /// <summary>Joins the discovery group on every LAN adapter; joining twice fails harmlessly.</summary>
    static void JoinGroups(Socket s)
    {
        foreach (var local in PhoneSession.LanAddresses())
            try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(TransferProtocol.MulticastGroup, local)); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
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
            catch (SocketException)
            {
                try { await Task.Delay(250, ct); } catch (OperationCanceledException) { return; } // the adapter is changing
                continue;
            }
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
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException) { }
        if (!Disposed) await SendMulticastAsync(Me() with { Announce = false });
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

    /// <summary>Asks one address whether a LocalSend device answers there, and adds it to the list.</summary>
    public async Task<bool> ProbeAsync(IPAddress target, CancellationToken ct = default, int port = TransferProtocol.DefaultPort, int timeoutMs = 1500)
    {
        if (Disposed || !TransferProtocol.Trusted(target)) return false;
        foreach (var protocol in new[] { "https", "http" })
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopToken);
            t.CancelAfter(timeoutMs);
            try
            {
                using var r = await _http.PostAsJsonAsync($"{protocol}://{target}:{port}{TransferProtocol.Api}/register", Me(), TransferProtocol.Json, t.Token);
                if (!r.IsSuccessStatusCode) continue;
                var info = await r.Content.ReadFromJsonAsync<DeviceInfo>(TransferProtocol.Json, t.Token);
                if (info == null || string.IsNullOrEmpty(info.Fingerprint) || info.Fingerprint == Fingerprint) return false;
                AddPeer(info, target, port, protocol);
                return true;
            }
            // Nobody at that address, or the port is closed: plain HTTP would not get further either.
            catch (OperationCanceledException) { return false; }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException) { return false; }
            catch (ObjectDisposedException) { return false; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException or IOException) { }
        }
        return false;
    }

    async Task AnnounceAsync(CancellationToken ct)
    {
        foreach (var delay in new[] { 0, 600, 2500 })
        {
            try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { return; }
            await SendMulticastAsync(Me(announce: true));
        }
    }

    /// <summary>Asks everyone on the network to answer again; devices that no longer answer leave the list.</summary>
    public void Refresh()
    {
        if (Disposed) return;
        _ = Task.Run(() => AnnounceAsync(_stopToken));
        _ = Task.Run(RecheckAsync);
    }

    async Task RecheckAsync()
    {
        var known = _peers.Values.ToList();
        // With a phone hotspot the phone is the gateway, and hotspots often drop multicast.
        var gateways = IPAddress.IsLoopback(BindAddress) ? [] : PhoneSession.Gateways().Where(g => known.All(k => !k.Address.Equals(g))).Select(g => ProbeAsync(g, _stopToken, timeoutMs: 3000));
        var checks = known.Select(async p =>
        {
            // Phones doze: one missed answer is not enough to drop a device.
            if (await ProbeAsync(p.Address, _stopToken, p.Port, 3000) || await ProbeAsync(p.Address, _stopToken, p.Port, 3000)) return;
            if (!Disposed && _peers.TryGetValue(p.Fingerprint, out var now) && now.LastSeen <= p.LastSeen && _peers.TryRemove(p.Fingerprint, out _)) PeersChanged?.Invoke();
        });
        await Task.WhenAll(checks.Concat<Task>(gateways));
    }

    async Task SweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
            Receiver.ExpireStalled(DateTime.UtcNow);
            await SendMulticastAsync(Me(announce: true)); // Wi-Fi drops multicast packets now and then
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
        if (Disposed || targets.Count == 0) return;
        int done = 0;
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 48, CancellationToken = ct }, async (target, token) =>
        {
            await ProbeAsync(target, token);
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
            case 400: case 413: End(session, TransferState.Failed, peer.Alias + " این فهرست فایل را نپذیرفت؛ تعداد کمتری بفرستید"); return;
            case 401: throw new PinRequiredException();
            case 403: End(session, TransferState.Declined, peer.Alias + " درخواست را رد کرد"); return;
            case 409: End(session, TransferState.Failed, peer.Alias + " مشغول انتقال دیگری است"); return;
            case 507: End(session, TransferState.Failed, "روی " + peer.Alias + " فضای کافی نیست"); return;
            case 429: End(session, TransferState.Failed, "درخواست‌ها زیاد بود؛ کمی بعد دوباره امتحان کنید"); return;
        }
        if (!prepare.IsSuccessStatusCode) { End(session, TransferState.Failed, $"گیرنده خطا داد ({(int)prepare.StatusCode})"); return; }
        var answer = await prepare.Content.ReadFromJsonAsync<PrepareUploadResponse>(TransferProtocol.Json, ct)
                     ?? throw new HttpRequestException("empty answer");
        session.Message = null;
        session.Start();
        int skipped = 0;
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var item = session.Items[i];
                // The receiver unticked this file.
                if (!answer.Files.TryGetValue(item.Id, out var token)) { item.Done = item.Size; item.State = TransferState.Done; skipped++; continue; }
                item.State = TransferState.Running;
                var upload = $"{peer.BaseUrl}{TransferProtocol.Api}/upload?sessionId={Uri.EscapeDataString(answer.SessionId)}&fileId={Uri.EscapeDataString(item.Id)}&token={Uri.EscapeDataString(token)}";
                int status = await UploadAsync(http, upload, entries[i].Path, files[item.Id].Size, item, session, ct);
                item.State = status is >= 200 and < 300 ? TransferState.Done : TransferState.Failed;
                if (item.State == TransferState.Failed) item.Done = 0;
                if (status is 403 or 409)
                {
                    End(session, TransferState.Cancelled, "گیرنده انتقال را متوقف کرد"); return;
                }
            }
            int failed = session.Items.Count(i => i.State == TransferState.Failed);
            // The receiver keeps waiting for files that will never come unless it is told.
            if (failed > 0) await CancelRemoteAsync(http, peer, answer.SessionId);
            if (failed > 0) End(session, TransferState.Failed, $"{TransferProtocol.Fa(failed)} فایل از {TransferProtocol.Fa(entries.Count)} فایل ارسال نشد");
            else if (skipped == entries.Count) End(session, TransferState.Declined, peer.Alias + " هیچ فایلی را انتخاب نکرد");
            else End(session, TransferState.Done, skipped == 0 ? "همهٔ فایل‌ها ارسال شد" : $"ارسال شد؛ گیرنده {TransferProtocol.Fa(skipped)} فایل را نخواست");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            End(session, TransferState.Cancelled, "ارسال لغو شد");
            await CancelRemoteAsync(http, peer, answer.SessionId);
        }
        catch (HttpRequestException)
        {
            await CancelRemoteAsync(http, peer, answer.SessionId);
            throw;
        }
    }

    static async Task CancelRemoteAsync(HttpClient http, Peer peer, string sessionId)
    {
        try
        {
            using var t = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var _ = await http.PostAsync($"{peer.BaseUrl}{TransferProtocol.Api}/cancel?sessionId={Uri.EscapeDataString(sessionId)}", null, t.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
    }

    /// <summary>This file did not arrive, the others may: it cannot be read here, or the receiver will not take it again.</summary>
    const int FileProblem = -1;
    const int Attempts = 3;
    /// <summary>A phone that is connected but takes nothing for this long is treated as gone.</summary>
    internal static TimeSpan SendStall { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Uploads one file and returns the HTTP status, or <see cref="FileProblem"/> when only this file is lost
    /// (the others still go). A dropped Wi-Fi connection gets two more tries.
    /// </summary>
    static async Task<int> UploadAsync(HttpClient http, string url, string path, long size, TransferItem item, TransferSession session, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17, true);
                if (stream.Length != size) { stream.Dispose(); throw new IOException("the file changed after it was offered"); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Skipped {Path.GetFileName(path)}: {ex.Message}");
                return FileProblem;
            }
            await using (stream)
            {
                using var content = new ProgressContent(stream, item, session);
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                session.LastActivity = DateTime.UtcNow;
                using var watch = new Timer(_ =>
                {
                    try { if (DateTime.UtcNow - session.LastActivity > SendStall) stall.Cancel(); } catch (ObjectDisposedException) { }
                }, null, 1000, 1000);
                try
                {
                    using var r = await http.PostAsync(url, content, stall.Token);
                    int status = (int)r.StatusCode;
                    // After a retry these only mean that the first try is still being cleaned up over there, or that
                    // the receiver accepts each file once.
                    if (attempt == 0 || status is not (403 or 409)) return status;
                    if (attempt == Attempts - 1) return FileProblem;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    item.Done = 0;
                    if (attempt == Attempts - 1) throw ex as HttpRequestException ?? new HttpRequestException("no progress", new TimeoutException());
                    AppLog.Warn("Upload interrupted, trying again: " + Describe(ex));
                }
            }
            await Task.Delay(1000 << attempt, ct);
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
                KeepAwake.Touch();
            }
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override bool TryComputeLength(out long length) { length = source.Length; return true; }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Receiver.CancelActive();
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
