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
