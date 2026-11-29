using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Shamsa.Desktop;
using Shamsa.Desktop.AutoTheme;
using Shamsa.Desktop.Dock;
using Shamsa.Desktop.GameMode;
using Shamsa.Desktop.Notifications;
using Shamsa.Desktop.Personalize;
using Shamsa.Desktop.Widgets;
using Xunit;

namespace Shamsa.Tests;

public class Release310Tests
{
    // ------------------------------------------------------------------ settings

    [Fact]
    public void NewSettingsAreNormalized()
    {
        var s = new DesktopSettings();
        s.Dock.StackItems = 500; s.Dock.StackLayout = "spiral"; s.Dock.StackSort = "size";
        s.Notifications.OccasionDays = 0;
        s.Notifications.Reminders.Add(new UserReminder { Text = " ", Id = "" });
        s.Notifications.Reminders.Add(new UserReminder { Text = "چای", Id = "", Repeat = "hourly" });
        s.Prayer.LeadMinutes = 300;
        s.AutoTheme.TransitionMinutes = 5; s.AutoTheme.DayTintHex = "";
        s.VirtualDesktops.Assignments.Add(new VirtualDesktopTheme { Number = 0, Theme = "x" });
        s.VirtualDesktops.Assignments.Add(new VirtualDesktopTheme { Number = 2, Theme = "a" });
        s.VirtualDesktops.Assignments.Add(new VirtualDesktopTheme { Number = 2, Theme = "b" });
        s.WeatherWallpaper.Intensity = 1; s.WeatherWallpaper.Force = "tornado";
        s.Poem.SourceUrl = "http://insecure.example/feed";
        s.Normalize();

        Assert.Equal(30, s.Dock.StackItems);
        Assert.Equal("auto", s.Dock.StackLayout);
        Assert.Equal("newest", s.Dock.StackSort);
        Assert.Equal(3, s.Notifications.OccasionDays);
        var r = Assert.Single(s.Notifications.Reminders);
        Assert.Equal("none", r.Repeat);
        Assert.False(string.IsNullOrEmpty(r.Id));
        Assert.Equal(60, s.Prayer.LeadMinutes);
        Assert.Equal(30, s.AutoTheme.TransitionMinutes);
        Assert.Equal("#475569", s.AutoTheme.DayTintHex);
        var a = Assert.Single(s.VirtualDesktops.Assignments);
        Assert.Equal("b", a.Theme);
        Assert.Equal(10, s.WeatherWallpaper.Intensity);
        Assert.Equal("", s.WeatherWallpaper.Force);
        Assert.Equal(PoemOfDay.DefaultSource, s.Poem.SourceUrl);
    }

    [Fact]
    public void SettingsFromOlderVersionsGetTheNewSections()
    {
        var s = JsonSerializer.Deserialize<DesktopSettings>("{\"Notifications\":null,\"Prayer\":null,\"GameMode\":null,\"VirtualDesktops\":null,\"WeatherWallpaper\":null,\"Poem\":null}")!;
        s.Normalize();
        Assert.True(s.GameMode.Enabled);
        Assert.True(s.Prayer.ShowInTopBar);
        Assert.NotNull(s.Notifications.Reminders);
        Assert.False(s.WeatherWallpaper.Enabled);
        Assert.True(s.Dock.FolderStacks);
    }

    // ------------------------------------------------------------------ dock stacks

    [Fact]
    public void StackListsNewestFilesFirstAndSkipsHiddenOnes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "negar-stack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (int i = 0; i < 6; i++)
            {
                string f = Path.Combine(dir, $"file{i}.txt");
                File.WriteAllText(f, "x");
                File.SetLastWriteTime(f, new DateTime(2026, 1, 1).AddHours(i));
            }
            string hidden = Path.Combine(dir, "secret.txt");
            File.WriteAllText(hidden, "x");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            File.SetLastWriteTime(hidden, new DateTime(2027, 1, 1));

