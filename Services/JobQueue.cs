namespace Shamsa.Services;

public enum JobState { Queued, Running, Done, Failed, Cancelled }

/// <summary>One conversion request (an action on a set of files) in the media job queue.</summary>
public sealed class MediaJob
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<ConversionResult> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal MediaJob(string action, IReadOnlyList<string> files, string? secret)
    {
        Action = action;
        Files = files;
        Secret = secret;
        Label = ConverterService.ActionLabel(action);
    }

    public int Id { get; internal init; }
    public string Action { get; }
    public string Label { get; }
    public IReadOnlyList<string> Files { get; }
    /// <summary>Password or page list for PDF tools; memory only, never written anywhere.</summary>
    internal string? Secret { get; }
    public JobState State { get; internal set; } = JobState.Queued;
    /// <summary>0..1 over the whole job.</summary>
    public double Progress { get; internal set; }
    public int FileIndex { get; internal set; }
    public int FileCount { get; internal set; }
    public string CurrentFile { get; internal set; } = string.Empty;
    public DateTime? StartedUtc { get; internal set; }
    public DateTime? FinishedUtc { get; internal set; }
    public ConversionResult? Result { get; internal set; }
    public CancellationToken Token => _cts.Token;
    public Task<ConversionResult> Completion => _done.Task;
    public bool IsFinished => State is JobState.Done or JobState.Failed or JobState.Cancelled;
    public bool CanRetry => State is JobState.Failed or JobState.Cancelled || (State == JobState.Done && Result?.Failed is { Count: > 0 });

    /// <summary>Raised (worker thread) when progress or state changes.</summary>
    public event Action<MediaJob>? Changed;

    public void Cancel()
    {
        if (IsFinished) return;
        try { _cts.Cancel(); } catch { }
        if (State == JobState.Queued)
        {
            State = JobState.Cancelled;
            Finish(new ConversionResult(false, "لغو شد.", Array.Empty<string>()));
        }
    }

    /// <summary>Estimated time left once enough of the job is done to tell.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (State != JobState.Running || StartedUtc == null || Progress < 0.04) return null;
            var elapsed = DateTime.UtcNow - StartedUtc.Value;
            return TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - Progress) / Progress);
        }
    }

    internal void Raise() => Changed?.Invoke(this);

    internal void Finish(ConversionResult result)
    {
        Result = result;
        FinishedUtc = DateTime.UtcNow;
        Raise();
        _done.TrySetResult(result);
    }
}

/// <summary>
/// Runs media jobs one after another (a job may itself process images in parallel), so many drops never
/// fight over the CPU or the disk. Each job can be cancelled; failed files can be retried.
/// </summary>
public static class JobQueue
{
    private static readonly object Gate = new();
    private static readonly List<MediaJob> JobList = new();
    private static ConverterService _converter = new();
    private static bool _running;
    private static int _nextId = 1;

    /// <summary>Raised (any thread) when jobs are added, start, finish or are cleared.</summary>
    public static event Action? Changed;

    public static void Initialize(ConverterService converter) => _converter = converter;

    public static IReadOnlyList<MediaJob> Jobs
    {
        get { lock (Gate) return JobList.ToList(); }
    }

    public static int PendingCount
    {
        get { lock (Gate) return JobList.Count(j => !j.IsFinished); }
    }

    public static bool IsBusy => PendingCount > 0;

    public static MediaJob Enqueue(string action, IReadOnlyList<string> files, string? secret = null)
    {
        var job = new MediaJob(action, files.ToList(), secret) { Id = Interlocked.Increment(ref _nextId) };
        lock (Gate)
        {
            JobList.Add(job);
            // keep the history short: the newest 40 finished jobs stay visible
            var finished = JobList.Where(j => j.IsFinished).ToList();
            foreach (var old in finished.Take(Math.Max(0, finished.Count - 40))) JobList.Remove(old);
            if (!_running)
            {
                _running = true;
                _ = Task.Run(WorkerAsync);
            }
        }
        Changed?.Invoke();
        return job;
    }

    /// <summary>New job for the files that failed (or all files when the whole job failed or was cancelled).</summary>
    public static MediaJob? Retry(MediaJob job)
    {
        if (!job.CanRetry) return null;
        var files = job.Result?.Failed is { Count: > 0 } failed ? failed : job.Files;
        return Enqueue(job.Action, files, job.Secret);
    }

    public static void CancelAll()
    {
        foreach (var j in Jobs) j.Cancel();
        Changed?.Invoke();
    }

    public static void ClearFinished()
    {
        lock (Gate) JobList.RemoveAll(j => j.IsFinished);
        Changed?.Invoke();
    }

    private static async Task WorkerAsync()
    {
        while (true)
        {
            MediaJob? job;
            lock (Gate)
            {
                job = JobList.FirstOrDefault(j => j.State == JobState.Queued && !j.Token.IsCancellationRequested);
                if (job == null)
                {
                    _running = false;
                    break;
                }
                job.State = JobState.Running;
                job.StartedUtc = DateTime.UtcNow;
            }
            Changed?.Invoke();
            job.Raise();

            ConversionResult result;
            try
            {
                var progress = new SyncProgress<ConversionProgress>(p =>
                {
                    job.Progress = p.Overall;
                    job.FileIndex = p.FileIndex;
                    job.FileCount = p.FileCount;
                    job.CurrentFile = p.FileName;
                    job.Raise();
                });
                result = await _converter.ConvertFilesAsync(job.Files, job.Action, progress, job.Token, secret: job.Secret);
            }
            catch (Exception ex)
            {
                AppLog.Error("Media job failed", ex);
                result = new ConversionResult(false, "خطا: " + ex.Message, Array.Empty<string>(), null, job.Files);
            }

            bool cancelled = job.Token.IsCancellationRequested;
            job.State = cancelled ? JobState.Cancelled : result.Success ? JobState.Done : JobState.Failed;
            job.Progress = 1;
            job.Finish(result);
            Changed?.Invoke();
            JobFinished?.Invoke(job);
        }
        Changed?.Invoke();
    }

    /// <summary>Raised (worker thread) after each job ends.</summary>
    public static event Action<MediaJob>? JobFinished;

    /// <summary>IProgress that reports on the calling thread (the worker has no UI context to post to).</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
