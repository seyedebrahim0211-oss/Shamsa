using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace Shamsa.Services.Transfer;

internal enum TransferState { Waiting, Running, Done, Failed, Cancelled, Declined }

/// <summary>One file inside a transfer, in either direction. Updated from network threads, read by the UI timer.</summary>
internal sealed class TransferItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required long Size { get; init; }
    public string? Path { get; set; }
    public string? Token { get; set; }
    /// <summary>The upload running for this file, so a sender that lost its connection can take over from it.</summary>
    public CancellationTokenSource? Upload { get; set; }
    public string? Sha256 { get; init; }
    public string? Preview { get; init; }
    public DateTime? ModifiedUtc { get; init; }
    long _done;
    public long Done { get => Interlocked.Read(ref _done); set => Interlocked.Exchange(ref _done, value); }
    public void Add(long n) => Interlocked.Add(ref _done, n);
    public volatile TransferState State = TransferState.Waiting;
}

/// <summary>A batch of files moving between this PC and one device. Same model for sending and receiving.</summary>
internal sealed class TransferSession
{
    public string Id { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    public required bool Incoming { get; init; }
    public required string PeerAlias { get; init; }
    public string? PeerModel { get; init; }
    public string PeerType { get; init; } = "mobile";
    public IPAddress? PeerAddress { get; init; }
    public required IReadOnlyList<TransferItem> Items { get; init; }
    public string? Folder { get; set; }
    public volatile TransferState State = TransferState.Waiting;
    public string? Message { get; set; }
    public CancellationTokenSource Cancel { get; } = new();
    readonly Stopwatch _clock = new();
    long _lastBytes; double _speed; long _lastTick;
    public DateTime LastActivity { get; set; } = DateTime.UtcNow;

    public long Total => Items.Sum(i => i.Size);
    public long Done => Items.Sum(i => i.Done);
    public double Fraction => Total <= 0 ? (State == TransferState.Done ? 1 : 0) : Math.Clamp((double)Done / Total, 0, 1);
    public bool Finished => State is TransferState.Done or TransferState.Failed or TransferState.Cancelled or TransferState.Declined;

    public void Start() { if (!_clock.IsRunning) _clock.Start(); State = TransferState.Running; }

    /// <summary>Smoothed bytes/second; call from a UI timer.</summary>
    public double SampleSpeed()
    {
        long now = _clock.ElapsedMilliseconds, bytes = Done;
        if (now - _lastTick >= 400)
        {
            // A retried file starts from zero again: that is not a negative speed.
            double inst = Math.Max(0, bytes - _lastBytes) * 1000.0 / Math.Max(1, now - _lastTick);
            _speed = _speed <= 0 ? inst : _speed * 0.7 + inst * 0.3;
            _lastBytes = bytes; _lastTick = now;
        }
        return _speed;
    }

    public TimeSpan? Remaining(double speed) => speed > 1 && Total > Done ? TimeSpan.FromSeconds((Total - Done) / speed) : null;
}

/// <summary>What the UI is asked to approve before anything touches the disk.</summary>
internal sealed record IncomingRequest(string Alias, string? Model, string Type, IPAddress Address, IReadOnlyList<FileDto> Files, bool ViaBrowser)
{
    /// <summary>The certificate fingerprint this device has proven to own, or null when it only claims one.</summary>
    public string? Verified { get; init; }
    public long Total => Files.Sum(f => f.Size);
    /// <summary>LocalSend sends plain text as a single text/plain file with the text in "preview".</summary>
    public string? Text => Files is [{ FileType: "text/plain" or "text", Preview: { Length: > 0 } p }] ? p : null;
}

/// <summary>
/// Receives files for both the LocalSend server and the browser page: asks the user once per batch, writes to
/// temporary ".part" files, checks size (and SHA-256 when the sender gives it) and only then shows the file.
/// </summary>
internal sealed class ReceiveCoordinator
{
    readonly object _gate = new();
    TransferSession? _active;
    (IPAddress Address, CancellationTokenSource Stop)? _asking;

    /// <summary>Asks the user; resolves to the folder to save into, or null for "decline". Called off the UI thread.</summary>
    public Func<IncomingRequest, CancellationToken, Task<string?>>? Approve { get; set; }

