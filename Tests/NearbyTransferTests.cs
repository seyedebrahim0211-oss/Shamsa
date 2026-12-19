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
