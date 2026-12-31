using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text.Json;
using Shamsa.Services;
using Vosk;

namespace Shamsa.Desktop.Voice;

internal static class VoiceEngine
{
    private const string ModelName = "vosk-model-small-fa-0.42";
    private const string Digest = "977cb5faa538f3a835ccfd35f5f6d8284b5c450b89c700b9bd4736b66536ad46";
    internal static string Parent { get; set; } = Path.Combine(AppPaths.DataDir, "speech");
    private static string Location => Path.Combine(Parent, ModelName);
    internal static bool Installed => File.Exists(Path.Combine(Location, "am", "final.mdl"));
    private static readonly SemaphoreSlim InstallGate = new(1);
    private static readonly object RecognitionGate = new();
    private static Model? _model;

    internal static async Task InstallAsync(CancellationToken token=default)
    {
        await InstallGate.WaitAsync(token);
        string stage = Path.Combine(Parent, Guid.NewGuid().ToString("N"));
        try
        {
            if (Installed) return;
            Directory.CreateDirectory(stage);
            string archive = Path.Combine(stage, "model.zip");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            using var response = await http.GetAsync($"https://alphacephei.com/vosk/models/{ModelName}.zip", HttpCompletionOption.ResponseHeadersRead,token);
            response.EnsureSuccessStatusCode();
            using (var output = File.Create(archive))
            using (var source = await response.Content.ReadAsStreamAsync())
            {
                byte[] buffer = new byte[65536];
                int count;
                while ((count = await source.ReadAsync(buffer,token)) > 0)
                {
                    if (output.Length + count > 60L * 1024 * 1024) throw new InvalidDataException("حجم بسته نامعتبر است.");
                    await output.WriteAsync(buffer.AsMemory(0, count));
                }
            }
            using (var file = File.OpenRead(archive))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file,token)).Equals(Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("بستهٔ فارسی تأیید نشد.");
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, stage));
            Directory.Move(Path.Combine(stage, ModelName), Location);
        }
        finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } finally { InstallGate.Release(); } }
    }

    /// <summary>A recogniser for a whole recording; it works beside voice commands and must be disposed.</summary>
    internal static VoskRecognizer Recognizer()
    {
        lock (RecognitionGate) _model ??= new Model(Location);
        var rec = new VoskRecognizer(_model, 16000);
        rec.SetWords(true);
        return rec;
    }

    /// <summary>
    /// Persian: free decoding (any sentence, read by <see cref="VoiceIntents"/>). Finglish: the Windows English
    /// recogniser constrained to the command phrases. Returns the text and the average word confidence.
    /// </summary>
    internal static (string Text, double Confidence) Decode(byte[] pcm, VoiceLanguage language, List<VoiceCommand> commands)
    {
        lock (RecognitionGate)
        {
            if (language == VoiceLanguage.Persian)
            {
                _model ??= new Model(Location);
                using var rec = new VoskRecognizer(_model, 16000);
                return Run(rec, pcm);
            }
            var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                ?? throw new InvalidOperationException("بستهٔ گفتار انگلیسی را از تنظیمات زبان ویندوز نصب کنید.");
            using var engine = new SpeechRecognitionEngine(info);
            engine.LoadGrammar(new Grammar(new GrammarBuilder(new Choices(commands.Select(c => c.Phrase).ToArray())) { Culture = info.Culture }));
            using var input = new MemoryStream(pcm);
            engine.SetInputToAudioStream(input, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            var heard = engine.Recognize();
            return heard == null ? ("", 0) : (heard.Text, heard.Confidence);
        }
    }

    /// <summary>
    /// Second Persian pass limited to the known command sentences (Vosk runtime grammar): when free decoding
    /// heard something unclear, this picks the closest real command. Words missing from the model are ignored.
    /// </summary>
    internal static (string Text, double Confidence) DecodeWithGrammar(byte[] pcm, IEnumerable<string> phrases)
    {
        lock (RecognitionGate)
        {
            var list = phrases.Where(p => p.Length > 0).Distinct().Take(1500).Append("[unk]").ToList();
            _model ??= new Model(Location);
            using var rec = new VoskRecognizer(_model, 16000, JsonSerializer.Serialize(list));
            return Run(rec, pcm);
        }
    }

    private static (string, double) Run(VoskRecognizer rec, byte[] pcm)
    {
        rec.SetWords(true);
        rec.AcceptWaveform(pcm, pcm.Length);
        using var result = JsonDocument.Parse(rec.FinalResult());
        string text = result.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        if (!result.RootElement.TryGetProperty("result", out var words) || words.GetArrayLength() == 0) return ("", 0);
        double conf = words.EnumerateArray().Average(w => w.GetProperty("conf").GetDouble());
        return (text.Replace("[unk]", "").Trim(), conf);
    }
}
