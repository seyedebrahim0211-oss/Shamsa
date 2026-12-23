using System.Text.Json;

namespace Shamsa.Services;

public sealed class CompressionSettings
{
    /// <summary>0=کیفیت بالا، 1=متعادل (پیشنهادی)، 2=کم‌حجم (تلگرام/وب)، 3=حداکثر فشرده‌سازی، 4=دستی</summary>
    public int Preset { get; set; } = 1;
    /// <summary>15..95 (کیفیت دلخواه تصویر و ویدیو)</summary>
    public int QualityPercent { get; set; } = 75;
    /// <summary>0=ابعاد اصلی، 1=1920px، 2=1280px، 3=1024px، 4=720px، 5=75%، 6=50%، 7=854px (480p)، 8=512px</summary>
    public int ResolutionMode { get; set; } = 2;
    /// <summary>0=هوشمند، 1=WEBP، 2=JPG، 3=حفظ فرمت اصلی</summary>
    public int ImageFormatMode { get; set; } = 0;
    /// <summary>0=خودکار (کیفیت ثابت)، یا سقف مگابایت ویدیو (10, 25, 50, 100)</summary>
    public int TargetVideoSizeMb { get; set; } = 0;
    /// <summary>0=H.264 (سازگار با همه‌جا)، 1=H.265/HEVC (هم‌کیفیت با حجم کمتر)</summary>
    public int VideoCodec { get; set; } = 0;
    /// <summary>خروجی کم‌حجم‌سازی صدا: 0=MP3، 1=M4A (AAC)، 2=Opus</summary>
    public int AudioFormatMode { get; set; } = 0;
    /// <summary>0=خودکار از روی کیفیت؛ در غیر این صورت بیت‌ریت ثابت صدا (kbps)</summary>
    public int AudioKbps { get; set; } = 0;
    /// <summary>کم‌حجم‌سازی PDF و فایل‌های آفیس: 0=کیفیت چاپ، 1=متعادل، 2=حداکثر</summary>
    public int DocumentLevel { get; set; } = 1;
    /// <summary>برش کادر به نسبت ثابت پیش از تغییر اندازه: 0=حفظ، 1=9:16 (استوری)، 2=4:5 (پست)، 3=1:1، 4=16:9</summary>
    public int AspectMode { get; set; } = 0;

    /// <summary>
    /// Encoder chosen for this run (h264_nvenc, hevc_qsv, …); set by the converter after probing the GPU,
    /// never saved. Null = software x264/x265.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? HardwareEncoder { get; set; }

    /// <summary>Below 1 for the second run after a file came out larger than the size limit; never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double BitrateScale { get; set; } = 1;

    /// <summary>The size limit also holds for sound files (Eitaa, WhatsApp); set by presets, never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LimitAudio { get; set; }

    /// <summary>A step in the middle of a workflow: almost lossless and quick, a later step decides the quality. Never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Intermediate { get; set; }

    /// <summary>Size of the original when the input is a larger working copy of it; 0 = the input itself. Never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long SourceBytes { get; set; }

    /// <summary>Room below the size limit for something that is added afterwards (the cover); never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long ReserveBytes { get; set; }

    /// <summary>The sound does not fit into the new container and has to be encoded; never saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EncodeAudio { get; set; }

    /// <summary>Audio bitrate that keeps a sound file of this length below the limit, never above the chosen one.</summary>
    public int AudioKbpsFor(double seconds)
    {
        int kbps = EffectiveAudioKbps;
        if (!LimitAudio || TargetVideoSizeMb <= 0 || seconds <= 1) return kbps;
        return Math.Clamp((int)(TargetVideoSizeMb * 1048576L * 8 * 0.97 / seconds / 1000), 24, Math.Max(24, kbps));
    }

