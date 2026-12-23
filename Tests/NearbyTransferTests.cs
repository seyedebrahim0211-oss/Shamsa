using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Xunit;

namespace Shamsa.Tests;

[Collection("Hub UI")] // shares the data folder and the network service with other tests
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
        // The PC's own hotspot: phones really are on that one.
        Assert.False(PhoneSession.IsVirtual("Local Area Connection* 12", "Microsoft Wi-Fi Direct Virtual Adapter #2"));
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
            if (c.Request.Path.Value!.EndsWith("/cancel")) return;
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

    [Fact]
    public async Task LooseFilesAreSortedAndASentFolderStaysWhole()
    {
        var dir = Path.Combine(Path.GetTempPath(), "negar-transfer-" + Guid.NewGuid().ToString("N")[..8]);
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var node = new TransferNode(47571, 47572, TransferNode.Identity.Create());
        await node.StartAsync();
        node.Receiver.Approve = (_, _) => Task.FromResult<string?>(dir);
        node.Receiver.SubfolderFor = name => SmartOrganizerService.CategoryFolders[FileKinds.FromExtension(Path.GetExtension(name))];
        using var http = Client();
        const string api = "https://127.0.0.1:47571/api/localsend/v2";
        string[] names = ["عکس.jpg", "b.mp4", "سفر/c.jpg"];
        var prep = await http.PostAsJsonAsync(api + "/prepare-upload", new PrepareUploadRequest
        {
            Info = new DeviceInfo { Alias = "Phone", DeviceType = "mobile", Fingerprint = "fp", Port = 1, Protocol = "https" },
            Files = names.Select((n, i) => new FileDto { Id = "f" + i, FileName = n, Size = 3 }).ToDictionary(f => f.Id)
        });
        var answer = (await prep.Content.ReadFromJsonAsync<PrepareUploadResponse>())!;
        foreach (var (id, token) in answer.Files)
            Assert.True((await http.PostAsync($"{api}/upload?sessionId={answer.SessionId}&fileId={id}&token={token}", new ByteArrayContent([1, 2, 3]))).IsSuccessStatusCode);
        Assert.Equal(new[] { @"Images\عکس.jpg", @"Videos\b.mp4", @"سفر\c.jpg" }.Order(),
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Order());
        Directory.Delete(dir, true);
    }

    // ---- who is sending

    private static HttpClient Client(System.Security.Cryptography.X509Certificates.X509Certificate2? own = null) => new(new SocketsHttpHandler
    {
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true, LocalCertificateSelectionCallback = (_, _, _, _, _) => own! }
    });

    private static PrepareUploadRequest Offer(string fingerprint, int size = 3, string name = "a.bin", int port = 1) => new()
    {
        Info = new DeviceInfo { Alias = "Phone", DeviceType = "mobile", Fingerprint = fingerprint, Port = port, Protocol = "https" },
        Files = new() { ["a"] = new FileDto { Id = "a", FileName = name, Size = size } }
    };

    private static string PrintOf(System.Security.Cryptography.X509Certificates.X509Certificate2 c) => Convert.ToHexString(SHA256.HashData(c.RawData)).ToLowerInvariant();

    [Fact]
    public Task OnlyTheCertificateMakesADeviceTrusted() => WithHubAsync(async () =>
    {
        TransferSettings.Reload();
        try
        {
            using var phone = TransferNode.Identity.Create();
            using var thief = TransferNode.Identity.Create();
            await using var node = new TransferNode(47551, 47552, TransferNode.Identity.Create());
            await node.StartAsync();
            string inbox = Path.Combine(AppPaths.DataDir, "inbox");
            var asked = new List<IncomingRequest>();
            node.Receiver.Approve = (r, _) => { asked.Add(r); return Task.FromResult(TransferSettings.IsTrusted(r.Verified) ? inbox : null); };
            const string url = "https://127.0.0.1:47551/api/localsend/v2/prepare-upload";
            async Task<HttpStatusCode> Send(System.Security.Cryptography.X509Certificates.X509Certificate2? own, string claims)
            {
                using var http = Client(own);
                using var r = await http.PostAsJsonAsync(url, Offer(claims));
                node.Receiver.CancelActive();
                return r.StatusCode;
            }

            Assert.Equal(HttpStatusCode.Forbidden, await Send(phone, PrintOf(phone)));
            Assert.Equal(PrintOf(phone), asked[^1].Verified);
            TransferSettings.Trust(PrintOf(phone), "Phone");
            TransferSettings.Reload(); // it is in the file, not only in memory
            Assert.Equal(HttpStatusCode.OK, await Send(phone, PrintOf(phone)));

            // The name and number of the trusted phone, but not its certificate.
            Assert.Equal(HttpStatusCode.Forbidden, await Send(thief, PrintOf(phone)));
            Assert.Null(asked[^1].Verified);
            Assert.Equal(HttpStatusCode.Forbidden, await Send(null, PrintOf(phone)));
            Assert.Null(asked[^1].Verified);

            // With a PIN set, the trusted phone needs none and everybody else does.
            TransferSettings.Update(t => t.ReceivePin = "1234");
            Assert.Equal(HttpStatusCode.OK, await Send(phone, PrintOf(phone)));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send(thief, PrintOf(thief)));
            TransferSettings.Forget(PrintOf(phone));
            Assert.Equal(HttpStatusCode.Unauthorized, await Send(phone, PrintOf(phone)));
        }
        finally { TransferSettings.Reload(); }
    });

    [Fact]
    public async Task AnOlderAppProvesItselfAtItsOwnAddress()
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var phone = new TransferNode(47553, 47554, TransferNode.Identity.Create());
        await phone.StartAsync();
        await using var pc = new TransferNode(47555, 47556, TransferNode.Identity.Create());
        await pc.StartAsync();
        string? verified = "none";
        pc.Receiver.Approve = (r, _) => { verified = r.Verified; return Task.FromResult<string?>(null); };
        using var http = Client();
        using var a = await http.PostAsJsonAsync("https://127.0.0.1:47555/api/localsend/v2/prepare-upload", Offer(phone.Fingerprint, port: 47553));
        Assert.Equal(phone.Fingerprint, verified);
        using var b = await http.PostAsJsonAsync("https://127.0.0.1:47555/api/localsend/v2/prepare-upload", Offer(new string('c', 64), port: 47553));
        Assert.Null(verified);
    }

    // ---- receiving when things go wrong

    [Fact]
    public async Task ASecondDeviceDoesNotReplaceTheQuestionAndASenderCanTakeItBack()
    {
        var answer = new TaskCompletionSource<string?>();
        var receiver = new ReceiveCoordinator { Approve = (_, ct) => answer.Task.WaitAsync(ct) };
        IPAddress first = IPAddress.Parse("192.168.1.5"), second = IPAddress.Parse("192.168.1.6");
        var asking = receiver.PrepareAsync(Offer("x"), first, false, default);
        Assert.Equal(409, (await receiver.PrepareAsync(Offer("y"), second, false, default)).Status);
        Assert.False(asking.IsCompleted);
        Assert.False(receiver.Cancel(null, second));
        Assert.True(receiver.Cancel(null, first));
        Assert.Equal(403, (await asking).Status);
        Assert.Null(receiver.Active);

        // The same phone asks again after its connection dropped: the new question replaces the old one.
        var old = receiver.PrepareAsync(Offer("x"), first, false, default);
        var again = receiver.PrepareAsync(Offer("x"), first, false, default);
        Assert.Equal(403, (await old).Status);
        Assert.False(again.IsCompleted);
        answer.SetResult(null);
        await again;
    }

    private sealed class HangingStream(byte[] start) : MemoryStream(start)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = await base.ReadAsync(buffer, ct);
            if (n == 0) await Task.Delay(Timeout.Infinite, ct); // the phone left the Wi-Fi without saying goodbye
            return n;
        }
    }

    [Fact]
    public async Task ABrokenUploadCanBeSentAgain()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var receiver = new ReceiveCoordinator { Approve = (_, _) => Task.FromResult<string?>(dir) };
            Assert.Equal(200, (await receiver.PrepareAsync(Offer("x", 4), IPAddress.Loopback, false, default)).Status);
            var s = receiver.Active!;
            var token = s.Items[0].Token;
            var dead = receiver.ReceiveAsync(s.Id, "a", token, 4, new HangingStream([1, 2]), IPAddress.Loopback, default);
            for (int i = 0; i < 50 && s.Items[0].Done < 2; i++) await Task.Delay(20);
            Assert.Equal(200, await receiver.ReceiveAsync(s.Id, "a", token, 4, new MemoryStream([1, 2, 3, 4]), IPAddress.Loopback, default));
            Assert.Equal(500, await dead);
            Assert.Equal(TransferState.Done, s.State);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(Path.Combine(dir, "a.bin")));
            Assert.Single(Directory.GetFiles(dir)); // no leftovers
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task AnUnavailableFolderEndsTheRequestAndTheNextOneWorks()
    {
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, "file");
        try
        {
            await File.WriteAllTextAsync(file, "");
            string target = Path.Combine(file, "sub"); // below a file: can never be created
            var receiver = new ReceiveCoordinator { Approve = (_, _) => Task.FromResult<string?>(target) };
            Assert.Equal(500, (await receiver.PrepareAsync(Offer("x"), IPAddress.Loopback, false, default)).Status);
            target = dir;
            Assert.Equal(200, (await receiver.PrepareAsync(Offer("x"), IPAddress.Loopback, false, default)).Status);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task APhoneThatStopsTakingDataIsGivenUp()
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        var normal = TransferNode.SendStall;
        TransferNode.SendStall = TimeSpan.FromSeconds(1);
        string dir = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(dir, "a.bin");
        await using var phone = new TransferNode(47557, 47558, TransferNode.Identity.Create());
        try
        {
            await File.WriteAllBytesAsync(file, new byte[2_000_000]);
            var cert = TransferNode.Identity.Create();
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
            Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.ConfigureKestrel(builder.WebHost, k =>
                k.Listen(IPAddress.Loopback, 47559, o => Microsoft.AspNetCore.Hosting.ListenOptionsHttpsExtensions.UseHttps(o, cert)));
            await using var app = builder.Build();
            int uploads = 0;
            Microsoft.AspNetCore.Builder.RunExtensions.Run(app, async c =>
            {
                if (c.Request.Path.Value!.EndsWith("/prepare-upload"))
                    await Microsoft.AspNetCore.Http.HttpResponseJsonExtensions.WriteAsJsonAsync(c.Response, new PrepareUploadResponse { SessionId = "s", Files = new() { ["f0"] = "t" } });
                else if (c.Request.Path.Value!.EndsWith("/upload")) { Interlocked.Increment(ref uploads); await Task.Delay(Timeout.Infinite, c.RequestAborted); }
            });
            await app.StartAsync();
            var session = await SendOneAsync(new Peer(PrintOf(cert), "Phone", null, "mobile", IPAddress.Loopback, 47559, "https"), file).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(TransferState.Failed, session.State);
            Assert.Equal(3, uploads);
            Assert.Contains("پاسخ نداد", session.Message);
        }
        finally { TransferNode.SendStall = normal; Directory.Delete(dir, true); }
    }

    // ---- the page in the phone's browser

    [Fact]
    public async Task PageLinksFollowTheFileAndEverythingComesAsOneZip()
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        string dir = Directory.CreateTempSubdirectory().FullName, a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "ب.txt"), sub = Path.Combine(dir, "x", "a.txt");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "x"));
            await File.WriteAllTextAsync(a, "first"); await File.WriteAllTextAsync(b, "second"); await File.WriteAllTextAsync(sub, "third");
            await using var node = new TransferNode(47561, 47562, TransferNode.Identity.Create());
            await node.StartAsync();
            node.WebFiles = [a, b, sub];
            using var http = new HttpClient();
            string root = node.WebLink(IPAddress.Loopback)!, page = await http.GetStringAsync(root);
            Assert.DoesNotContain("{{", page);
            string link = System.Text.RegularExpressions.Regex.Matches(page, "href='(f/[0-9A-F]+)'")[1].Groups[1].Value;
            Assert.Equal("second", await http.GetStringAsync(root + link));

            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await http.GetByteArrayAsync(root + "all.zip"))))
            {
                Assert.Equal(new[] { "a.txt", "ب.txt", "a (2).txt" }, zip.Entries.Select(e => e.FullName));
                using var text = new StreamReader(zip.Entries[2].Open());
                Assert.Equal("third", text.ReadToEnd());
            }

            node.WebFiles = [b]; // the page on the phone is a little behind
            Assert.Equal("second", await http.GetStringAsync(root + link));
            using var gone = await http.GetAsync(root + "f/" + PhoneSession.FileKey(a));
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- the service behind the window

    private static async Task WithHubAsync(Func<Task> test)
    {
        string temp = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
        var factory = TransferHub.Factory;
        AppPaths.DataDir = temp;
        TransferNode.BindAddress = IPAddress.Loopback;
        TransferHub.Factory = async () =>
        {
            var node = new TransferNode(47541, 47542, TransferNode.Identity.Create());
            await node.StartAsync();
            return node;
        };
        try { await test(); }
        finally { await TransferHub.StopAsync(); TransferHub.Factory = factory; AppPaths.DataDir = original; Directory.Delete(temp, true); }
    }

    /// <summary>Closing and reopening the window used to hand out the stopped service, so no phone was ever found again.</summary>
    [Fact]
    public Task ReopeningTheWindowStartsAWorkingServiceAgain() => WithHubAsync(async () =>
    {
        // Finishes synchronously, which is what made the old code keep the finished start for ever.
        var first = new TransferNode(47543, 47544, TransferNode.Identity.Create());
        await first.StartAsync();
        var normal = TransferHub.Factory;
        TransferHub.Factory = () => Task.FromResult(first);
        Assert.Same(first, await TransferHub.AcquireAsync());
        TransferHub.Factory = normal;
        TransferHub.Release();
        for (int i = 0; i < 100 && !first.Disposed; i++) await Task.Delay(50);
        Assert.True(first.Disposed);

        for (int round = 0; round < 3; round++)
        {
            var node = await TransferHub.AcquireAsync();
            Assert.NotSame(first, node);
            Assert.False(node.Disposed);
            using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
            Assert.NotNull(await http.GetFromJsonAsync<DeviceInfo>("https://127.0.0.1:47541/api/localsend/v2/info"));
            TransferHub.Release();
        }
    });

    [Fact]
    public Task ClosingOneWindowWhileAnotherOpensKeepsTheServiceRunning() => WithHubAsync(async () =>
    {
        var a = await TransferHub.AcquireAsync();
        TransferHub.Release();
        var b = await TransferHub.AcquireAsync(); // right away, before the stop had a chance to run
        await Task.Delay(300);
        Assert.Same(b, TransferHub.Node);
        Assert.False(b.Disposed);
        TransferHub.Release();
        _ = a;
    });

    [Fact]
    public Task AFailedStartIsNotCountedAsAUser() => WithHubAsync(async () =>
    {
        var normal = TransferHub.Factory;
        TransferHub.Factory = () => Task.FromException<TransferNode>(new IOException("no network"));
        await Assert.ThrowsAsync<IOException>(TransferHub.AcquireAsync);
        TransferHub.Factory = normal;
        var node = await TransferHub.AcquireAsync();
        TransferHub.Release();
        for (int i = 0; i < 100 && !node.Disposed; i++) await Task.Delay(50);
        Assert.True(node.Disposed);
    });

    [Fact]
    public async Task AStoppedServiceIgnoresLateCalls()
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        var node = new TransferNode(47545, 47546, TransferNode.Identity.Create());
        await node.StartAsync();
        await node.DisposeAsync();
        await node.DisposeAsync();
        node.Refresh();
        await node.ScanAsync(null, default);
        Assert.False(await node.ProbeAsync(IPAddress.Loopback));
    }

    [Fact]
    public async Task ProbeFindsADeviceAndTheListIsOnlyRedrawnForNews()
    {
        TransferNode.BindAddress = IPAddress.Loopback;
        await using var phone = new TransferNode(47547, 47548, TransferNode.Identity.Create());
        await phone.StartAsync();
        await using var pc = new TransferNode(47549, 47550, TransferNode.Identity.Create());
        await pc.StartAsync();
        int redraws = 0;
        pc.PeersChanged += () => redraws++;
        Assert.True(await pc.ProbeAsync(IPAddress.Loopback, port: 47547));
        Assert.True(await pc.ProbeAsync(IPAddress.Loopback, port: 47547));
        Assert.Equal(phone.Fingerprint, Assert.Single(pc.Peers).Fingerprint);
        Assert.Equal(1, redraws);

        pc.Refresh(); // still there: must stay in the list
        await Task.Delay(500);
        Assert.Single(pc.Peers);
        await phone.DisposeAsync();
        pc.Refresh(); // gone: must leave the list
        for (int i = 0; i < 150 && pc.Peers.Count > 0; i++) await Task.Delay(100);
        Assert.Empty(pc.Peers);
    }

    [Fact]
    public async Task OneUnreadableFileDoesNotStopTheOthers()
    {
        var (app, peer, received) = await StartPhoneAsync(47534);
        await using var _ = app;
        string dir = Directory.CreateTempSubdirectory().FullName, locked = Path.Combine(dir, "locked.bin"), good = Path.Combine(dir, "good.bin");
        try
        {
            await File.WriteAllTextAsync(locked, "locked"); await File.WriteAllTextAsync(good, "good");
            TransferNode.BindAddress = IPAddress.Loopback;
            await using var node = new TransferNode(0, 0, TransferNode.Identity.Create());
            var session = new TransferSession
            {
                Incoming = false, PeerAlias = "Phone",
                Items = [new TransferItem { Id = "f0", Name = "locked.bin", Size = 6, Path = locked }, new TransferItem { Id = "f1", Name = "good.bin", Size = 4, Path = good }]
            };
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                await node.SendAsync(peer, session, [(locked, "locked.bin"), (good, "good.bin")]);
            Assert.Equal("good", System.Text.Encoding.UTF8.GetString(Assert.Single(received)));
            Assert.Equal(TransferState.Failed, session.Items[0].State);
            Assert.Equal(TransferState.Done, session.Items[1].State);
            Assert.Equal(TransferState.Failed, session.State);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ReceivedFilesKeepTheirDateAndALateCancelChangesNothing()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var receiver = new ReceiveCoordinator { Approve = (_, _) => Task.FromResult<string?>(dir) };
            var taken = new DateTime(2021, 5, 4, 10, 20, 30, DateTimeKind.Utc);
            async Task<TransferSession> Offer(string name)
            {
                var (status, answer) = await receiver.PrepareAsync(new PrepareUploadRequest
                {
                    Info = new DeviceInfo { Alias = "Phone" },
                    Files = new() { ["a"] = new FileDto { FileName = name, Size = 3, Metadata = new FileMetadata { Modified = taken.ToString("O") } } }
                }, IPAddress.Loopback, false, default);
                Assert.Equal(200, status);
                return receiver.Active!;
            }
            var s = await Offer("a.jpg");
            Assert.Equal(200, await receiver.ReceiveAsync(s.Id, "a", s.Items[0].Token, 3, new MemoryStream(new byte[3]), IPAddress.Loopback, default));
            Assert.Equal(taken, File.GetLastWriteTimeUtc(Path.Combine(dir, "a.jpg")));
            Assert.False(receiver.Cancel(s.Id, IPAddress.Loopback));
            Assert.Equal(TransferState.Done, s.State);

            // A sender that vanished must not block the next one for ever.
            var silent = await Offer("b.jpg");
            receiver.ExpireStalled(DateTime.UtcNow);
            Assert.False(silent.Finished);
            receiver.ExpireStalled(DateTime.UtcNow + ReceiveCoordinator.StallLimit + TimeSpan.FromSeconds(1));
            Assert.Equal(TransferState.Failed, silent.State);
            Assert.False((await Offer("c.jpg")).Finished);
        }
        finally { Directory.Delete(dir, true); }
    }
}
