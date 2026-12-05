using Shamsa.Desktop.Launcher;
using Shamsa.Desktop.Voice;
using Xunit;

namespace Shamsa.Tests;

/// <summary>Natural Persian voice commands: wake word optional, fillers, synonyms, numbers, fuzzy matching, apps.</summary>
public class VoiceIntentTests
{
    private static readonly List<LauncherResult> Apps = new()
    {
        new() { Title = "Google Chrome", Target = "chrome" },
        new() { Title = "Telegram Desktop", Target = "telegram" },
        new() { Title = "Visual Studio Code", Target = "code" },
        new() { Title = "Calculator", Target = "calc" },
        new() { Title = "ماشین‌حساب قدیمی", Target = "oldcalc" },
        new() { Title = "Spotify", Target = "spotify" },
    };

    private static readonly List<VoiceCommand> Commands =
        VoiceCommands.Build(VoiceLanguage.Persian, "نگار", Apps, new[] { "حالت فیلم" });

    private static VoiceMatch? M(string heard, string wake = "نگار") =>
        VoiceIntents.Match(heard, wake, wake == "نگار" ? Commands : VoiceCommands.Build(VoiceLanguage.Persian, wake, Apps, Array.Empty<string>()), Apps);

    [Theory]
    [InlineData("نگار صدا بیشتر")]
    [InlineData("صدا بیشتر")]
    [InlineData("لطفا صدا رو بیشتر کن")]
    [InlineData("صدا رو بلند کن")]
    [InlineData("صدا رو بده بالا")]
    public void VolumeUpIsUnderstoodInManyWays(string heard)
    {
        var m = M(heard);
        Assert.NotNull(m);
        Assert.Equal("بلندتر کردن صدا", m!.Description);
    }

    [Theory]
    [InlineData("صدا رو بذار روی پنجاه", VoiceIntentKind.VolumeSet, 50)]
    [InlineData("صدا ۳۰ درصد", VoiceIntentKind.VolumeSet, 30)]
    [InlineData("صدا رو بیست و پنج کن", VoiceIntentKind.VolumeSet, 25)]
    [InlineData("صدا ده تا کمتر", VoiceIntentKind.VolumeStep, -10)]
    [InlineData("صدا رو بیست تا زیاد کن", VoiceIntentKind.VolumeStep, 20)]
    public void VolumeWithNumbers(string heard, VoiceIntentKind kind, int number)
    {
        var m = M(heard);
        Assert.NotNull(m);
        Assert.Equal(kind, m!.Kind);
        Assert.Equal(number, m.Number);
    }

    [Theory]
    [InlineData("تایمر پنج دقیقه", 300)]
    [InlineData("ده دقیقه دیگه خبرم کن", 600)]
    [InlineData("یک ساعت دیگه یادم بنداز", 3600)]
    [InlineData("تایمر سی ثانیه", 30)]
    [InlineData("بیست و پنج دقیقه تایمر بذار", 1500)]
    [InlineData("تایمر ۷ دقیقه", 420)]
    public void Timers(string heard, int seconds)
    {
        var m = M(heard);
        Assert.Equal(VoiceIntentKind.Timer, m?.Kind);
        Assert.Equal(seconds, m!.Number);
    }

    [Fact]
    public void ClockDateWindowAndRepeat()
    {
        Assert.Equal(VoiceIntentKind.Time, M("ساعت چنده")?.Kind);
        Assert.Equal(VoiceIntentKind.Date, M("امروز چندمه")?.Kind);
        Assert.Equal(VoiceIntentKind.Date, M("تاریخ امروز")?.Kind);
        Assert.Equal(VoiceIntentKind.CloseWindow, M("پنجره رو ببند")?.Kind);
        Assert.Equal(VoiceIntentKind.MinimizeWindow, M("کوچیکش کن")?.Kind ?? M("کوچک کن")?.Kind);
        Assert.Equal(VoiceIntentKind.Repeat, M("دوباره")?.Kind);
        Assert.Contains("آذر", VoiceIntents.PersianDate(new DateTime(2026, 12, 5)));
        Assert.Equal("ساعت ۹:۰۵", VoiceIntents.PersianTime(new DateTime(2026, 1, 1, 9, 5, 0)));
        Assert.Equal("۲ دقیقه و ۵ ثانیه", VoiceIntents.Duration(125));
    }

    [Theory]
    [InlineData("کروم رو باز کن", "Google Chrome")]
    [InlineData("نگار باز کن کروم", "Google Chrome")]
    [InlineData("تلگرام رو اجرا کن", "Telegram Desktop")]
    [InlineData("باز کن اسپاتیفای", "Spotify")]
    [InlineData("وی اس کد رو باز کن", "Visual Studio Code")]
    [InlineData("ماشین حساب قدیمی رو باز کن", "ماشین‌حساب قدیمی")]
    [InlineData("تلگرام", "Telegram Desktop")]
    public void AppsAreFoundByPersianNames(string heard, string title)
    {
        var m = M(heard);
        Assert.NotNull(m);
        Assert.True(m!.Kind is VoiceIntentKind.OpenApp or VoiceIntentKind.Command, m.Kind.ToString());
        Assert.Contains(title, m.Description);
    }