    public int EffectiveVideoCrf => Math.Clamp((int)Math.Round(38.0 - (QualityPercent - 15) * (18.0 / 80.0)), 18, 38);
    public int EffectiveAudioKbps => AudioKbps > 0
        ? Math.Clamp(AudioKbps, 24, 320)
        : QualityPercent >= 82 ? 192 : QualityPercent >= 68 ? 128 : QualityPercent >= 50 ? 96 : 64;

    public CompressionSettings Clone() => (CompressionSettings)MemberwiseClone();
    public int EffectiveJpgQ => Math.Clamp((int)Math.Round(16.0 - (QualityPercent - 15) * (14.0 / 80.0)), 2, 18);

    public void ApplyPreset(int preset)
    {
        Preset = Math.Clamp(preset, 0, 4);
        switch (Preset)
        {
            case 0: QualityPercent = 88; break;
            case 1: QualityPercent = 75; break;
            case 2: QualityPercent = 60; break;
            case 3: QualityPercent = 42; break;
        }
    }
}

/// <summary>A named compression recipe made by the user. Kind: 0=همه، 1=ویدیو، 2=تصویر، 3=صدا.</summary>
public sealed class CustomPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "پریست من";
    public string Icon { get; set; } = "⭐";
    public int Kind { get; set; } = 1;
    public CompressionSettings Settings { get; set; } = new();

    public CustomPreset Clone() => new() { Id = Id, Name = Name, Icon = Icon, Kind = Kind, Settings = Settings.Clone() };
}

public sealed class AppSettings
{
    public int SettingsVersion { get; set; } = 6;
    /// <summary>PersianTurquoise, LapisGlass, EmeraldGlass, AmethystGlass</summary>
    public string ThemeId { get; set; } = "PersianTurquoise";
    /// <summary>Main window sidebar shown as icons only (remembered between runs).</summary>
    public bool HubSidebarCollapsed { get; set; }
    /// <summary>Custom accent in #RRGGBB format; empty = palette default.</summary>
    public string ThemeAccentHex { get; set; } = string.Empty;
    /// <summary>Opacity of layered glass cards, 45..97 percent.</summary>
    public int GlassOpacityPercent { get; set; } = 83;
    /// <summary>Use gradients and surface highlights; disabling reduces effects on slower PCs.</summary>
    public bool GlassEffectsEnabled { get; set; } = true;
    /// <summary>Explore the first 100 local entries, show at most six media previews.</summary>
    public bool FolderPreviewEnabled { get; set; } = true;
    /// <summary>Automatic release checks do not install or run downloaded executables.</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>Stage the verified installer in the background.</summary>
    public bool AutoDownloadUpdates { get; set; } = true;
    /// <summary>Smart install: silently install a verified update once the PC has been idle (no input) and Shamsa is not busy.</summary>
    public bool AutoInstallWhenIdle { get; set; } = false;
    /// <summary>Version the user chose to skip (e.g. "3.0.1"); empty = none.</summary>
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    public bool HoverPreviewEnabled { get; set; } = true;
    public bool PreviewImages { get; set; } = true;
    /// <summary>First-page previews of Word, Excel, PowerPoint, PDF, OpenDocument and text files.</summary>
    public bool PreviewDocuments { get; set; } = true;

    // ---- large glass folder preview
    /// <summary>0 = icon grid, 1 = gallery (media mosaic + grid), 2 = detailed list.</summary>
    public int FolderPreviewStyle { get; set; } = 1;
    public int FolderPreviewWidth { get; set; } = 640;      // 380..1000 DIP
    public int FolderPreviewTileSize { get; set; } = 96;    // 64..170 DIP
    public int FolderPreviewMaxItems { get; set; } = 24;    // 6..60
    public string FolderPreviewTintHex { get; set; } = "#0B1324";
    public int FolderPreviewTintOpacity { get; set; } = 58; // 10..95 percent
    public int FolderPreviewCornerRadius { get; set; } = 12; // tile corners 0..24
    public bool FolderPreviewShowNames { get; set; } = true;
    /// <summary>0 = folders first then name, 1 = newest first, 2 = by type.</summary>
    public int FolderPreviewSort { get; set; } = 0;
    public bool FolderPreviewZoomAnimation { get; set; } = true;
    public bool SmartScrub { get; set; } = true;
    public int HoverDelayMs { get; set; } = 140;
    public int PreviewSize { get; set; } = 1; // 0 = کوچک، 1 = متوسط، 2 = بزرگ (نگهداری برای سازگاری)
    public int PreviewMaxSidePx { get; set; } = 320; // 150..560 پیکسل (ابعاد قابل کوچک/بزرگ کردن)

