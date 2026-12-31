using System.IO;
using Shamsa.Services;
using Xunit;

namespace Shamsa.Tests;

[Collection("MediaSettings")]
public class PhotoRestoreTests
{
    [Fact]
    public void PhotoMenuSeparatesTransferAndPresetsAndKeepsRotation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.JPG");
        File.WriteAllBytes(path, []);
        try
        {
            string[] files = [path];
            var items = DonutMenuCatalog.Primary(files).Items;
            Assert.Contains(items, i => i.Action == "restore");
            Assert.Contains(items, i => i.Action == "phone" && !i.IsSubmenu);
            Assert.Contains(items, i => i.Submenu == "share");
            Assert.Contains(DonutMenuCatalog.Submenu("crop", files)!.Items, i => i.Action == "rotate");
            Assert.Contains(DonutMenuCatalog.Tools(files).Items, i => i.Action == "zip");
            Assert.InRange(items.Count, 1, DonutMenuCatalog.MaxSlices);
            Assert.False(RePixel.Supports(path + ".gif"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ModesUseSeparateArgumentsAndOriginalSizeForScans()
    {
        string file = Path.GetFullPath("عکس قدیمی ۱.png");
        foreach (var mode in Enum.GetValues<PhotoMode>())
        {
            var args = RePixel.Arguments(mode, 4, 75, file);
            Assert.Equal(file, args[^1]);
            Assert.Contains("-negarkhaneh", args);
            Assert.Equal(mode is PhotoMode.Dust or PhotoMode.Color, args.Contains("only"));
            Assert.Equal(mode is PhotoMode.Faces, args.Contains("--faces"));
            Assert.Equal(mode is PhotoMode.Detail, args.Contains("fine-detail"));
            Assert.Equal(mode is PhotoMode.Color, args.Contains("--colorize"));
            Assert.Equal(mode is PhotoMode.Dust, args.Contains("--dust"));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => RePixel.Arguments(PhotoMode.Enlarge, 8, 75, file));
    }
}

public class StudioModelTests
{
    [Fact]
    public void StudioWindowsConstructWithoutInternet()
    {
        DesktopThemeAndClockTests.RunSta(()=>{
            var studio=new Shamsa.Views.PhotoStudio([]);
            var restore=new Shamsa.Views.PhotoRestoreWindow(["test.png"]);
            var center=new Shamsa.Views.ModelCenter("qwen3-vl:4b");
            studio.Close();restore.Close();center.Close();
        });
    }

    [Fact]
    public void ColorAndDustHaveOnePinnedPackage()
    {
        Assert.Equal(RePixel.Models(PhotoMode.Color),RePixel.Models(PhotoMode.Dust));
        Assert.Equal(2628514926L,ModelTransfer.Parts("dust").Sum(x=>x.Size));
        using var data=System.Text.Json.JsonDocument.Parse("""{"dust":{"status":"ready","devices":"GPU"},"models":{"fine_detail":{"status":"unavailable","reason":"no model"}}}""");
        Assert.True(Shamsa.Views.ModelCenter.ReadState(data.RootElement,"dust").Ready);
        Assert.False(Shamsa.Views.ModelCenter.ReadState(data.RootElement,"fine-detail").Ready);
    }
    sealed class DownloadStub(bool range):System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req,CancellationToken token)
        {
            Assert.Equal(2L,req.Headers.Range!.Ranges.Single().From);
            var result=new System.Net.Http.HttpResponseMessage(range?System.Net.HttpStatusCode.PartialContent:System.Net.HttpStatusCode.OK);
            result.Content=new System.Net.Http.ByteArrayContent(range?[3,4]:[1,2,3,4]);
            if(range)result.Content.Headers.ContentRange=new(2,3,4);
            return Task.FromResult(result);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumesOrRestartsAndChecksHash(bool range)
    {
        string path=Path.GetTempFileName();
        try{
            byte[] expected=[1,2,3,4];
            var hash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(expected));
            using var client=new System.Net.Http.HttpClient(new DownloadStub(range));
            await File.WriteAllBytesAsync(path,[1,2]);
            await ModelTransfer.Fetch(client,new("https://example.org/model",4,hash),path,_=>{},default);
            Assert.Equal(expected,await File.ReadAllBytesAsync(path));
            await File.WriteAllBytesAsync(path,[4,3,2,1]);
            await Assert.ThrowsAsync<InvalidDataException>(()=>ModelTransfer.Fetch(client,new("https://example.org/model",4,hash),path,_=>{},default));
            Assert.Equal(0,new FileInfo(path).Length);
        }finally{File.Delete(path);}
    }
}
