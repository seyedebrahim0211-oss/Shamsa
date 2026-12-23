using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Shamsa.Desktop.Personalize;
using Shamsa.FolderStudio;
using Shamsa.Recording;
using Shamsa.Services;
using Shamsa.Services.Transfer;
using StudioUi = Shamsa.Desktop.Widgets.StudioUi;

namespace Shamsa.Desktop;

/// <summary>
/// All settings in one file, for a new PC or after reinstalling Windows. Left out on purpose: the receive PIN and the
/// trusted devices (they decide who may write to this PC), the network identity, and downloaded engines.
/// </summary>
public static class SettingsTransfer
{
    public const string Extension = ".negarbackup";
    private const int FormatVersion = 1;
    private const long MaxJson = 20L << 20, MaxPackage = 256L << 20, MaxTotal = 1L << 30;
    private static readonly string[] JsonFiles = { "settings.json", "desktop.json", "recorder.json", "folder-studio.json", "transfer.json" };
    private const string Theme = "theme.negar", Info = "backup.json", Themes = "mythemes/";

    public sealed record Header(int Version, string App, DateTime CreatedUtc, string Profile);

    /// <summary>A checked backup, unpacked into memory and a temporary folder.</summary>
    public sealed class Package : IDisposable
    {
        public required Header Header { get; init; }
        internal Dictionary<string, string> Json { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<string> Themes { get; } = new();
        internal string? Theme { get; set; }
        internal string Folder { get; init; } = "";
        public bool HasTheme => Theme != null;
        public void Dispose() { try { Directory.Delete(Folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ------------------------------------------------------------------ writing

    /// <param name="theme">Adds wallpaper, colours and icons of Windows.</param>
    public static void Export(string target, bool theme = true)
    {
        string tmp = target + ".tmp", themeFile = Path.Combine(Path.GetTempPath(), "negar-" + Guid.NewGuid().ToString("N") + ".negar");
        try
        {
            using (var zip = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
            {
                void Text(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
                Text(Info, JsonSerializer.Serialize(new Header(FormatVersion, UpdateService.CurrentVersion.ToString(3), DateTime.UtcNow, Profile)));
                foreach (var name in JsonFiles)
                {
                    string file = Path.Combine(AppPaths.DataDir, name);
                    if (!File.Exists(file)) continue;
                    var node = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
                    if (node == null) continue;
                    if (name == "transfer.json") { node.Remove(nameof(TransferSettings.ReceivePin)); node.Remove(nameof(TransferSettings.Trusted)); }
                    if (name == "folder-studio.json") node.Remove(nameof(FolderStudioData.History));
                    Text(name, node.ToJsonString());
                }
                if (Directory.Exists(MyThemes.Dir))
                    foreach (var file in Directory.GetFiles(MyThemes.Dir, "*" + ThemePackage.Extension)) zip.CreateEntryFromFile(file, Themes + Path.GetFileName(file), CompressionLevel.NoCompression);
                if (theme)
                {
                    ThemePackage.Export(themeFile, "پشتیبان");
                    zip.CreateEntryFromFile(themeFile, Theme, CompressionLevel.NoCompression);
                }
            }
            File.Move(tmp, target, overwrite: true);
        }
        finally
        {
            foreach (var f in new[] { tmp, themeFile }) try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Reads and checks everything first: nothing is changed by a damaged file.</summary>
    public static Package Open(string file)
    {
        string folder = Directory.CreateTempSubdirectory("negar-backup-").FullName;
        try
        {
            using var zip = ZipFile.OpenRead(file);
            long total = 0;
            byte[] Read(ZipArchiveEntry e, long max)
            {
                using var source = e.Open();
                using var target = new MemoryStream();
                var buffer = new byte[81920];
                for (int n; (n = source.Read(buffer)) > 0;) // counts the real bytes: the size in a zip header can lie
                {
                    total += n;
                    if (target.Length + n > max || total > MaxTotal) throw new InvalidDataException("محتوای فایل پشتیبان بیش از حد بزرگ است.");
                    target.Write(buffer, 0, n);
                }
                return target.ToArray();
            }
            string Text(ZipArchiveEntry e) => System.Text.Encoding.UTF8.GetString(Read(e, MaxJson)).TrimStart('\uFEFF');

            var info = zip.GetEntry(Info) ?? throw new InvalidDataException("این فایل پشتیبان نگارخانه نیست.");
            var header = JsonSerializer.Deserialize<Header>(Text(info)) ?? throw new InvalidDataException("فایل پشتیبان خوانا نیست.");
            if (header.Version > FormatVersion) throw new InvalidDataException("این پشتیبان با نسخهٔ تازه‌تری از نگارخانه ساخته شده است؛ اول برنامه را به‌روز کن.");
            var package = new Package { Header = header, Folder = folder };
            foreach (var name in JsonFiles)
            {
                if (zip.GetEntry(name) is not { } entry) continue;
                if (JsonNode.Parse(Text(entry)) is not JsonObject node) throw new InvalidDataException($"{name} در فایل پشتیبان خراب است.");
                Rebase(node, header.Profile, Profile);
                string json = node.ToJsonString();
                Check(name, json);
                package.Json[name] = json;
            }
            if (package.Json.Count == 0) throw new InvalidDataException("در این فایل تنظیماتی نیست.");
            foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(Themes, StringComparison.Ordinal) && e.Name.EndsWith(ThemePackage.Extension, StringComparison.OrdinalIgnoreCase)).Take(100))
            {
                string target = Path.Combine(folder, Path.GetFileName(e.Name)); // the bare name: a path inside the zip leads nowhere else
                File.WriteAllBytes(target, Read(e, MaxPackage));
                package.Themes.Add(target);
            }
            if (zip.GetEntry(Theme) is { } look)
            {
                package.Theme = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "look")).FullName, Theme);
                File.WriteAllBytes(package.Theme, Read(look, MaxPackage));
            }
            return package;
        }
        catch (Exception ex)
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
            if (ex is JsonException) throw new InvalidDataException("فایل پشتیبان خراب است.", ex);
            throw;
        }
    }

    private static void Check(string name, string json)
    {
        object? parsed = name switch
        {
            "settings.json" => JsonSerializer.Deserialize<AppSettings>(json),
            "desktop.json" => JsonSerializer.Deserialize<DesktopSettings>(json, DesktopSettingsStore.Json),
            "recorder.json" => JsonSerializer.Deserialize<RecorderSettings>(json),
            "folder-studio.json" => JsonSerializer.Deserialize<FolderStudioData>(json),
            _ => JsonSerializer.Deserialize<TransferSettings>(json)
        };
        if (parsed == null) throw new InvalidDataException($"{name} در فایل پشتیبان خراب است.");
    }

    /// <summary>C:\Users\old\Pictures → C:\Users\new\Pictures, wherever a path stands in the settings.</summary>
    internal static void Rebase(JsonNode node, string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;
        bool Change(JsonNode? value, out string? changed)
        {
            changed = null;
            if (value is not JsonValue v || !v.TryGetValue(out string? s) || !s.StartsWith(from, StringComparison.OrdinalIgnoreCase)) return false;
            if (s.Length > from.Length && s[from.Length] is not ('\\' or '/')) return false; // C:\Users\ali is not C:\Users\alireza
            changed = to + s[from.Length..];
            return true;
        }
        if (node is JsonObject o)
        {
            foreach (var key in o.Select(p => p.Key).ToList())
                if (Change(o[key], out var changed)) o[key] = changed;
                else if (o[key] is { } child) Rebase(child, from, to);
        }
        else if (node is JsonArray a)
        {
            for (int i = 0; i < a.Count; i++)
                if (Change(a[i], out var changed)) a[i] = changed;
                else if (a[i] is { } child) Rebase(child, from, to);
        }
    }

    // ------------------------------------------------------------------ putting back

    /// <summary>Applies a backup to the running app. The present settings are saved among the automatic backups first.</summary>
    /// <returns>What could not be applied (empty = everything worked).</returns>
    public static List<string> Restore(Package p, bool theme)
    {
        if (SettingsBackups.Create("پیش از بازگردانی از فایل") == null) throw new IOException("از تنظیمات فعلی پشتیبان گرفته نشد؛ چیزی تغییر نکرد.");
        var errors = new List<string>();
        void Try(string what, Action act) { try { act(); } catch (Exception ex) { AppLog.Warn($"Restoring {what}: {ex.Message}"); errors.Add(what); } }
        // Through the stores, not only as files: otherwise the running app would write its old settings back on exit.
        void Put(string name, string what, Action<string> use) { if (p.Json.TryGetValue(name, out var json)) Try(what, () => use(json)); }
        void Write(string name, string json) => File.WriteAllText(Path.Combine(AppPaths.DataDir, name), json);

        Put("settings.json", "تنظیمات برنامه", json =>
        {
            Write("settings.json", json);
            SettingsService.Load();
            SettingsService.Save();
            if (Application.Current != null) ThemeService.Apply(SettingsService.Current);
        });
        Put("recorder.json", "ضبط صفحه", json => { Write("recorder.json", json); RecorderSettingsStore.Load(); RecorderSettingsStore.Save(); });
        Put("folder-studio.json", "استودیو پوشه", FolderStudioStore.Merge);
        Put("transfer.json", "انتقال نزدیک", json =>
        {
            var t = JsonSerializer.Deserialize<TransferSettings>(json)!;
            TransferSettings.Update(mine =>
            {
                if (!string.IsNullOrWhiteSpace(t.SaveFolder)) mine.SaveFolder = t.SaveFolder;
                mine.AlwaysOn = t.AlwaysOn; mine.OpenFolderWhenDone = t.OpenFolderWhenDone; mine.CopyWhenDone = t.CopyWhenDone; mine.SortByKind = t.SortByKind;
                mine.HotkeyModifiers = t.HotkeyModifiers; mine.HotkeyKey = t.HotkeyKey;
                // The default name contains the name of the old PC.
                if (!string.IsNullOrWhiteSpace(t.Alias) && !t.Alias.StartsWith("نگارخانه · ", StringComparison.Ordinal)) mine.Alias = t.Alias;
            });
            if (Application.Current is { } app) { TransferHub.ApplyBackgroundSetting(); app.Dispatcher.BeginInvoke(() => TransferShortcut.Apply()); } // shortcuts belong to the UI thread
        });
        foreach (var file in p.Themes)
            Try("تم‌های من", () =>
            {
                Directory.CreateDirectory(MyThemes.Dir);
                string target = Path.Combine(MyThemes.Dir, Path.GetFileName(file));
                if (!File.Exists(target)) File.Copy(file, target);
            });
        if (theme && p.Theme != null)
            Try("ظاهر ویندوز", () =>
            {
                var (m, folder) = ThemePackage.Open(p.Theme);
                errors.AddRange(ThemePackage.Apply(m, folder, includeDesktopSettings: false));
            });
        Put("desktop.json", "دسکتاپ", json => DesktopSettingsStore.Save(JsonSerializer.Deserialize<DesktopSettings>(json, DesktopSettingsStore.Json)!));
        AppLog.Info($"Settings restored from a file of {p.Header.CreatedUtc:u}; problems: {errors.Count}");
        return errors;
    }

    // ------------------------------------------------------------------ settings card

    public static FrameworkElement Card()
    {
        var root = new StackPanel();
        root.Children.Add(StudioUi.Title("پشتیبان و انتقال همهٔ تنظیمات"));
        root.Children.Add(StudioUi.Muted("همهٔ تنظیمات برنامه، منوها، ویجت‌ها و یادداشت‌هایشان، داک، ضبط صفحه، تم‌ها و ظاهر ویندوز در یک فایل؛ برای رایانهٔ تازه یا بعد از نصب دوبارهٔ ویندوز. چون یادداشت‌ها و مسیر پوشه‌هایت هم داخلش هست، آن را برای دیگران نفرست. رمز دریافت و دستگاه‌های مورد اعتماد برای امنیت در فایل نمی‌آیند."));
        var status = StudioUi.Muted("");
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(StudioUi.Button("ذخیرهٔ پشتیبان در یک فایل…", () =>
        {
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "پشتیبان نگارخانه|*" + Extension, FileName = "Negarkhaneh-" + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + Extension };
            if (d.ShowDialog() != true) return;
            try { Export(d.FileName); status.Text = "پشتیبان ذخیره شد ✓  " + Path.GetFileName(d.FileName); }
            catch (Exception ex) { AppLog.Warn("Backup file: " + ex); status.Text = "پشتیبان ذخیره نشد: " + ex.Message; }
        }, "AccentButton"));
        buttons.Children.Add(StudioUi.Button("بازگردانی از فایل…", () =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "پشتیبان نگارخانه|*" + Extension };
            if (d.ShowDialog() != true) return;
            try
            {
                using var p = Open(d.FileName);
                var when = p.Header.CreatedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm", new System.Globalization.CultureInfo("fa-IR"));
                var answer = MessageBox.Show($"پشتیبان {when} (نسخهٔ {p.Header.App}) جای تنظیمات فعلی را بگیرد؟\n\nفقط فایلی را برگردان که خودت ساخته‌ای. از وضعیت فعلی خودکار پشتیبان گرفته می‌شود.\n\n" +
                    (p.HasTheme ? "بله: تنظیمات برنامه و ظاهر ویندوز (پس‌زمینه، رنگ، آیکون‌ها)\nخیر: فقط تنظیمات برنامه" : ""), "نگارخانه", p.HasTheme ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No or MessageBoxResult.OK)) return;
                var errors = Restore(p, theme: answer == MessageBoxResult.Yes);
                status.Text = errors.Count == 0 ? "تنظیمات برگشت ✓ برای دیدن همهٔ تغییرها نگارخانه را یک بار ببند و باز کن."
                    : "تنظیمات برگشت، جز این موارد: " + string.Join("، ", errors);
            }
            catch (Exception ex) { AppLog.Warn("Restore file: " + ex); status.Text = "بازگردانی نشد: " + ex.Message; }
        }));
        root.Children.Add(buttons);
        root.Children.Add(status);
        return StudioUi.Card(root);
    }
}
