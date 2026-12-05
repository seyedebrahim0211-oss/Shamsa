using System.Globalization;
using System.Text;
using Shamsa.Desktop.Launcher;

namespace Shamsa.Desktop.Voice;

public enum VoiceIntentKind { Command, OpenApp, Search, VolumeSet, VolumeStep, Time, Date, Timer, CloseWindow, MinimizeWindow, Repeat }

/// <summary>What a spoken sentence means: a fixed command, or an intent with its argument (app, text, number).</summary>
public sealed record VoiceMatch(VoiceIntentKind Kind, string Description, double Score,
                                VoiceCommand? Command = null, LauncherResult? App = null, string? Text = null, int Number = 0);

/// <summary>
/// Understands natural Persian commands instead of one exact phrase: the wake word is optional, word order
/// and polite/filler words do not matter («لطفاً صدا رو بیشتر کن»), synonyms are unified (بلند/زیاد/بالا),
/// spoken numbers are read («صدا رو بذار روی پنجاه»), and small recognition errors are tolerated by a fuzzy
/// match. Pure functions, so every rule is unit-tested.
/// </summary>
public static class VoiceIntents
{
    public const double Threshold = 0.78;

    private static readonly HashSet<string> Fillers = new()
    {
        "لطفا", "لطفن", "لطفاً", "رو", "را", "برام", "یه", "کن", "بکن", "کنید", "بکنید", "کنین", "بکنین", "بزن", "بزنید",
        "بده", "بدید", "بگیر", "بگیرید", "بشه", "میشه", "شه", "میخوام", "میخواهم", "خواهش", "میکنم", "ممنون", "مرسی",
        "الان", "سریع", "دیگه", "هم", "آقا", "خانم", "اون", "این", "یک", "بذار", "بزار", "بکنش", "کنش", "ببینم", "ببینیم",
        "روی", "به", "تا", "درصد", "از", "please", "the"
    };

    /// <summary>Spoken variants mapped to one word.</summary>
    private static readonly Dictionary<string, string> Synonyms = new()
    {
        ["صدای"] = "صدا", ["ولوم"] = "صدا", ["صداش"] = "صدا", ["صدارو"] = "صدا",
        ["زیاد"] = "بیشتر", ["زیادتر"] = "بیشتر", ["بلند"] = "بیشتر", ["بلندتر"] = "بیشتر", ["بالا"] = "بیشتر", ["بالاتر"] = "بیشتر",
        ["کم"] = "کمتر", ["پایین"] = "کمتر", ["پایینتر"] = "کمتر", ["آروم"] = "کمتر", ["آرومتر"] = "کمتر", ["آهسته"] = "کمتر", ["یواش"] = "کمتر",
        ["بیصدا"] = "بی‌صدا", ["ساکت"] = "بی‌صدا",
        ["جستوجو"] = "جستجو", ["سرچ"] = "جستجو", ["بگرد"] = "جستجو", ["پیداکن"] = "جستجو",
        ["موزیک"] = "آهنگ", ["موسیقی"] = "آهنگ", ["ترک"] = "آهنگ",
        ["پلی"] = "پخش", ["استپ"] = "مکث", ["متوقف"] = "مکث",
        ["اسکرینشات"] = "اسکرین", ["اسکرین‌شات"] = "اسکرین",
        ["اجرا"] = "باز", ["بازکن"] = "باز", ["بازش"] = "باز", ["وا"] = "باز",
        ["تایمرو"] = "تایمر", ["زمانسنج"] = "تایمر",
        ["دقیقه‌ای"] = "دقیقه", ["دقیقه‌ی"] = "دقیقه", ["ثانیه‌ای"] = "ثانیه",
        ["چنده"] = "چند", ["چندمه"] = "چندم", ["چیه"] = "چند",
        ["مینیمایز"] = "کوچک", ["کوچیک"] = "کوچک",
        ["بستن"] = "ببند", ["ببندش"] = "ببند",
        ["دوباره"] = "تکرار", ["تکرارکن"] = "تکرار",
        ["تموم"] = "پایان", ["تمام"] = "پایان", ["تمومش"] = "پایان", ["قطع"] = "پایان",
    };

