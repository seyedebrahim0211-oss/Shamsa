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
    public string? Sha256 { get; init; }
    public string? Preview { get; init; }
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
            double inst = (bytes - _lastBytes) * 1000.0 / Math.Max(1, now - _lastTick);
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
    public long Total => Files.Sum(f => f.Size);
    /// <summary>LocalSend sends plain text as a single text/plain file with the text in "preview".</summary>
    public string? Text => Files is [{ FileType: "text/plain", Preview: { Length: > 0 } p }] ? p : null;
}

/// <summary>
/// Receives files for both the LocalSend server and the browser page: asks the user once per batch, writes to
/// temporary ".part" files, checks size (and SHA-256 when the sender gives it) and only then shows the file.
/// </summary>
internal sealed class ReceiveCoordinator
{
    readonly object _gate = new();
    TransferSession? _active;

    /// <summary>Asks the user; resolves to the folder to save into, or null for "decline". Called off the UI thread.</summary>
    public Func<IncomingRequest, CancellationToken, Task<string?>>? Approve { get; set; }

    public event Action<TransferSession>? SessionStarted;
    public event Action<TransferSession>? SessionFinished;
    public event Action<IncomingRequest>? TextReceived;

    public TransferSession? Active { get { lock (_gate) return _active; } }

    private readonly Dictionary<IPAddress, DateTime> _textTimes = new();

    public async Task<(int Status, PrepareUploadResponse? Body)> PrepareAsync(PrepareUploadRequest req, IPAddress remote, bool viaBrowser, CancellationToken ct)
    {
        if (req.Files.Count is 0 or > TransferProtocol.MaxFiles) return (400, null);
        foreach (var (key, f) in req.Files)
            if (f.Size < 0 || f.Size > TransferProtocol.MaxFileSize || string.IsNullOrEmpty(key) || key.Length > 128 ||
                TransferProtocol.SafeRelativePath(f.FileName) == null) return (400, null);

        var info = req.Info;
        var request = new IncomingRequest(
            string.IsNullOrWhiteSpace(info.Alias) ? "دستگاه ناشناس" : info.Alias.Trim()[..Math.Min(60, info.Alias.Trim().Length)],
            info.DeviceModel, TransferProtocol.NormalizeType(info.DeviceType), remote,
            req.Files.Select(kv => kv.Value with { Id = kv.Key }).ToList(), viaBrowser);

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

        lock (_gate)
        {
            if (_active is { Finished: false } busy)
            {
                if (DateTime.UtcNow - busy.LastActivity < TimeSpan.FromMinutes(3)) return (409, null);
                Abort(busy, TransferState.Failed, "ارتباط قطع شد");
            }
        }

        string? folder = null;
        if (Approve != null)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(TimeSpan.FromMinutes(2));
            try { folder = await Approve(request, wait.Token); }
            catch (OperationCanceledException) { folder = null; }
        }
        if (folder == null) return (403, null);
        Directory.CreateDirectory(folder);

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = request.Files.Select(f => new TransferItem
        {
            Id = f.Id,
            Name = TransferProtocol.SafeRelativePath(f.FileName)!,
            Size = f.Size,
            Sha256 = f.Sha256,
            Preview = f.Preview,
            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
        }).ToList();
        foreach (var item in items) item.Path = TransferProtocol.UniqueTarget(folder, item.Name, reserved);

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
        foreach (var empty in items.Where(i => i.Size == 0))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(empty.Path!)!);
            await File.WriteAllBytesAsync(empty.Path!, [], ct);
            empty.State = TransferState.Done;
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
        if (item.State is TransferState.Running or TransferState.Done) return 409;
        if (length is long l && l != item.Size) return 400;

        item.State = TransferState.Running;
        item.Done = 0;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Cancel.Token);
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
                }
                if (total != item.Size) throw new InvalidDataException("size");
            }
            if (hash != null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                item.State = TransferState.Failed;
                item.Done = 0;
                if (session.Items.All(i => i.State is TransferState.Done or TransferState.Failed)) Complete(session);
                return 422;
            }
            // Name may have been taken while we were receiving.
            if (File.Exists(item.Path)) item.Path = TransferProtocol.UniqueTarget(Path.GetDirectoryName(item.Path!)!, Path.GetFileName(item.Path!));
            File.Move(temp, item.Path!, false);
            item.State = TransferState.Done;
            if (session.Items.All(i => i.State is TransferState.Done or TransferState.Failed)) Complete(session);
            return 200;
        }
        // Kestrel's BadHttpRequestException / connection resets derive from IOException.
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            item.State = TransferState.Failed;
            item.Done = 0;
            if (session.Cancel.IsCancellationRequested) return 409;
            if (session.Items.All(i => i.State is TransferState.Done or TransferState.Failed)) Complete(session);
            return ex is InvalidDataException ? 400 : 500;
        }
        finally { TryDelete(temp); }
    }

    public bool Cancel(string? sessionId, IPAddress? remote)
    {
        TransferSession? s;
        lock (_gate) s = _active;
        if (s == null || s.Id != sessionId || (remote != null && !Equals(remote, s.PeerAddress))) return false;
        Abort(s, TransferState.Cancelled, "فرستنده انتقال را لغو کرد");
        return true;
    }

    /// <summary>Stops the running incoming batch from this PC's side (the "لغو" button).</summary>
    public void CancelActive()
    {
        TransferSession? s;
        lock (_gate) s = _active;
        if (s is { Finished: false }) Abort(s, TransferState.Cancelled, "انتقال لغو شد");
    }

    void Abort(TransferSession s, TransferState state, string message)
    {
        s.Message = message;
        s.State = state;
        try { s.Cancel.Cancel(); } catch (ObjectDisposedException) { }
        SessionFinished?.Invoke(s);
    }

    void Complete(TransferSession s)
    {
        lock (_gate) { if (s.Finished) return; s.State = s.Items.Any(i => i.State == TransferState.Failed) ? TransferState.Failed : TransferState.Done; }
        s.Message = s.State == TransferState.Done ? "همهٔ فایل‌ها دریافت شد" : "برخی فایل‌ها کامل نرسیدند";
        SessionFinished?.Invoke(s);
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
