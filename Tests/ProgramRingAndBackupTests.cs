using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shamsa.Desktop;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using Xunit;

namespace Shamsa.Tests;

[Collection("Hub UI")]
public class ProgramRingAndBackupTests
{
    [Fact]
    public void ShortcutsAreUnderstood()
    {
        Assert.Equal((ushort)'S', KeySender.Parse("Ctrl+Shift+S")!.Value.Key);
        Assert.Equal(new ushort[] { 0x11, 0x10 }, KeySender.Parse("ctrl + shift + s")!.Value.Hold);
        Assert.Equal((ushort)0x74, KeySender.Parse("F5")!.Value.Key);
        Assert.Equal((ushort)'F', KeySender.Parse("Ctrl+F")!.Value.Key);
        Assert.Equal((ushort)0xBB, KeySender.Parse("Alt+=")!.Value.Key);
        Assert.Equal((ushort)0x2E, KeySender.Parse("Shift+Delete")!.Value.Key);
        foreach (var bad in new[] { "", null, "Ctrl", "Ctrl+", "Ctrl+Ctrl+S", "S+Ctrl", "F25", "F0", "hello", "Ctrl+ش" }) Assert.Null(KeySender.Parse(bad));
        foreach (var ring in ProgramRings.Defaults())
        {
            Assert.InRange(ring.Items.Count, 4, QuickApps.PageSize);
            Assert.All(ring.Items, i => Assert.NotNull(KeySender.Parse(i.Target[KeySender.Prefix.Length..])));
        }
    }

    [Fact]
    public void AProgramGetsItsOwnRing()
    {
        var s = SettingsService.Current;
        var before = s.ProgramRings;
        try
        {
            s.ProgramRings = null;
            Assert.Equal("فتوشاپ", ProgramRings.For("Photoshop")!.Name);
            Assert.Null(ProgramRings.For("chrome")); // there, but switched off
            Assert.Null(ProgramRings.For("notepad"));
            Assert.Null(ProgramRings.For(null));
            Assert.Null(ProgramRings.ProcessOf(IntPtr.Zero));
            var item = new QuickApp { Name = "a", Target = "keys:B" };
            s.ProgramRings = ProgramRings.Clean(new[]
            {
                new ProgramRing { Process = " krita , gimp ", Items = { item, new QuickApp() } },
                new ProgramRing { Process = "", Items = { item } }, new ProgramRing { Process = "blender" }
            });
            Assert.Equal(2, s.ProgramRings.Count);
            Assert.Single(ProgramRings.For("GIMP")!.Items);
            Assert.Null(ProgramRings.For("blender")); // nothing in it: the user's own apps are more useful
        }
        finally { s.ProgramRings = before; }
    }

    [Fact]
    public async Task KeysAreNeverSentToAnotherWindow() => Assert.False(await KeySender.SendAsync("Ctrl+S", IntPtr.Zero));

    [Fact]
    public void PathsMoveToTheNewUser()
    {
        var node = JsonNode.Parse("""{"a":"C:\\Users\\ali\\Pictures\\x.png","b":["c:\\users\\ALI","C:\\Users\\alireza\\y",5,null],"c":{"d":"text"}}""")!;
        SettingsTransfer.Rebase(node, @"C:\Users\ali", @"D:\Home\sara");
        Assert.Equal(@"D:\Home\sara\Pictures\x.png", (string)node["a"]!);
        Assert.Equal(@"D:\Home\sara", (string)node["b"]![0]!);
        Assert.Equal(@"C:\Users\alireza\y", (string)node["b"]![1]!);
        Assert.Equal("text", (string)node["c"]!["d"]!);
    }