    /// <summary>Two-word phrases joined before matching («بی صدا» → «بی‌صدا»).</summary>
    private static readonly (string, string, string)[] Bigrams =
    {
        ("بی", "صدا", "بی‌صدا"), ("قطع", "صدا", "بی‌صدا"), ("جست", "جو", "جستجو"), ("اسکرین", "شات", "اسکرین"),
        ("پیدا", "کن", "جستجو"), ("زمان", "سنج", "تایمر"), ("می", "شه", "میشه"), ("می", "خوام", "میخوام"),
        ("خبرم", "کن", "تایمر"), ("یادم", "بنداز", "تایمر"), ("یادآوری", "کن", "تایمر"),
    };

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["صفر"] = 0, ["یک"] = 1, ["یه"] = 1, ["دو"] = 2, ["سه"] = 3, ["چهار"] = 4, ["پنج"] = 5, ["شش"] = 6, ["شیش"] = 6,
        ["هفت"] = 7, ["هشت"] = 8, ["نه"] = 9, ["ده"] = 10, ["یازده"] = 11, ["دوازده"] = 12, ["سیزده"] = 13, ["چهارده"] = 14,
        ["پانزده"] = 15, ["پونزده"] = 15, ["شانزده"] = 16, ["شونزده"] = 16, ["هفده"] = 17, ["هجده"] = 18, ["هیجده"] = 18,
        ["نوزده"] = 19, ["بیست"] = 20, ["سی"] = 30, ["چهل"] = 40, ["پنجاه"] = 50, ["شصت"] = 60, ["هفتاد"] = 70,
        ["هشتاد"] = 80, ["نود"] = 90, ["صد"] = 100, ["نیم"] = -1
    };

    /// <summary>Persian names of common apps (the recogniser writes «کروم», the Start menu says «Google Chrome»).</summary>
    private static readonly Dictionary<string, string> AppAliases = new()
    {
        ["کروم"] = "chrome", ["گوگل کروم"] = "chrome", ["فایرفاکس"] = "firefox", ["اج"] = "edge", ["مرورگر"] = "edge",
        ["تلگرام"] = "telegram", ["واتساپ"] = "whatsapp", ["واتس اپ"] = "whatsapp", ["ورد"] = "word", ["اکسل"] = "excel",
        ["پاورپوینت"] = "powerpoint", ["پاور پوینت"] = "powerpoint", ["اوت لوک"] = "outlook", ["اوتلوک"] = "outlook",
        ["فتوشاپ"] = "photoshop", ["ایلاستریتور"] = "illustrator", ["پریمیر"] = "premiere", ["ویژوال استودیو"] = "visual studio",
        ["وی اس کد"] = "visual studio code", ["کد"] = "visual studio code", ["ماشین حساب"] = "calculator", ["حسابگر"] = "calculator",
        ["نوت پد"] = "notepad", ["دفترچه یادداشت"] = "notepad", ["پینت"] = "paint", ["اسپاتیفای"] = "spotify",
        ["فایل اکسپلورر"] = "file explorer", ["اکسپلورر"] = "file explorer", ["فایل ها"] = "file explorer", ["ترمینال"] = "terminal",
        ["دیسکورد"] = "discord", ["اسکایپ"] = "skype", ["زوم"] = "zoom", ["تیمز"] = "teams", ["وی ال سی"] = "vlc",
        ["استیم"] = "steam", ["اوبی اس"] = "obs", ["کلندر"] = "calendar", ["تقویم"] = "calendar", ["دوربین"] = "camera",
        ["ایمیل"] = "mail", ["ایمیل ها"] = "mail", ["عکس ها"] = "photos", ["فوتوز"] = "photos", ["استور"] = "store",
        ["مایکروسافت استور"] = "microsoft store", ["اندروید استودیو"] = "android studio", ["بلندر"] = "blender",
    };

    // ------------------------------------------------------------------ normalisation

    /// <summary>Tokens of a sentence: cleaned, digits and spoken numbers as ASCII numbers, synonyms unified, fillers and wake word dropped.</summary>
    public static List<string> Tokens(string text, string? wakeWord = null)
    {
        string cleaned = VoiceCommands.Clean(text ?? string.Empty, VoiceLanguage.Persian);
        var raw = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ToAsciiDigits).ToList();
        raw = JoinBigrams(raw);
        raw = ReadNumbers(raw);
        var wake = new HashSet<string>(VoiceCommands.Clean(wakeWord ?? "", VoiceLanguage.Persian).Split(' ', StringSplitOptions.RemoveEmptyEntries)) { "نگار" };
        var tokens = new List<string>();
        foreach (var t in raw)
        {
            string w = Synonyms.TryGetValue(t, out var s) ? s : t;
            if (wake.Contains(w) && tokens.Count == 0) continue; // wake word only counts at the start
            if (Fillers.Contains(w)) continue;
            tokens.Add(w);
        }
        // «صدا رو قطع کن» / «صدا رو ببند»: the two words are not adjacent once «رو» is spoken
        if (tokens.Count == 2 && tokens.Contains("صدا") && (tokens.Contains("پایان") || tokens.Contains("ببند"))) return new List<string> { "بی‌صدا" };
        return tokens;
    }

    private static string ToAsciiDigits(string s) => new(s.Select(c => c switch
    {
        >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
        >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
        _ => c
    }).ToArray());

    private static List<string> JoinBigrams(List<string> words)
    {
        var result = new List<string>();
        for (int i = 0; i < words.Count; i++)
        {
            if (i + 1 < words.Count)
            {
                var hit = Bigrams.FirstOrDefault(b => b.Item1 == words[i] && b.Item2 == words[i + 1]);
                if (hit.Item3 != null) { result.Add(hit.Item3); i++; continue; }
            }
            result.Add(words[i]);
        }
        return result;
    }

    /// <summary>«بیست و پنج» → «25», «صد» → «100», «یک و نیم» → «1.5». A lone «یه/یک» before a noun stays a filler.</summary>
    private static List<string> ReadNumbers(List<string> words)
    {
        var result = new List<string>();
        for (int i = 0; i < words.Count; i++)
        {
            if (!NumberWords.TryGetValue(words[i], out int value) || value < 0)
            {
                result.Add(words[i]);
                continue;
            }
            // «یه/یک» is usually an article; it is a number only when a unit or «و» follows
            if (value == 1 && !(i + 1 < words.Count && (words[i + 1] is "و" or "دقیقه" or "ثانیه" or "ساعت" or "درصد")))
            {
                result.Add(words[i]);
                continue;
            }
            double total = value;
            while (i + 2 < words.Count && words[i + 1] == "و" && NumberWords.TryGetValue(words[i + 2], out int next))
            {
                total += next < 0 ? 0.5 : next;
                i += 2;
            }
            result.Add(total.ToString(CultureInfo.InvariantCulture));
        }
        return result;
    }

    private static bool TryNumber(IEnumerable<string> tokens, out double n)
    {
        foreach (var t in tokens)
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return true;
        n = 0;
        return false;
    }

    // ------------------------------------------------------------------ matching

    /// <summary>Best meaning of <paramref name="heard"/>, or null when nothing is close enough.</summary>
    public static VoiceMatch? Match(string heard, string? wakeWord, IReadOnlyList<VoiceCommand> commands, IReadOnlyList<LauncherResult> apps)
    {
        var t = Tokens(heard, wakeWord);
        if (t.Count == 0) return null;
        var set = t.ToHashSet();

        // repeat the last command
        if (t.Count == 1 && t[0] == "تکرار") return new VoiceMatch(VoiceIntentKind.Repeat, "تکرار فرمان قبلی", 1);

        // volume: «صدا رو بذار روی پنجاه» · «صدا ده تا بیشتر»
        if (set.Contains("صدا") && TryNumber(t, out double vol))
        {
            int n = (int)Math.Round(vol);
            if (set.Contains("بیشتر") || set.Contains("کمتر"))
            {
                int step = Math.Clamp(n, 1, 100) * (set.Contains("کمتر") ? -1 : 1);
                return new VoiceMatch(VoiceIntentKind.VolumeStep, $"صدا {Fa(Math.Abs(step))}٪ {(step > 0 ? "بیشتر" : "کمتر")}", 0.95, Number: step);
            }
            if (n is >= 0 and <= 100) return new VoiceMatch(VoiceIntentKind.VolumeSet, $"صدا روی {Fa(n)}٪", 0.95, Number: n);
        }

        // timer: «تایمر پنج دقیقه» · «ده دقیقه دیگه خبرم کن»
        if (set.Contains("تایمر") && TryNumber(t, out double amount) && amount > 0)
        {
            int seconds = set.Contains("ثانیه") ? (int)amount : set.Contains("ساعت") ? (int)(amount * 3600) : (int)Math.Round(amount * 60);
            seconds = Math.Clamp(seconds, 1, 24 * 3600);
            return new VoiceMatch(VoiceIntentKind.Timer, "تایمر " + Duration(seconds), 0.95, Number: seconds);
        }

        // clock and calendar
        if (set.Contains("ساعت") && set.Contains("چند")) return new VoiceMatch(VoiceIntentKind.Time, "ساعت", 0.95);
        if (set.Contains("تاریخ") || (set.Contains("امروز") && (set.Contains("چندم") || set.Contains("چند") || set.Contains("روزیه"))))
            return new VoiceMatch(VoiceIntentKind.Date, "تاریخ امروز", 0.95);

        // window
        if (set.Contains("ببند") && t.Count <= 3) return new VoiceMatch(VoiceIntentKind.CloseWindow, "بستن پنجرهٔ فعال", 0.9);
        if (set.Contains("کوچک") && t.Count <= 3) return new VoiceMatch(VoiceIntentKind.MinimizeWindow, "کوچک کردن پنجرهٔ فعال", 0.9);

        // search with text: «جستجو کن هوای تهران» · «قیمت دلار رو سرچ کن»
        if (set.Contains("جستجو"))
        {
            var rest = t.Where(x => x != "جستجو").ToList();
            if (rest.Count > 0) return new VoiceMatch(VoiceIntentKind.Search, "جستجوی «" + string.Join(' ', rest) + "»", 0.9, Text: string.Join(' ', rest));
        }

        // open an app: «کروم رو باز کن» · «باز کن تلگرام»
        if (set.Contains("باز"))
        {
            string name = string.Join(' ', t.Where(x => x != "باز"));
            if (name.Length > 0 && FindApp(name, apps) is { } app)
                return new VoiceMatch(VoiceIntentKind.OpenApp, "اجرای " + app.App.Title, app.Score, App: app.App);
        }

        // fixed commands (layouts, recorder, system…), fuzzy
        VoiceMatch? best = null;
        double second = 0;
        foreach (var c in commands)
        {
            var ct = Tokens(c.Phrase, wakeWord);
            if (ct.Count == 0) continue;
            double s = Math.Max(Similarity(t, ct), Containment(t, ct));
            if (best == null || s > best.Score)
            {
                if (best != null && best.Description != c.Description) second = Math.Max(second, best.Score);
                best = new VoiceMatch(VoiceIntentKind.Command, c.Description, s, Command: c);
            }
            else if (s > second && c.Description != best.Description) second = s;
        }
        // ambiguous near-misses (two different commands about as close) are refused rather than guessed
        if (best != null && best.Score >= Threshold && (best.Score >= 0.999 || best.Score - second >= 0.05)) return best;

        // last chance: a bare app name («تلگرام»)
        if (t.Count <= 3 && FindApp(string.Join(' ', t), apps) is { Score: >= 0.9 } bare)
            return new VoiceMatch(VoiceIntentKind.OpenApp, "اجرای " + bare.App.Title, bare.Score, App: bare.App);
        return null;
    }

    /// <summary>Dice similarity over tokens with typo-tolerant token equality, blended with whole-string similarity.</summary>
    public static double Similarity(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        string ja = string.Join(' ', a), jb = string.Join(' ', b);
        if (ja == jb) return 1;
        var used = new bool[b.Count];
        double hits = 0;
        foreach (var x in a)
        {
            double bestTok = 0; int bestIdx = -1;
            for (int i = 0; i < b.Count; i++)
            {
                if (used[i]) continue;
                double r = Ratio(x, b[i]);
                if (r > bestTok) { bestTok = r; bestIdx = i; }
            }
            if (bestIdx >= 0 && bestTok >= 0.75) { used[bestIdx] = true; hits += bestTok; }
        }
        double dice = 2 * hits / (a.Count + b.Count);
        // order-insensitive whole-string check (sorted tokens) catches split/merged words
        double whole = Ratio(string.Join("", a.OrderBy(x => x, StringComparer.Ordinal)), string.Join("", b.OrderBy(x => x, StringComparer.Ordinal)));
        return Math.Max(dice, whole * 0.93);
    }

    /// <summary>All words of the command were said, plus at most one extra word («صفحه رو قفل کن» → «قفل»).</summary>
    public static double Containment(IReadOnlyList<string> heard, IReadOnlyList<string> command)
    {
        int extra = heard.Count - command.Count;
        if (command.Count == 0 || extra is < 1 or > 1) return 0;
        var used = new bool[heard.Count];
        double total = 0;
        foreach (var c in command)
        {
            int idx = -1; double bestTok = 0;
            for (int i = 0; i < heard.Count; i++)
                if (!used[i] && Ratio(c, heard[i]) is var r && r > bestTok) { bestTok = r; idx = i; }
            if (idx < 0 || bestTok < 0.8) return 0;
            used[idx] = true;
            total += bestTok;
        }
        return 0.8 + 0.08 * (total / command.Count);
    }

    public static double Ratio(string a, string b)
    {
        if (a == b) return 1;
        int max = Math.Max(a.Length, b.Length);
        return max == 0 ? 1 : 1.0 - (double)Levenshtein(a, b) / max;
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // ------------------------------------------------------------------ apps

    /// <summary>Finds an app by its spoken name: Persian alias, Persian title, or a consonant skeleton of the Latin title.</summary>
    public static (LauncherResult App, double Score)? FindApp(string spoken, IReadOnlyList<LauncherResult> apps)
    {
        if (apps.Count == 0) return null;
        string name = VoiceCommands.Clean(spoken, VoiceLanguage.Persian);
        if (name.Length == 0) return null;
        string? alias = AppAliases.TryGetValue(name, out var al) ? al : null;
        string spokenSkeleton = Skeleton(alias ?? Transliterate(name));
        (LauncherResult App, double Score)? best = null;
        foreach (var app in apps)
        {
            string title = VoiceCommands.Clean(app.Title, VoiceLanguage.Persian);
            if (title.Length == 0) continue;
            double s;
            if (title == name || (alias != null && title == alias)) s = 1;
            else if (alias != null && (" " + title + " ").Contains(" " + alias + " ")) s = 0.97 - Math.Min(0.1, (title.Length - alias.Length) * 0.004);
            else if (!VoiceCommands.IsLatin(title)) s = Ratio(name, title);
            else
            {
                string ts = Skeleton(title);
                // compare with the whole title and with its leading words of similar length («Google Chrome» ↔ «کروم»)
                s = Ratio(spokenSkeleton, ts);
                foreach (var word in title.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    s = Math.Max(s, Ratio(spokenSkeleton, Skeleton(word)) - 0.04);
                if (spokenSkeleton.Length < 3) s = Math.Min(s, 0.7);
            }
            if (best == null || s > best.Value.Score) best = (app, s);
        }
        return best is { Score: >= 0.8 } ? best : null;
    }

    private static readonly Dictionary<char, string> FaToLatin = new()
    {
        ['ا'] = "a", ['آ'] = "a", ['ب'] = "b", ['پ'] = "p", ['ت'] = "t", ['ث'] = "s", ['ج'] = "j", ['چ'] = "ch", ['ح'] = "h",
        ['خ'] = "kh", ['د'] = "d", ['ذ'] = "z", ['ر'] = "r", ['ز'] = "z", ['ژ'] = "zh", ['س'] = "s", ['ش'] = "sh", ['ص'] = "s",
        ['ض'] = "z", ['ط'] = "t", ['ظ'] = "z", ['ع'] = "", ['غ'] = "gh", ['ف'] = "f", ['ق'] = "gh", ['ک'] = "k", ['گ'] = "g",
        ['ل'] = "l", ['م'] = "m", ['ن'] = "n", ['و'] = "v", ['ه'] = "h", ['ی'] = "y", ['ئ'] = "y", ['ء'] = ""
    };

    public static string Transliterate(string persian)
    {
        var sb = new StringBuilder();
        foreach (char c in persian) sb.Append(FaToLatin.TryGetValue(c, out var l) ? l : c.ToString());
        return sb.ToString();
    }

    /// <summary>Consonant skeleton shared by «کروم» (krvm) and «chrome»: vowels, h/w/v/y dropped, similar sounds merged.</summary>
    public static string Skeleton(string latin)
    {
        string s = latin.ToLowerInvariant().Replace("ph", "f").Replace("ck", "k").Replace("qu", "k").Replace("x", "ks").Replace("gh", "g");
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            char m = c switch
            {
                'a' or 'e' or 'i' or 'o' or 'u' or 'y' or 'w' or 'v' or 'h' or ' ' or '\'' => '\0',
                'c' or 'q' => 'k',
                'z' => 's',
                _ => char.IsLetterOrDigit(c) ? c : '\0'
            };
            if (m != '\0' && (sb.Length == 0 || sb[^1] != m)) sb.Append(m);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ grammar for the second pass

    /// <summary>
    /// Sentences for the constrained second recognition pass: every command with and without the wake word,
    /// plus the common intent shapes (volume levels, timers, clock, window, app aliases).
    /// </summary>
    public static IEnumerable<string> GrammarPhrases(IEnumerable<VoiceCommand> commands, string? wakeWord)
    {
        string wake = VoiceCommands.Clean(string.IsNullOrWhiteSpace(wakeWord) ? "نگار" : wakeWord, VoiceLanguage.Persian);
        foreach (var c in commands)
        {
            yield return c.Phrase;
            if (c.Phrase.StartsWith(wake + " ", StringComparison.Ordinal)) yield return c.Phrase[(wake.Length + 1)..];
        }
        string[] levels = { "صفر", "ده", "بیست", "سی", "چهل", "پنجاه", "شصت", "هفتاد", "هشتاد", "نود", "صد" };
        foreach (var l in levels) { yield return "صدا رو بذار روی " + l; yield return "صدا " + l; }
        foreach (var dir in new[] { "بیشتر", "کمتر" })
            foreach (var n in new[] { "ده", "بیست", "پنج" }) yield return $"صدا رو {n} تا {dir} کن";
        foreach (var n in new[] { "یک", "دو", "سه", "پنج", "ده", "پونزده", "بیست", "سی" })
        {
            yield return $"تایمر {n} دقیقه";
            yield return $"{n} دقیقه دیگه خبرم کن";
        }
        foreach (var s in new[] { "ساعت چنده", "امروز چندمه", "تاریخ امروز", "ببند", "پنجره رو ببند", "کوچک کن", "دوباره", "تکرار کن" })
            yield return s;
        foreach (var alias in AppAliases.Keys) { yield return alias + " رو باز کن"; yield return "باز کن " + alias; }
    }

    // ------------------------------------------------------------------ text helpers

    public static string Fa(int n) => n.ToString(CultureInfo.InvariantCulture).Aggregate(new StringBuilder(), (sb, c) => sb.Append(char.IsDigit(c) ? (char)('۰' + (c - '0')) : c)).ToString();

    public static string Duration(int seconds)
    {
        if (seconds < 60) return Fa(seconds) + " ثانیه";
        if (seconds % 3600 == 0) return Fa(seconds / 3600) + " ساعت";
        if (seconds % 60 == 0) return Fa(seconds / 60) + " دقیقه";
        return Fa(seconds / 60) + " دقیقه و " + Fa(seconds % 60) + " ثانیه";
    }

    private static readonly string[] Months = { "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند" };
    private static readonly string[] Days = { "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه", "شنبه" };

    public static string PersianDate(DateTime d)
    {
        var pc = new PersianCalendar();
        return $"{Days[(int)d.DayOfWeek]} {Fa(pc.GetDayOfMonth(d))} {Months[pc.GetMonth(d) - 1]} {Fa(pc.GetYear(d))}";
    }

    public static string PersianTime(DateTime d) => $"ساعت {Fa(d.Hour)}:{Fa(d.Minute).PadLeft(2, '۰')}";
}

/// <summary>Signal level helpers for end-of-speech detection (16 kHz, 16-bit mono PCM).</summary>
public static class VoicePause
{
    /// <summary>RMS level of a buffer and its duration in milliseconds.</summary>
    public static (double Rms, int Milliseconds) Measure(byte[] buffer, int bytes)
    {
        int samples = bytes / 2;
        if (samples == 0) return (0, 0);
        double sum = 0;
        for (int i = 0; i + 1 < bytes; i += 2)
        {
            short s = (short)(buffer[i] | (buffer[i + 1] << 8));
            sum += (double)s * s;
        }
        return (Math.Sqrt(sum / samples), bytes / 32);
    }

    /// <summary>Speech must be clearly above the room noise (and above a floor for very quiet microphones).</summary>
    public static double Threshold(double noiseFloor) => Math.Max(450, noiseFloor * 3);
}