    public event Action<TransferSession>? SessionStarted;
    public event Action<TransferSession>? SessionFinished;
    public event Action<IncomingRequest>? TextReceived;

    public TransferSession? Active { get { lock (_gate) return _active; } }

    private readonly Dictionary<IPAddress, DateTime> _textTimes = new();

    public async Task<(int Status, PrepareUploadResponse? Body)> PrepareAsync(PrepareUploadRequest req, IPAddress remote, bool viaBrowser, CancellationToken ct, string? verified = null)
    {
        if (req.Files.Count is 0 or > TransferProtocol.MaxFiles) return (400, null);
        foreach (var (key, f) in req.Files)
            if (f.Size < 0 || f.Size > TransferProtocol.MaxFileSize || string.IsNullOrEmpty(key) || key.Length > 128 ||
                TransferProtocol.SafeRelativePath(f.FileName) == null) return (400, null);

        var info = req.Info;
        var request = new IncomingRequest(
            string.IsNullOrWhiteSpace(info.Alias) ? "دستگاه ناشناس" : info.Alias.Trim()[..Math.Min(60, info.Alias.Trim().Length)],
            info.DeviceModel, TransferProtocol.NormalizeType(info.DeviceType), remote,
            req.Files.Select(kv => kv.Value with { Id = kv.Key }).ToList(), viaBrowser) { Verified = verified };

        if (request.Text != null)
        {
            // A message, not a file: show it, nothing is written to disk. Rate-limited per address so a
            // device on the same network cannot flood the screen with messages.
            lock (_textTimes)
            {
                var now = DateTime.UtcNow;
                if (_textTimes.TryGetValue(remote, out var last) && now - last < TimeSpan.FromSeconds(3)) return (429, null);
                if (_textTimes.Count > 256) _textTimes.Clear();
                _textTimes[remote] = now;
            }
            TextReceived?.Invoke(request);
            return (204, null);
        }

        string? folder = null;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            wait.CancelAfter(TimeSpan.FromMinutes(2));
            TransferSession? stalled = null;
            lock (_gate)
            {
                if (_active is { Finished: false } busy)
                {
                    if (DateTime.UtcNow - busy.LastActivity < StallLimit) return (409, null);
                    stalled = busy;
                }
                // One question at a time: a second device must not wipe the first one's request off the screen.
                // The same device asking again (its connection dropped) replaces its own question.
                if (_asking is { } other)
                {
                    if (!other.Address.Equals(remote)) return (409, null);
                    try { other.Stop.Cancel(); } catch (ObjectDisposedException) { }
                }
                _asking = (remote, wait);
            }
            if (stalled != null) Abort(stalled, TransferState.Failed, "ارتباط قطع شد");
            try
            {
                if (Approve != null) folder = await Approve(request, wait.Token);
                // Withdrawn at the very moment it was accepted: there is nobody left to send anything.
                if (wait.IsCancellationRequested) folder = null;
            }
            catch (OperationCanceledException) { folder = null; }
            finally { lock (_gate) if (_asking?.Stop == wait) _asking = null; }
        }
        if (folder == null) return (403, null);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLog.Warn("Receive folder: " + ex.Message);
            Notifier.Show($"پوشهٔ دریافت در دسترس نیست: {folder}. در «انتقال نزدیک ← تنظیمات» پوشهٔ دیگری انتخاب کنید.");
            return (500, null);
        }
        if (FreeSpace(folder) is { } free && free < request.Total + 64L * 1024 * 1024)
        {
            Notifier.Show($"برای {TransferProtocol.Size(request.Total)} فایل از «{request.Alias}» روی درایو مقصد جا نیست (فضای خالی: {TransferProtocol.Size(free)}).");
            return (507, null);
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = request.Files.Select(f => new TransferItem
        {
            Id = f.Id,
            Name = TransferProtocol.SafeRelativePath(f.FileName)!,
            Size = f.Size,
            Sha256 = f.Sha256,
            Preview = f.Preview,
            ModifiedUtc = ParseTime(f.Metadata?.Modified),
            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
        }).ToList();
        foreach (var item in items)
            // A folder that was sent stays as it is; loose files may go to "Images", "Videos", …
            item.Path = TransferProtocol.UniqueTarget(folder, SubfolderFor?.Invoke(item.Name) is { } sub && !item.Name.Contains(Path.DirectorySeparatorChar) ? Path.Combine(sub, item.Name) : item.Name, reserved);

        var session = new TransferSession
        {
            Incoming = true, PeerAlias = request.Alias, PeerModel = request.Model, PeerType = request.Type,
            PeerAddress = remote, Items = items, Folder = folder
        };
        lock (_gate)
        {
            if (_active is { Finished: false }) return (409, null);
            _active = session;
        }
        // Empty files need no upload request.
        try
        {
            foreach (var empty in items.Where(i => i.Size == 0))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(empty.Path!)!);
                await File.WriteAllBytesAsync(empty.Path!, [], ct);
                empty.State = TransferState.Done;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Abort(session, TransferState.Failed, "در پوشهٔ دریافت نوشته نشد"); // otherwise the next sender finds "busy"
            throw;
        }
        session.Start();
        SessionStarted?.Invoke(session);
        if (items.All(i => i.State == TransferState.Done)) { Complete(session); return (204, null); }
        return (200, new PrepareUploadResponse
        {
            SessionId = session.Id,
            Files = items.Where(i => i.State != TransferState.Done).ToDictionary(i => i.Id, i => i.Token!)
        });
    }

    public async Task<int> ReceiveAsync(string? sessionId, string? fileId, string? token, long? length, Stream body, IPAddress remote, CancellationToken ct)
    {
        if (sessionId == null || fileId == null || token == null) return 400;
        TransferSession? session;
        lock (_gate) session = _active;
        if (session == null || session.Id != sessionId || session.Finished) return 409;
        if (!Equals(session.PeerAddress, remote)) return 403;
        var item = session.Items.FirstOrDefault(i => i.Id == fileId);
        if (item == null || item.Token == null || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(item.Token), System.Text.Encoding.ASCII.GetBytes(token))) return 403;
        if (item.State == TransferState.Done) return 409;
        if (length is long l && l != item.Size) return 400;

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Cancel.Token);
        // The sender lost its Wi-Fi and tries again, but the dead connection has not been noticed here yet: end it.
        for (int i = 0; ; i++)
        {
            lock (item)
            {
                if (session.Finished || item.State == TransferState.Done || i >= 50) return 409;
                if (item.Upload == null)
                {
                    item.Upload = cancel;
                    item.State = TransferState.Running;
                    item.Done = 0;
                    break;
                }
                if (i == 0) try { item.Upload.Cancel(); } catch (ObjectDisposedException) { }
            }
            await Task.Delay(100, ct);
        }
        session.LastActivity = DateTime.UtcNow;
        var temp = item.Path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path!)!);
            using var hash = item.Sha256 is { Length: 64 } ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17, true))
            {
                var buffer = new byte[1 << 17];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, cancel.Token)) > 0)
                {
                    total += read;
                    if (total > item.Size) throw new InvalidDataException("size");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel.Token);
                    hash?.AppendData(buffer, 0, read);
                    item.Add(read);
                    session.LastActivity = DateTime.UtcNow;
                    KeepAwake.Touch();
                }
                if (total != item.Size) throw new InvalidDataException("size");
            }
            if (hash != null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                item.State = TransferState.Failed;
                item.Done = 0;
                return 422;
            }
            // Name may have been taken while we were receiving.
            if (File.Exists(item.Path)) item.Path = TransferProtocol.UniqueTarget(Path.GetDirectoryName(item.Path!)!, Path.GetFileName(item.Path!));
            File.Move(temp, item.Path!, false);
            // Photos keep the date they were taken on the phone, so sorting by date still works.
            if (item.ModifiedUtc is { } modified)
                try { File.SetLastWriteTimeUtc(item.Path!, modified); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            item.State = TransferState.Done;
            return 200;
        }
        // Kestrel's BadHttpRequestException / connection resets derive from IOException.
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            item.State = TransferState.Failed;
            item.Done = 0;
            if (session.Cancel.IsCancellationRequested) return 409;
            AppLog.Info($"Receiving {item.Name} stopped: {ex.GetType().Name}");
            return ex is InvalidDataException ? 400 : 500;
        }
        finally
        {
            TryDelete(temp);
            lock (item) item.Upload = null;
            CompleteIfOver(session);
        }
    }

    /// <summary>Folder (inside the receive folder) for a loose file; null = the receive folder itself.</summary>
    public Func<string, string?>? SubfolderFor { get; set; }

    /// <summary>How long a file that broke off may still be sent again before the batch counts as finished.</summary>
    internal static TimeSpan RetryGrace { get; set; } = TimeSpan.FromSeconds(8);

    static bool Over(TransferSession s) => s.Items.All(i => i.State is TransferState.Done or TransferState.Failed);

    void CompleteIfOver(TransferSession s)
    {
        if (s.Finished || !Over(s)) return;
        if (s.Items.All(i => i.State == TransferState.Done)) { Complete(s); return; }
        var seen = s.LastActivity;
        _ = Task.Delay(RetryGrace).ContinueWith(_ => { if (s.LastActivity == seen && Over(s)) Complete(s); }, TaskScheduler.Default);
    }

    public bool Cancel(string? sessionId, IPAddress? remote)
    {
        TransferSession? s;
        lock (_gate)
        {
            // Taken back before anybody answered: the sender has no session number yet.
            if (string.IsNullOrEmpty(sessionId) && _asking is { } asking && asking.Address.Equals(remote))
            {
                try { asking.Stop.Cancel(); } catch (ObjectDisposedException) { }
                return true;
            }
            s = _active;
        }
        if (s == null || s.Finished || s.Id != sessionId || (remote != null && !Equals(remote, s.PeerAddress))) return false;
        // Senders also "cancel" to close a batch in which some files could not be read on their side.
        Abort(s, TransferState.Cancelled, s.Items.Count(i => i.State == TransferState.Done) is var got and > 0
            ? $"فرستنده انتقال را متوقف کرد؛ {TransferProtocol.Fa(got)} فایل از {TransferProtocol.Fa(s.Items.Count)} فایل رسید"
            : "فرستنده انتقال را لغو کرد");
        return true;
    }

    /// <summary>Stops the running incoming batch from this PC's side (the "لغو" button).</summary>
    public void CancelActive()
    {
        TransferSession? s;
        lock (_gate) s = _active;
        if (s is { Finished: false }) Abort(s, TransferState.Cancelled, "انتقال لغو شد");
    }

    /// <summary>How long a silent sender may block others (its Wi-Fi dropped or the app was closed).</summary>
    internal static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(90);

    /// <summary>Ends a transfer whose sender has gone silent, so the window does not wait for ever.</summary>
    internal void ExpireStalled(DateTime utcNow)
    {
        TransferSession? s;
        lock (_gate) s = _active;
        if (s is { Finished: false } && utcNow - s.LastActivity > StallLimit) Abort(s, TransferState.Failed, "ارتباط با فرستنده قطع شد");
    }

    static long? FreeSpace(string folder)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root && !root.StartsWith(@"\\") ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    static DateTime? ParseTime(string? text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
        && t.Year >= 1980 && t <= DateTime.UtcNow.AddDays(1) ? t : null;

    void Abort(TransferSession s, TransferState state, string message)
    {
        lock (_gate)
        {
            if (s.Finished) return;
            s.Message = message;
            s.State = state;
        }
        try { s.Cancel.Cancel(); } catch (ObjectDisposedException) { }
        SessionFinished?.Invoke(s);
    }

    void Complete(TransferSession s)
    {
        lock (_gate)
        {
            if (s.Finished) return;
            bool failed = s.Items.Any(i => i.State == TransferState.Failed);
            // The message goes first: the UI timer reads both as soon as the state says "finished".
            s.Message = failed ? "برخی فایل‌ها کامل نرسیدند" : "همهٔ فایل‌ها دریافت شد";
            s.State = failed ? TransferState.Failed : TransferState.Done;
        }
        SessionFinished?.Invoke(s);
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