    [Fact]
    public void EverythingComesBackExceptWhatGuardsThisPc() => InTemp(dir =>
    {
        SettingsService.Update(s => { s.HoverDelayMs = 777; s.QuickApps = new() { new QuickApp { Name = "mine", Target = "ms-settings:x" } }; s.ProgramRings = new() { new ProgramRing { Process = "krita", Name = "Krita", Items = { new QuickApp { Name = "b", Target = "keys:B" } } } }; });
        var desk = DesktopSettingsStore.Current.Clone();
        desk.Widgets.Surface = "gold";
        DesktopSettingsStore.Save(desk);
        TransferSettings.Update(t => { t.ReceivePin = "482913"; t.OpenFolderWhenDone = true; t.Alias = "My PC"; });
        TransferSettings.Trust(new string('a', 64), "phone");
        string file = Path.Combine(dir, "all.negarbackup");
        SettingsTransfer.Export(file, theme: false);

        using (var zip = ZipFile.OpenRead(file))
            foreach (var e in zip.Entries)
            {
                using var r = new StreamReader(e.Open());
                string text = r.ReadToEnd();
                Assert.DoesNotContain("482913", text);
                Assert.DoesNotContain(new string('a', 64), text);
            }

        // another PC with its own PIN
        SettingsService.Update(s => { s.HoverDelayMs = 140; s.QuickApps = null; s.ProgramRings = null; });
        DesktopSettingsStore.Save(new DesktopSettings());
        TransferSettings.Update(t => { t.ReceivePin = "111111"; t.Trusted = []; t.OpenFolderWhenDone = false; t.Alias = "Other"; });
        using var p = SettingsTransfer.Open(file);
        Assert.False(p.HasTheme);
        Assert.Empty(SettingsTransfer.Restore(p, theme: true));
        Assert.Equal(777, SettingsService.Current.HoverDelayMs);
        Assert.Equal("mine", Assert.Single(SettingsService.Current.QuickApps!).Name);
        Assert.Equal("Krita", Assert.Single(SettingsService.Current.ProgramRings!).Name);
        Assert.Equal("gold", DesktopSettingsStore.Current.Widgets.Surface);
        Assert.Equal("My PC", TransferSettings.Current.Alias);
        Assert.True(TransferSettings.Current.OpenFolderWhenDone);
        Assert.Equal("111111", TransferSettings.Current.ReceivePin);
        Assert.Empty(TransferSettings.Current.Trusted);
        Assert.Contains(SettingsBackups.List(), b => b.Reason.Contains("فایل")); // the state before can be brought back
    });

    [Fact]
    public void ADamagedBackupChangesNothing() => InTemp(dir =>
    {
        SettingsService.Update(s => s.HoverDelayMs = 333);
        string Zip(string name, params (string, string)[] entries)
        {
            string file = Path.Combine(dir, name);
            using var zip = new ZipArchive(File.Create(file), ZipArchiveMode.Create);
            foreach (var (n, text) in entries) { using var w = new StreamWriter(zip.CreateEntry(n).Open()); w.Write(text); }
            return file;
        }
        string info = JsonSerializer.Serialize(new SettingsTransfer.Header(1, "3.18.0", DateTime.UtcNow, "")), newer = JsonSerializer.Serialize(new SettingsTransfer.Header(99, "9.0.0", DateTime.UtcNow, ""));
        string text = Path.Combine(dir, "x.negarbackup");
        File.WriteAllText(text, "not a zip");
        foreach (var file in new[]
        {
            text, Zip("1", ("settings.json", "{}")), Zip("2", ("backup.json", info)), Zip("3", ("backup.json", newer), ("settings.json", "{}")),
            Zip("4", ("backup.json", info), ("settings.json", "{\"HoverDelayMs\":")), Zip("5", ("backup.json", info), ("settings.json", "{\"HoverDelayMs\":\"x\"}")), Zip("6", ("backup.json", info), ("settings.json", "[]"))
        }) Assert.ThrowsAny<InvalidDataException>(() => SettingsTransfer.Open(file));
        Assert.Equal(333, SettingsService.Current.HoverDelayMs);

        // a name that points out of the archive ends up in the temporary folder like any other
        using var p = SettingsTransfer.Open(Zip("7", ("backup.json", info), ("settings.json", "{}"), ("mythemes/../../evil.negar", "x")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "evil.negar")) || File.Exists(Path.Combine(dir, "evil.negar")));
    });

    private static void InTemp(Action<string> test)
    {
        string dir = Directory.CreateTempSubdirectory().FullName, original = AppPaths.DataDir;
        string settings = JsonSerializer.Serialize(SettingsService.Current);
        var desktop = DesktopSettingsStore.Current.Clone();
        AppPaths.DataDir = Directory.CreateDirectory(Path.Combine(dir, "data")).FullName;
        TransferSettings.Reload();
        try { test(dir); }
        finally
        {
            // the stores are shared by the whole test process: leave them as they were, without touching the real files
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "settings.json"), settings);
            SettingsService.Load();
            DesktopSettingsStore.Save(desktop);
            AppPaths.DataDir = original;
            TransferSettings.Reload();
            Directory.Delete(dir, true);
        }
    }
}