    [Fact]
    public void UnknownAppsAreNotGuessed()
    {
        Assert.Null(M("فتوشاپ رو باز کن"));
        Assert.Equal(VoiceIntents.Skeleton("chrome"), VoiceIntents.Skeleton(VoiceIntents.Transliterate("کروم")));
        Assert.Equal(VoiceIntents.Skeleton("telegram"), VoiceIntents.Skeleton(VoiceIntents.Transliterate("تلگرام")));
    }

    [Fact]
    public void SearchCarriesTheText()
    {
        var m = M("قیمت دلار رو جستجو کن");
        Assert.Equal(VoiceIntentKind.Search, m?.Kind);
        Assert.Equal("قیمت دلار", m!.Text);
        Assert.Equal("هوای تهران", M("سرچ کن هوای تهران")!.Text);
        Assert.Equal(VoiceIntentKind.Command, M("نگار جستجو")?.Kind); // no text: opens the launcher
    }

    [Theory]
    [InlineData("نگار چیدمون ستونی", "چیدمان Columns")]   // recognition typo
    [InlineData("چیدمان ستونی", "چیدمان Columns")]        // without the wake word
    [InlineData("حالت تاریک", "تم تیره ویندوز")]
    [InlineData("حالت فیلم", "چیدمان ذخیره‌شده: حالت فیلم")]
    [InlineData("بی صدا", "قطع/وصل صدا")]
    [InlineData("صدا رو قطع کن", "قطع/وصل صدا")]
    [InlineData("صفحه رو قفل کن", "قفل صفحه")]
    [InlineData("یه عکس از صفحه بگیر", "اسکرین‌شات")]
    [InlineData("ضبط رو تموم کن", "پایان ضبط")]
    [InlineData("آهنگ بعدی", "آهنگ بعدی")]
    [InlineData("موزیک بعدی رو بزن", "آهنگ بعدی")]
    public void FixedCommandsAreMatchedLoosely(string heard, string description)
    {
        Assert.Equal(description, M(heard)?.Description);
    }

    [Fact]
    public void CustomWakeWordAndRejections()
    {
        Assert.Equal("قفل صفحه", M("شمسا قفل کن", "شمسا")?.Description);
        Assert.Null(M("سلام خوبی چه خبر"));
        Assert.Null(M(""));
        Assert.Null(M("نگار"));
    }

    [Fact]
    public void NumbersAndGrammar()
    {
        Assert.Equal(new[] { "25" }, VoiceIntents.Tokens("بیست و پنج"));
        Assert.Equal(new[] { "صدا", "100" }, VoiceIntents.Tokens("صدا رو صد کن"));
        Assert.Equal(new[] { "1.5", "ساعت" }, VoiceIntents.Tokens("یک و نیم ساعت"));
        var grammar = VoiceIntents.GrammarPhrases(Commands, "نگار").ToList();
        Assert.Contains("ساعت چنده", grammar);
        Assert.Contains("قفل کن", grammar);
        Assert.Contains("نگار قفل کن", grammar);
        Assert.Contains("کروم رو باز کن", grammar);
    }

    [Fact]
    public void PauseDetectionLevels()
    {
        var silent = new byte[640];
        var (rms, ms) = VoicePause.Measure(silent, silent.Length);
        Assert.Equal(0, rms);
        Assert.Equal(20, ms);

        var loud = new byte[640];
        for (int i = 0; i < 320; i++)
        {
            short s = (short)(Math.Sin(i * 0.3) * 8000);
            loud[2 * i] = (byte)s;
            loud[2 * i + 1] = (byte)(s >> 8);
        }
        Assert.True(VoicePause.Measure(loud, loud.Length).Rms > VoicePause.Threshold(100));
        Assert.Equal(450, VoicePause.Threshold(10));
    }

    [Fact]
    public void RealPersianModelAcceptsTheCommandGrammar()
    {
        if (!VoiceEngine.Installed) return; // the 51 MB model is installed from the app, not in CI
        var noise = new byte[16000 * 2];
        var rnd = new Random(7);
        for (int i = 0; i < noise.Length; i += 2) { short s = (short)rnd.Next(-300, 300); noise[i] = (byte)s; noise[i + 1] = (byte)(s >> 8); }
        var free = VoiceEngine.Decode(noise, VoiceLanguage.Persian, Commands);
        var constrained = VoiceEngine.DecodeWithGrammar(noise, VoiceIntents.GrammarPhrases(Commands, "نگار"));
        Assert.True(free.Confidence is >= 0 and <= 1);
        Assert.True(constrained.Confidence is >= 0 and <= 1);
        Assert.Null(VoiceIntents.Match(constrained.Text.Length > 0 && constrained.Confidence < 0.6 ? "" : constrained.Text, "نگار", Commands, Apps) is { Score: < 0.78 } ? "weak" : null);
    }
}