            var newest = DockStacks.List(dir, 3);
            Assert.Equal(new[] { "file5.txt", "file4.txt", "file3.txt" }, newest.Select(e => e.Name));
            var byName = DockStacks.List(dir, 10, "name");
            Assert.Equal("file0.txt", byName[0].Name);
            Assert.DoesNotContain(byName, e => e.Name == "secret.txt");
            Assert.Empty(DockStacks.List(Path.Combine(dir, "missing"), 5));
        }
        finally { File.SetAttributes(Path.Combine(dir, "secret.txt"), FileAttributes.Normal); Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("auto", 5, "fan")]
    [InlineData("auto", 9, "grid")]
    [InlineData("fan", 12, "fan")]
    [InlineData("fan", 20, "grid")]
    [InlineData("grid", 2, "grid")]
    public void StackLayoutPicksFanOrGrid(string setting, int count, string expected) =>
        Assert.Equal(expected, DockStacks.LayoutFor(setting, count));

    // ------------------------------------------------------------------ notification center

    [Fact]
    public void RemindersFireOnceAndRepeatingOnesMoveForward()
    {
        var now = new DateTime(2026, 11, 29, 10, 0, 0);
        var once = new UserReminder { Text = "a", At = now.AddMinutes(-1) };
        Assert.True(NotificationLogic.IsDue(once, now));
        NotificationLogic.AfterFire(once, now);
        Assert.True(once.Fired);
        Assert.False(NotificationLogic.IsDue(once, now.AddDays(1)));

        var daily = new UserReminder { Text = "b", At = now.AddDays(-3), Repeat = "daily" };
        NotificationLogic.AfterFire(daily, now);
        Assert.False(daily.Fired);
        Assert.Equal(now.AddDays(1).AddMinutes(0), daily.At);

        var weekly = new UserReminder { Text = "c", At = now.AddMinutes(-5), Repeat = "weekly" };
        NotificationLogic.AfterFire(weekly, now);
        Assert.Equal(now.AddMinutes(-5).AddDays(7), weekly.At);

        var future = new UserReminder { Text = "d", At = now.AddHours(1) };
        Assert.False(NotificationLogic.IsDue(future, now));
        Assert.Equal(new[] { "d", "c" }, NotificationLogic.Upcoming(new[] { once, weekly, future }, now).Select(r => r.Text));
    }

    [Fact]
    public void ReminderDialogRollsPastTimesToTomorrow()
    {
        var now = new DateTime(2026, 11, 29, 15, 0, 0);
        Assert.Equal(new DateTime(2026, 11, 30, 9, 0, 0), ReminderDialog.Build("x", new TimeSpan(9, 0, 0), "today", now).At);
        Assert.Equal(new DateTime(2026, 11, 29, 18, 0, 0), ReminderDialog.Build("x", new TimeSpan(18, 0, 0), "today", now).At);
        Assert.Equal(new DateTime(2026, 11, 30, 18, 0, 0), ReminderDialog.Build("x", new TimeSpan(18, 0, 0), "tomorrow", now).At);
        Assert.Equal("weekly", ReminderDialog.Build("x", new TimeSpan(18, 0, 0), "weekly", now).Repeat);
    }

    [Fact]
    public void AdhanNoticeComesEarlyThenAtTheAzan()
    {
        var at = new DateTime(2026, 11, 29, 17, 2, 0);
        Assert.Null(NotificationLogic.AdhanDue(("مغرب", at, TimeSpan.FromMinutes(30)), null, 10, true));
        var early = NotificationLogic.AdhanDue(("مغرب", at, TimeSpan.FromMinutes(8)), null, 10, true);
        Assert.Equal("early", early?.Kind);
        var now = NotificationLogic.AdhanDue(("عشا", at.AddHours(1), TimeSpan.FromHours(1)), ("مغرب", at, TimeSpan.FromSeconds(30)), 10, true);
        Assert.Equal("now", now?.Kind);
        Assert.NotEqual(early?.Key, now?.Key);
        Assert.Null(NotificationLogic.AdhanDue(("عشا", at.AddHours(1), TimeSpan.FromHours(1)), ("مغرب", at, TimeSpan.FromSeconds(30)), 10, false));
        Assert.Null(NotificationLogic.AdhanDue(("مغرب", at, TimeSpan.FromMinutes(8)), null, 0, true));
    }

    [Fact]
    public void OccasionsListIncludesNowruz()
    {
        var list = NotificationLogic.UpcomingOccasions(new DateTime(2027, 3, 19), 4);
        Assert.Contains(list, x => x.Occasion.Title.Contains("نوروز"));
    }

    [Fact]
    public void NotificationLogPersistsAndCountsUnread()
    {
        string file = Path.Combine(Path.GetTempPath(), "negar-notices-" + Guid.NewGuid().ToString("N") + ".json");
        NotificationLog.PathOverride = file;
        NotificationLog.Reset();
        try
        {
            NotificationLog.Add("یک", "متن");
            NotificationLog.Add("دو", "متن");
            Assert.Equal(2, NotificationLog.Unread);
            NotificationLog.Reset(); // read back from disk
            Assert.Equal("دو", NotificationLog.Items()[0].Title);
            NotificationLog.MarkSeen();
            Assert.Equal(0, NotificationLog.Unread);
            Assert.True(NotificationLog.TryMarkAdhan("k"));
            Assert.False(NotificationLog.TryMarkAdhan("k"));
            for (int i = 0; i < NotificationLog.Max + 10; i++) NotificationLog.Add("n" + i, "");
            Assert.Equal(NotificationLog.Max, NotificationLog.Items().Length);
        }
        finally { NotificationLog.PathOverride = null; NotificationLog.Reset(); File.Delete(file); }
    }

    [Fact]
    public void PrayerChipShowsNameTimeAndOptionalCountdown()
    {
        var at = new DateTime(2026, 11, 29, 17, 2, 0);
        Assert.Equal("مغرب ۱۷:۰۲", PrayerBar.ChipText("اذان مغرب", at, TimeSpan.FromMinutes(25), false));
        Assert.Contains("۲۵ دقیقه", PrayerBar.ChipText("اذان مغرب", at, TimeSpan.FromMinutes(25), true));
        var today = PrayerBar.Today(new WidgetsSettings());
        Assert.NotNull(today);
        Assert.Contains(today!, t => t.Name.Contains("مغرب"));
        Assert.Equal("مغرب", PrayerBar.Short("اذان مغرب"));
    }

    // ------------------------------------------------------------------ gradual theme

    [Fact]
    public void DaylightFactorRisesAtDawnAndFallsAtDusk()
    {
        var day = new DateTime(2026, 6, 1);
        var rise = day.AddHours(6); var set = day.AddHours(20);
        var t = TimeSpan.FromMinutes(90);
        Assert.Equal(0, GradualTheme.DayFactor(day.AddHours(3), rise, set, t));
        Assert.Equal(0.5, GradualTheme.DayFactor(rise, rise, set, t), 3);
        Assert.Equal(1, GradualTheme.DayFactor(day.AddHours(13), rise, set, t));
        Assert.Equal(0.5, GradualTheme.DayFactor(set, rise, set, t), 3);
        Assert.Equal(0, GradualTheme.DayFactor(day.AddHours(23), rise, set, t));
        double before = GradualTheme.DayFactor(rise.AddMinutes(-20), rise, set, t), after = GradualTheme.DayFactor(rise.AddMinutes(20), rise, set, t);
        Assert.True(before is > 0 and < 0.5 && after is > 0.5 and < 1);
        Assert.Equal(0.25, GradualTheme.Quantize(0.26), 3);
    }

    [Fact]
    public void ColourBlendGoesFromNightToDay()
    {
        Assert.Equal("#000000", GradualTheme.Blend("#000000", "#FFFFFF", 0));
        Assert.Equal("#FFFFFF", GradualTheme.Blend("#000000", "#FFFFFF", 1));
        Assert.Equal("#808080", GradualTheme.Blend("#000000", "#FFFFFF", 0.5));
        Assert.Equal("#0B1324", GradualTheme.Blend("#0B1324", "#475569", -3));
    }

    // ------------------------------------------------------------------ game mode

    [Fact]
    public void GameModeNeedsTwoPollsToStartAndToStop()
    {
        int on = 0, off = 0;
        bool active = GameModeModule.Debounce(false, true, ref on, ref off);
        Assert.False(active);
        active = GameModeModule.Debounce(active, true, ref on, ref off);
        Assert.True(active);
        active = GameModeModule.Debounce(active, false, ref on, ref off);
        Assert.True(active);
        active = GameModeModule.Debounce(active, true, ref on, ref off);
        Assert.True(active);
        active = GameModeModule.Debounce(active, false, ref on, ref off);
        active = GameModeModule.Debounce(active, false, ref on, ref off);
        Assert.False(active);
    }

    [Fact]
    public void GameModeEventReachesListeners()
    {
        bool? seen = null;
        void Handler(bool on) => seen = on;
        GameModeModule.Changed += Handler;
        try
        {
            GameModeModule.SetActiveForTest(true);
            Assert.True(seen);
            Assert.True(GameModeModule.Active);
            GameModeModule.SetActiveForTest(false);
            Assert.False(seen);
            Assert.False(GameModeModule.Paused("widgets"));
        }
        finally { GameModeModule.Changed -= Handler; GameModeModule.SetActiveForTest(false); }
    }

    // ------------------------------------------------------------------ my themes / virtual desktops

    [Fact]
    public void ApplyingAThemeChangesOnlyTheLook()
    {
        var target = new DesktopSettings();
        target.Dock.Pinned.Add(@"C:\Windows\explorer.exe");
        target.Widgets.Items.Add(new WidgetPlacement { Kind = "note", Text = "keep" });
        var theme = new DesktopSettings();
        theme.Theme.AccentHex = "#F43F5E"; theme.Theme.GlassTintHex = "#3B0764"; theme.Theme.CornerRadius = 20;
        theme.Fences.IconStyle = "girih"; theme.UiFontFamily = "Tahoma";
        theme.Dock.Pinned.Clear();
        MyThemes.ApplyLook(target, theme);
        Assert.Equal("#F43F5E", target.Theme.AccentHex);
        Assert.Equal("#3B0764", target.Theme.GlassTintHex);
        Assert.Equal(20, target.Theme.CornerRadius);
        Assert.Equal("girih", target.Fences.IconStyle);
        Assert.Equal("Tahoma", target.UiFontFamily);
        Assert.Single(target.Dock.Pinned);
        Assert.Equal("keep", Assert.Single(target.Widgets.Items).Text);
    }

    [Theory]
    [InlineData("تم کار", "تم کار")]
    [InlineData("  a/b:c*d  ", "a b c d")]
    [InlineData("...", "تم من")]
    [InlineData("", "تم من")]
    public void ThemeNamesAreSafeFileNames(string input, string expected) => Assert.Equal(expected, MyThemes.SafeName(input));

    [Fact]
    public void ThemeGallerySavesListsImportsAndDeletes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "negar-mythemes-" + Guid.NewGuid().ToString("N"));
        MyThemes.DirOverride = dir;
        try
        {
            var s = new DesktopSettings();
            s.Theme.AccentHex = "#22C55E"; s.Theme.GlassTintHex = "#052E2B";
            string file = MyThemes.SaveCurrent("سبز من", s);
            Assert.True(File.Exists(file));
            using (var zip = ZipFile.OpenRead(file))
            {
                Assert.NotNull(zip.GetEntry("theme.json"));
                Assert.NotNull(zip.GetEntry("desktop.json"));
            }
            var info = Assert.Single(MyThemes.List(thumbnails: false));
            Assert.Equal("سبز من", info.Name);
            Assert.Equal("#22C55E", info.AccentHex);
            Assert.Equal("#052E2B", info.TintHex);

            string copy = Path.Combine(Path.GetTempPath(), "share-" + Guid.NewGuid().ToString("N") + ".negar");
            File.Copy(file, copy);
            string imported = MyThemes.Import(copy);
            File.Delete(copy);
            Assert.Equal(2, MyThemes.Names().Count());
            MyThemes.Delete(imported);
            Assert.Single(MyThemes.Names());

            string bogus = Path.Combine(dir, "bogus.zip");
            using (var z = ZipFile.Open(bogus, ZipArchiveMode.Create)) z.CreateEntry("readme.txt");
            Assert.Throws<InvalidDataException>(() => MyThemes.Import(bogus));
        }
        finally { MyThemes.DirOverride = null; Directory.Delete(dir, true); }
    }

    [Fact]
    public void VirtualDesktopIndexAndAssignment()
    {
        var a = Guid.NewGuid().ToByteArray(); var b = Guid.NewGuid().ToByteArray();
        var ids = a.Concat(b).ToArray();
        Assert.Equal((2, 2), VirtualDesktopThemesModule.IndexOf(ids, b));
        Assert.Equal((1, 2), VirtualDesktopThemesModule.IndexOf(ids, a));
        Assert.Equal((0, 2), VirtualDesktopThemesModule.IndexOf(ids, Guid.NewGuid().ToByteArray()));
        var v = new VirtualDesktopThemesSettings { Assignments = { new() { Number = 2, Theme = "شب" } } };
        Assert.Equal("شب", VirtualDesktopThemesModule.ThemeFor(v, 2));
        Assert.Null(VirtualDesktopThemesModule.ThemeFor(v, 1));
    }

    // ------------------------------------------------------------------ weather wallpaper

    [Theory]
    [InlineData(0, "clear")]
    [InlineData(3, "clouds")]
    [InlineData(45, "fog")]
    [InlineData(63, "rain")]
    [InlineData(73, "snow")]
    [InlineData(95, "storm")]
    public void WeatherCodesMapToScenes(int code, string kind) => Assert.Equal(kind, WeatherScene.KindFor(code));

    [Fact]
    public void WeatherSceneIsDeterministicAndKeepsParticlesOnScreen()
    {
        var a = new WeatherScene(7); var b = new WeatherScene(7);
        a.Reset("rain", 1920, 1080, 0.6); b.Reset("rain", 1920, 1080, 0.6);
        Assert.Equal(WeatherScene.DropCount("rain", 0.6, 1920, 1080), a.Drops.Count);
        for (int i = 0; i < 300; i++) { a.Step(1 / 30.0); b.Step(1 / 30.0); }
        Assert.Equal(a.Drops.Select(p => p.X), b.Drops.Select(p => p.X));
        Assert.All(a.Drops, p => Assert.InRange(p.Y, -100, 1080 + 40));
        var snow = new WeatherScene(3);
        snow.Reset("snow", 1280, 720, 1);
        Assert.True(snow.Drops.Count > 0);
        snow.Reset("clear", 1280, 720, 1);
        Assert.Empty(snow.Drops);
        Assert.True(WeatherScene.DropCount("storm", 1, 1920, 1080) > WeatherScene.DropCount("rain", 1, 1920, 1080));
    }

    // ------------------------------------------------------------------ poem of the day

    [Fact]
    public void PoemsAreParsedFromWordPressAndProseIsSkipped()
    {
        string json = JsonSerializer.Serialize(new object[]
        {
            new { title = new { rendered = "غزل &#8211; بهار" }, content = new { rendered = "<p>مصرع یک<br />مصرع دو</p>\n<p>مصرع سه<br>مصرع چهار</p><p>شاعر: علی</p>" }, link = "https://honarmardomi.ir/x/1/" },
            new { title = new { rendered = "خبر" }, content = new { rendered = "<p>" + new string('ا', 400) + "</p>" }, link = "https://honarmardomi.ir/x/2/" },
        });
        var poems = PoemOfDay.ParseWordPress(json);
        var p = Assert.Single(poems);
        Assert.Equal("غزل – بهار", p.Title);
        Assert.Equal(new[] { "مصرع یک", "مصرع دو", "مصرع سه", "مصرع چهار" }, p.Lines);
        Assert.Equal("علی", p.Poet);
        Assert.True(p.Online);
        Assert.Empty(PoemOfDay.ParseWordPress("[]"));
    }

    [Fact]
    public void SamePoemAllDayAndBuiltInFallback()
    {
        var d = new DateTime(2026, 11, 29);
        Assert.Same(PoemOfDay.PickForDay(Array.Empty<PoemOfDay.Poem>(), d.AddHours(1)), PoemOfDay.PickForDay(Array.Empty<PoemOfDay.Poem>(), d.AddHours(23)));
        Assert.Contains(PoemOfDay.PickForDay(Array.Empty<PoemOfDay.Poem>(), d), PoemOfDay.BuiltIn);
        Assert.NotSame(PoemOfDay.PickForDay(PoemOfDay.BuiltIn, d), PoemOfDay.PickForDay(PoemOfDay.BuiltIn, d.AddDays(1)));
        Assert.All(PoemOfDay.BuiltIn, p => Assert.True(p.Lines.Length >= 2 && p.Lines.Length % 2 == 0));
    }

    [Fact]
    public void PoemWidgetKindIsRegistered()
    {
        Assert.Contains(WidgetViews.Kinds, k => k.Kind == "poem");
        Assert.Equal((340.0, 230.0), WidgetViews.DefaultSize("poem"));
    }
}
