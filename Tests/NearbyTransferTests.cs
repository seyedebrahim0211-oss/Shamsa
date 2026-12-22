using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Xunit;

namespace Shamsa.Tests;

public class NearbyTransferTests
{
    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData("../../evil.txt", "evil.txt")]
    [InlineData("..\\..\\CON.txt", "_CON.txt")]
    [InlineData("album/2024/a.jpg", "album\\2024\\a.jpg")]
    public void NamesStayInsideTheTarget(string sent, string expected) => Assert.Equal(expected, TransferProtocol.SafeRelativePath(sent));

    [Fact]
    public void EmptyNamesAreRejected() => Assert.Null(TransferProtocol.SafeRelativePath("/../.."));

    [Fact]
    public void VirtualAdaptersAreSkipped()
    {
        Assert.True(PhoneSession.IsVirtual("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter"));
        Assert.False(PhoneSession.IsVirtual("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz"));
    }

    [Fact]
    public void ScanIsCappedToTheLocalSlash24() =>
        Assert.Equal(253, PhoneSession.Hosts(IPAddress.Parse("192.168.1.20"), IPAddress.Parse("255.255.0.0")).Count());

    /// <summary>A stand-in for LocalSend on a phone: refuses every sender that has no TLS client certificate.</summary>
    private static async Task<(Microsoft.AspNetCore.Builder.WebApplication App, Peer Peer, List<byte[]> Received)> StartPhoneAsync(int port, string? fingerprint = null)
    {
        var cert = TransferNode.Identity.Create();
        var received = new List<byte[]>();
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.ConfigureKestrel(builder.WebHost, k =>
            k.Listen(IPAddress.Loopback, port, o => Microsoft.AspNetCore.Hosting.ListenOptionsHttpsExtensions.UseHttps(o, new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions
            {
                ServerCertificate = cert,
                ClientCertificateMode = Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.RequireCertificate,
                ClientCertificateValidation = (_, _, _) => true
            })));
        var app = builder.Build();
        Microsoft.AspNetCore.Builder.RunExtensions.Run(app, async c =>
        {
            if (c.Request.Path.Value!.EndsWith("/prepare-upload"))
            {
                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<PrepareUploadRequest>(c.Request.Body);
                await Microsoft.AspNetCore.Http.HttpResponseJsonExtensions.WriteAsJsonAsync(c.Response,
                    new PrepareUploadResponse { SessionId = "s", Files = body!.Files.Keys.ToDictionary(k => k, _ => "t") });
                return;
            }
            using var ms = new MemoryStream();
            await c.Request.Body.CopyToAsync(ms);
            lock (received) received.Add(ms.ToArray());
        });
        await app.StartAsync();
        fingerprint ??= Convert.ToHexString(SHA256.HashData(cert.RawData));
        return (app, new Peer(fingerprint, "Phone", null, "mobile", IPAddress.Loopback, port, "https"), received);
    }

    private static async Task<TransferSession> SendOneAsync(Peer peer, string file, Action<TransferSession>? before = null)
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var node = new TransferNode(0, 0, TransferNode.Identity.Create());
        var session = new TransferSession { Incoming = false, PeerAlias = "Phone", Items = [new TransferItem { Id = "f0", Name = "a.bin", Size = File.Exists(file) ? new FileInfo(file).Length : 1, Path = file }] };
        before?.Invoke(session);
        await node.SendAsync(peer, session, [(file, "a.bin")]);
        return session;
    }

    [Fact]
    public async Task SendingWorksWithPhonesThatRequireAClientCertificate()
    {
        var (app, peer, received) = await StartPhoneAsync(47531);
        await using var _ = app;
        var file = Path.GetTempFileName();
        try
        {
            var data = RandomNumberGenerator.GetBytes(300_000);
            await File.WriteAllBytesAsync(file, data);
            var session = await SendOneAsync(peer, file);
            Assert.True(session.State == TransferState.Done, session.Message);
            Assert.Equal(data, Assert.Single(received));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task NothingIsSentToADeviceWithAnotherIdentity()
    {
        var (app, peer, received) = await StartPhoneAsync(47532, new string('a', 64));
        await using var _ = app;
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "secret");
            var session = await SendOneAsync(peer, file);
            Assert.Equal(TransferState.Failed, session.State);
            Assert.Contains("هویت", session.Message);
            Assert.Empty(received);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ClosedPhoneAppAndMissingFileAndCancelAreExplained()
    {
        var file = Path.GetTempFileName();
        try
        {
            var closed = new Peer(new string('b', 64), "Phone", null, "mobile", IPAddress.Loopback, 47533, "https");
            var refused = await SendOneAsync(closed, file);
            Assert.Equal(TransferState.Failed, refused.State);
            Assert.Contains("باز نیست", refused.Message);
            var missing = await SendOneAsync(closed, file + ".gone");
            Assert.Contains("سر جایش نیست", missing.Message);
            var cancelled = await SendOneAsync(closed, file, s => s.Cancel.Cancel());
            Assert.Equal(TransferState.Cancelled, cancelled.State);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void SavedIdentityKeepsItsFingerprintAndPrivateKey()
    {
        var pfx = TransferNode.Identity.CreatePfx();
        using var a = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(pfx, null);
        using var b = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(pfx, null);
        Assert.True(a.HasPrivateKey);
        Assert.Equal(a.RawData, b.RawData);
    }

    [Fact]
    public void ShortCodeMatchesTheAndroidApp() => Assert.Equal("AB12-CD34", TransferProtocol.ShortCode("ab12cd34ffff"));

    /// <summary>
    /// Both directions with the real Android app in an emulator whose console forwards NEGAR_PHONE_PORT to 53317:
    /// accept on the phone, then choose this PC there and send something back within the time limit.
    /// </summary>
    [Fact]
    public async Task RealAndroidAppRoundTrip()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("NEGAR_PHONE_PORT"), out int port)) return;
        string dir = Environment.GetEnvironmentVariable("NEGAR_PHONE_DIR")!, file = Path.Combine(dir, "from-pc.jpg");
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var node = new TransferNode(TransferProtocol.DefaultPort, TransferProtocol.DefaultPort + 1, TransferNode.Identity.Create());
        await node.StartAsync();
        var received = new TaskCompletionSource();
        node.Receiver.Approve = (_, _) => { received.TrySetResult(); return Task.FromResult<string?>(Path.Combine(dir, "inbox")); };
        File.WriteAllText(Path.Combine(dir, "pc-code.txt"), TransferProtocol.ShortCode(node.Fingerprint));

        byte[]? raw = null;
        using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, c, _, _) => { raw = c!.GetRawCertData(); return true; } } });
        var info = await http.GetFromJsonAsync<DeviceInfo>($"https://127.0.0.1:{port}/api/localsend/v2/info");
        Assert.True(TransferNode.MatchesFingerprint(raw!, info!.Fingerprint));
        var session = new TransferSession { Incoming = false, PeerAlias = info.Alias, Items = [new TransferItem { Id = "f0", Name = "from-pc.jpg", Size = new FileInfo(file).Length, Path = file }] };
        await node.SendAsync(new Peer(info.Fingerprint, info.Alias, null, "mobile", IPAddress.Loopback, port, "https"), session, [(file, "from-pc.jpg")]);
        File.WriteAllText(Path.Combine(dir, "sent.txt"), session.State + " " + session.Message);
        Assert.True(session.State == TransferState.Done, session.Message);

        await received.Task.WaitAsync(TimeSpan.FromMinutes(2));
        TransferSession? incoming = null;
        for (int i = 0; i < 300 && (incoming = node.Receiver.Active)?.State is not (TransferState.Done or TransferState.Failed or TransferState.Cancelled); i++) await Task.Delay(100);
        Assert.True(incoming?.State == TransferState.Done, incoming?.Message);
    }

    [Fact]
    public async Task LocalSendClientCanUploadAfterApproval()
    {
        var dir = Path.Combine(Path.GetTempPath(), "negar-transfer-" + Guid.NewGuid().ToString("N")[..8]);
        // Certificate passed in, so nothing is written to the shared data folder.
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var node = new TransferNode(47517, 47518, TransferNode.Identity.Create());
        await node.StartAsync();
        node.Receiver.Approve = (_, _) => Task.FromResult<string?>(Path.Combine(dir, "inbox"));
        using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
        var api = "https://127.0.0.1:47517/api/localsend/v2";
        var data = RandomNumberGenerator.GetBytes(50_000);
        var phone = new DeviceInfo { Alias = "Phone", DeviceType = "mobile", Fingerprint = "fp", Port = 53317, Protocol = "https" };
        var prep = await http.PostAsJsonAsync(api + "/prepare-upload", new PrepareUploadRequest
        {
            Info = phone,
            Files = new() { ["a"] = new FileDto { Id = "a", FileName = "a.bin", Size = data.Length, Sha256 = Convert.ToHexString(SHA256.HashData(data)) } }
        });
        var answer = await prep.Content.ReadFromJsonAsync<PrepareUploadResponse>();
        Assert.NotNull(answer);
        var bad = await http.PostAsync($"{api}/upload?sessionId={answer!.SessionId}&fileId=a&token=nope", new ByteArrayContent(data));
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
        var ok = await http.PostAsync($"{api}/upload?sessionId={answer.SessionId}&fileId=a&token={answer.Files["a"]}", new ByteArrayContent(data));
        Assert.True(ok.IsSuccessStatusCode);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, "inbox", "a.bin")));
        Assert.Equal(TransferState.Done, node.Receiver.Active?.State);
    }
}