    public bool DonutEnabled { get; set; } = true;
    public bool DonutAnimations { get; set; } = true;
    public bool DonutShortcutEnabled { get; set; } = true;
    public uint DonutShortcutModifiers { get; set; } = 0x0001; // MOD_ALT
    public int DonutShortcutKey { get; set; } = 0x51;          // VK_Q (Alt + Q)
    public bool MoveOriginalsToRecycleBin { get; set; }

    // ---- look of the radial menu (ids in Views/DonutLook.cs; unknown ids fall back to the first one)
    public string DonutStyle { get; set; } = "negar";
    public string DonutShape { get; set; } = "circle";
    public string DonutOpening { get; set; } = "pop";
    /// <summary>Own highlight colour in #RRGGBB; empty = the style's.</summary>
    public string DonutAccentHex { get; set; } = string.Empty;
    public int DonutSizePercent { get; set; } = 100;     // 80..140
    public int DonutOpacityPercent { get; set; } = 100;  // 20..100, background only
    public bool DonutShowRing { get; set; } = true;
    public bool DonutGlow { get; set; } = true;

    /// <summary>The shortcut opens a ring of apps when no file is selected or under the pointer.</summary>
    public bool QuickAppsEnabled { get; set; } = true;
    /// <summary>Null = the default apps (nothing changed yet).</summary>
    public List<QuickApp>? QuickApps { get; set; }
    /// <summary>Rings that belong to one program. Null = the built-in ones.</summary>
    public List<ProgramRing>? ProgramRings { get; set; }

    public CompressionSettings Compression { get; set; } = new();
    /// <summary>User-made compression presets shown in the radial menu (compress:u.&lt;id&gt;).</summary>
    public List<CustomPreset> CustomPresets { get; set; } = new();
    /// <summary>Several tools run as one. Null = the built-in ones.</summary>
    public List<MediaWorkflow>? Workflows { get; set; }
    /// <summary>Use NVENC / Quick Sync / AMF when the GPU supports it (falls back to the CPU on any failure).</summary>
    public bool HardwareEncoding { get; set; } = true;
    /// <summary>Optional HTTPS mirror holding update.json and the release files (for networks where GitHub is slow or blocked).</summary>
    public string UpdateMirrorUrl { get; set; } = string.Empty;
    /// <summary>"Negarkhaneh" submenu on video, audio, image and PDF files in Explorer's right-click menu.</summary>
    public bool ExplorerMenuEnabled { get; set; } = true;
    public string WatermarkText { get; set; } = string.Empty;
    public string WatermarkImagePath { get; set; } = string.Empty;
    /// <summary>0=بالا چپ، 1=بالا راست، 2=پایین چپ، 3=پایین راست، 4=وسط، 5=دلخواه (جای لوگو و متن جداگانه با موس)</summary>
    public int WatermarkPosition { get; set; } = 3;
    public int WatermarkOpacity { get; set; } = 80;
    /// <summary>Logo width / text height as a percentage of the frame width.</summary>
    public int WatermarkSizePercent { get; set; } = 16;
    /// <summary>Free placement (position 5): 0..1 across the free space inside the safe margin; 0.5 = centre.</summary>
    public double WatermarkLogoX { get; set; } = 1;
    public double WatermarkLogoY { get; set; } = 1;
    public double WatermarkTextX { get; set; } = 1;
    public double WatermarkTextY { get; set; } = 0.86;
    /// <summary>Text height as a percentage of the frame width (0 = follow the logo size).</summary>
    public int WatermarkTextSizePercent { get; set; } = 0;
    public string WatermarkTextColorHex { get; set; } = "#FFFFFF";
    public bool WatermarkShadow { get; set; } = true;
    /// <summary>The media engines (FFmpeg, VLC) have been offered once after installation.</summary>
    public bool EnginesOffered { get; set; }

