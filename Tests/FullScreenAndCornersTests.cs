using System.IO;
using System.Windows;
using Shamsa.Desktop;
using Shamsa.Desktop.HotCorners;
using Xunit;

namespace Shamsa.Tests;

public class FullScreenAndCornersTests
{
    private static readonly Rect Mon = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(0, 0, "tl")]
    [InlineData(1919, 0, "tr")]
    [InlineData(0, 1079, "bl")]
    [InlineData(1919, 1079, "br")]
    [InlineData(2, 1, "tl")]
    [InlineData(960, 0, null)]
    [InlineData(0, 540, null)]
    [InlineData(960, 540, null)]
    public void CornerDetectionUsesOnlyTheCornerPixels(double x, double y, string? expected) =>
        Assert.Equal(expected, HotCornersModule.CornerAt(Mon, x, y));

    [Fact]
    public void CornerDetectionRespectsTheMonitorOrigin()
    {
        var left = new Rect(-1920, 0, 1920, 1080);
        Assert.Equal("tr", HotCornersModule.CornerAt(left, -1, 0));
        Assert.Null(HotCornersModule.CornerAt(left, 0, 0));
    }

    [Fact]
    public void OlderSettingsGetReservedBarsSmartHideAndBareIcons()
    {
        var s = new DesktopSettings { LayoutMigration = 0 };
        s.Dock.ReserveSpace = false; s.Dock.SmartHide = false; s.TopBar.SmartHide = false; s.Fences.BareIcons = false;
        s.Normalize();
        Assert.True(s.Dock.ReserveSpace);
        Assert.True(s.TopBar.ReserveSpace);
        Assert.True(s.Dock.SmartHide);
        Assert.True(s.TopBar.SmartHide);
        Assert.True(s.Fences.BareIcons);
        Assert.NotNull(s.HotCorners);
        // a user's later choice is kept
        s.Dock.SmartHide = false; s.Normalize();
        Assert.False(s.Dock.SmartHide);
    }

    [Fact]
    public void BackupsCopySettingsKeepTheNewestAndListNewestFirst()
    {
        string data = Path.Combine(Path.GetTempPath(), "negar-backup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            File.WriteAllText(Path.Combine(data, "desktop.json"), "{\"Enabled\":true}");
            File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
            for (int i = 0; i < SettingsBackups.Keep + 3; i++) { Assert.NotNull(SettingsBackups.Create("test " + i, data)); Thread.Sleep(5); }
            var list = SettingsBackups.List(data);
            Assert.Equal(SettingsBackups.Keep, list.Count);
            Assert.Equal("test " + (SettingsBackups.Keep + 2), list[0].Reason);
            Assert.True(File.Exists(Path.Combine(list[0].Folder, "desktop.json")));
            Assert.True(File.Exists(Path.Combine(list[0].Folder, "settings.json")));
            Assert.False(File.Exists(Path.Combine(list[0].Folder, "recorder.json")));
        }
        finally { try { Directory.Delete(data, true); } catch { } }
    }
}