    /// <summary>The in-app visual tour has been shown once (opened automatically on first run).</summary>
    public bool TourSeen { get; set; }
    public int SubtitleFontSize { get; set; } = 22;
    public string SubtitleColorHex { get; set; } = "#FFFFFF";

    public bool AutoOrganizeEnabled { get; set; }
    public string AutoOrganizeFolder { get; set; } = string.Empty;

    public string LastOrganizerFolder { get; set; } = string.Empty;
    public string LastRenameFolder { get; set; } = string.Empty;

    public bool HasSeenGuide { get; set; } = false;
    public List<string> ShelfItems { get; set; } = new();
}

/// <summary>Persists user preferences to %LocalAppData%\Shamsa\settings.json.</summary>
public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string SettingsFile => Path.Combine(AppPaths.DataDir, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    /// <summary>Raised (on the caller's thread) after settings are saved.</summary>
    public static event Action? Changed;

    private static double Clamp01(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0.5;

    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOptions);
                if (loaded != null)
                {
                    if (loaded.SettingsVersion < 2)
                    {
                        if (loaded.HoverDelayMs >= 300) loaded.HoverDelayMs = 140;
                    }
                    if (loaded.SettingsVersion < 3)
                    {
                        loaded.PreviewMaxSidePx = loaded.PreviewSize switch
                        {
                            0 => 240,
                            2 => 440,
                            _ => 320
                        };
                        loaded.SettingsVersion = 3;
                    }
                    if (loaded.SettingsVersion < 4) loaded.SettingsVersion = 4;
                    if (loaded.SettingsVersion < 5) loaded.SettingsVersion = 5;
                    if (loaded.SettingsVersion < 6)
                    {
                        // 3.0: background download of verified updates is on by default; installing stays opt-in.
                        loaded.AutoDownloadUpdates = true;
                        loaded.PreviewDocuments = true;
                        loaded.SettingsVersion = 6;
                    }
                    loaded.FolderPreviewStyle = Math.Clamp(loaded.FolderPreviewStyle, 0, 2);
                    loaded.FolderPreviewWidth = Math.Clamp(loaded.FolderPreviewWidth, 380, 1000);
                    loaded.FolderPreviewTileSize = Math.Clamp(loaded.FolderPreviewTileSize, 64, 170);
                    loaded.FolderPreviewMaxItems = Math.Clamp(loaded.FolderPreviewMaxItems, 6, 60);
                    loaded.FolderPreviewTintOpacity = Math.Clamp(loaded.FolderPreviewTintOpacity, 10, 95);
                    loaded.FolderPreviewCornerRadius = Math.Clamp(loaded.FolderPreviewCornerRadius, 0, 24);
                    loaded.FolderPreviewSort = Math.Clamp(loaded.FolderPreviewSort, 0, 2);
                    if (!ThemeService.TryParseAccent(loaded.FolderPreviewTintHex, out _)) loaded.FolderPreviewTintHex = "#0B1324";
                    loaded.SkippedUpdateVersion ??= string.Empty;
                    loaded.ThemeId = ThemeService.IsKnownTheme(loaded.ThemeId) ? loaded.ThemeId : "PersianTurquoise";
                    loaded.GlassOpacityPercent = Math.Clamp(loaded.GlassOpacityPercent, 45, 97);
                    loaded.ThemeAccentHex = ThemeService.TryParseAccent(loaded.ThemeAccentHex, out _) ? loaded.ThemeAccentHex : string.Empty;
                    loaded.HoverDelayMs = Math.Clamp(loaded.HoverDelayMs, 40, 2000);
                    loaded.PreviewSize = Math.Clamp(loaded.PreviewSize, 0, 2);
                    loaded.PreviewMaxSidePx = Math.Clamp(loaded.PreviewMaxSidePx <= 0 ? 320 : loaded.PreviewMaxSidePx, 150, 560);
                    loaded.Compression ??= new CompressionSettings();
                    loaded.Compression.QualityPercent = Math.Clamp(loaded.Compression.QualityPercent, 15, 95);
                    loaded.Compression.ResolutionMode = Math.Clamp(loaded.Compression.ResolutionMode, 0, 10);
                    loaded.Compression.AspectMode = Math.Clamp(loaded.Compression.AspectMode, 0, 4);
                    loaded.CustomPresets = (loaded.CustomPresets ?? new()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
                        .Select(p => { p.Settings ??= new CompressionSettings(); return p; }).ToList();
                    loaded.DonutAccentHex = ThemeService.TryParseAccent(loaded.DonutAccentHex, out _) ? loaded.DonutAccentHex : string.Empty;
                    loaded.DonutSizePercent = Math.Clamp(loaded.DonutSizePercent, 80, 140);
                    loaded.DonutOpacityPercent = Math.Clamp(loaded.DonutOpacityPercent, 20, 100);
                    if (loaded.QuickApps != null) loaded.QuickApps = Services.QuickApps.Clean(loaded.QuickApps);
                    if (loaded.ProgramRings != null) loaded.ProgramRings = Services.ProgramRings.Clean(loaded.ProgramRings);
                    if (loaded.Workflows != null) loaded.Workflows = MediaWorkflows.Clean(loaded.Workflows);
                    loaded.UpdateMirrorUrl ??= string.Empty;
                    loaded.WatermarkText ??= string.Empty;
                    loaded.WatermarkImagePath ??= string.Empty;
                    loaded.WatermarkPosition = Math.Clamp(loaded.WatermarkPosition, 0, 5);
        loaded.WatermarkLogoX = Clamp01(loaded.WatermarkLogoX);
        loaded.WatermarkLogoY = Clamp01(loaded.WatermarkLogoY);
        loaded.WatermarkTextX = Clamp01(loaded.WatermarkTextX);
        loaded.WatermarkTextY = Clamp01(loaded.WatermarkTextY);
        loaded.WatermarkTextSizePercent = loaded.WatermarkTextSizePercent == 0 ? 0 : Math.Clamp(loaded.WatermarkTextSizePercent, 4, 50);
        if (!Shamsa.Services.ConverterService.IsHexColor(loaded.WatermarkTextColorHex)) loaded.WatermarkTextColorHex = "#FFFFFF";
                    loaded.WatermarkOpacity = Math.Clamp(loaded.WatermarkOpacity, 10, 100);
                    loaded.WatermarkSizePercent = Math.Clamp(loaded.WatermarkSizePercent, 4, 50);
                    loaded.SubtitleFontSize = Math.Clamp(loaded.SubtitleFontSize, 12, 48);
                    if (!ThemeService.TryParseAccent(loaded.SubtitleColorHex, out _)) loaded.SubtitleColorHex = "#FFFFFF";
                    loaded.Compression.ImageFormatMode = Math.Clamp(loaded.Compression.ImageFormatMode, 0, 3);
                    loaded.Compression.Preset = Math.Clamp(loaded.Compression.Preset, 0, 4);
                    loaded.ShelfItems ??= new List<string>();
                    Current = loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to load settings; using defaults", ex);
            Current = new AppSettings();
        }

        if (string.IsNullOrWhiteSpace(Current.AutoOrganizeFolder))
            Current.AutoOrganizeFolder = NativeMethods.GetDownloadsFolder();
    }

    public static void Save()
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                string tmp = SettingsFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOptions));
                File.Move(tmp, SettingsFile, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to save settings", ex);
        }

        Changed?.Invoke();
    }

    public static void Update(Action<AppSettings> change)
    {
        change(Current);
        Save();
    }
}
