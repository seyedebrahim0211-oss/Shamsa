using System.Text.Json;

namespace Shamsa.Services;

/// <summary>
/// Runs a workflow on every new file of its folder. Files that were there when it was switched on are left alone;
/// files that arrive while the app is closed are done at the next start.
/// </summary>
public sealed class WorkflowWatcher : IDisposable
{
    internal sealed class Memory
    {
        public string Folder { get; set; } = "";
        public HashSet<string> Seen { get; set; } = new();
    }

    private sealed class Inbox(string id, string folder)
    {
        public string Id => id;
        public string Folder => folder;
        public FileSystemWatcher? Events;
        public volatile bool Dirty = true;
        public Dictionary<string, (string Key, int Stable)> Pending = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly object _gate = new();
    private readonly List<Inbox> _inboxes = new();
    private readonly Func<MediaWorkflow, string, Task> _run;
    private readonly TimeSpan _pace;
    private Dictionary<string, Memory>? _memory;
    private Timer? _timer;
    private int _ticking;

    public WorkflowWatcher() : this((flow, file) => JobQueue.Enqueue(flow.Action, new[] { file }).Completion, TimeSpan.FromSeconds(2)) { }

    internal WorkflowWatcher(Func<MediaWorkflow, string, Task> run, TimeSpan pace) { _run = run; _pace = pace; }

    private static string MemoryFile => Path.Combine(AppPaths.DataDir, "workflow-seen.json");

    /// <summary>Call after every change of the settings; folders that did not change go on undisturbed.</summary>
    public void Apply()
    {
        lock (_gate)
        {
            _memory ??= Load();
            var wanted = MediaWorkflows.Current().Where(w => w.Watch && w.WatchFolder != "").ToDictionary(w => w.Id, w => w.WatchFolder);
            foreach (var box in _inboxes.Where(b => !wanted.TryGetValue(b.Id, out var f) || !MediaWorkflows.SameFolder(f, b.Folder)).ToList())
            {
                box.Events?.Dispose();
                _inboxes.Remove(box);
            }
            // Switched off: whatever is in the folder at the next start counts as old again.
            bool changed = false;
            foreach (var id in _memory.Keys.Where(k => !wanted.ContainsKey(k)).ToList()) changed |= _memory.Remove(id);
            if (changed) Save();
            foreach (var (id, folder) in wanted)
                if (_inboxes.All(b => b.Id != id)) _inboxes.Add(new Inbox(id, folder));
            if (_inboxes.Count == 0) { _timer?.Dispose(); _timer = null; }
            else _timer ??= new Timer(_ => Tick(), null, TimeSpan.Zero, _pace);
        }
    }

    internal void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            lock (_gate)
                foreach (var box in _inboxes.ToList())
                    try { Look(box); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { AppLog.Warn($"Workflow folder {box.Folder}: {ex.Message}"); }
        }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    private static string? KeyOf(string file)
    {
        var info = new FileInfo(file);
        return info.Exists && info.Length > 0 ? $"{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
    }

    private void Look(Inbox box)
    {
        if (!Directory.Exists(box.Folder)) { box.Events?.Dispose(); box.Events = null; return; } // a drive that is unplugged comes back
        if (box.Events == null)
        {
            var events = new FileSystemWatcher(box.Folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            events.Created += (_, _) => box.Dirty = true;
            events.Changed += (_, _) => box.Dirty = true;
            events.Renamed += (_, _) => box.Dirty = true;
            events.Deleted += (_, _) => box.Dirty = true;
            events.Error += (_, _) => { box.Dirty = true; if (Interlocked.CompareExchange(ref box.Events, null, events) == events) events.Dispose(); };
            events.EnableRaisingEvents = true;
            box.Events = events;
            box.Dirty = true;
        }
        if (!_memory!.TryGetValue(box.Id, out var memory) || !MediaWorkflows.SameFolder(memory.Folder, box.Folder))
        {
            _memory[box.Id] = new Memory { Folder = box.Folder, Seen = Directory.EnumerateFiles(box.Folder).Select(KeyOf).OfType<string>().ToHashSet() };
            Save();
            return;
        }
        if (!box.Dirty && box.Pending.Count == 0) return;
        if (MediaWorkflows.Find(box.Id) is not { } flow || MediaWorkflows.WatchProblem(flow) != null || FfmpegManager.GetFfmpegPath() == null) return; // looked at again when that is solved
        box.Dirty = false;

        var pending = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(box.Folder))
        {
            if (KeyOf(file) is not { } key) continue;
            present.Add(key);
            if (memory.Seen.Contains(key) || box.Running.Contains(file) || FileKinds.IsPartialDownload(file) || !flow.AppliesTo(file) || FileKinds.IsHiddenOrSystem(file)) continue;
            int stable = box.Pending.TryGetValue(file, out var before) && before.Key == key ? before.Stable + 1 : 0;
            if (stable < 2 || !AutoOrganizeWatcher.CanOpenExclusively(file)) { pending[file] = (key, stable); continue; }
            box.Running.Add(file);
            AppLog.Info($"Workflow {flow.Name}: new file {Path.GetFileName(file)}");
            _ = FollowAsync(box, flow, file, key);
        }
        box.Pending = pending;
        // Forget what is gone, so the same file can be put here again.
        if (memory.Seen.RemoveWhere(k => !present.Contains(k)) > 0) Save();
    }

    /// <summary>Remembered only when it is finished: a job that was cut off by closing the app is done again.</summary>
    private async Task FollowAsync(Inbox box, MediaWorkflow flow, string file, string key)
    {
        await Task.Yield();
        try { await _run(flow, file).ConfigureAwait(false); }
        catch (Exception ex) { AppLog.Error("Workflow job failed", ex); }
        lock (_gate)
        {
            box.Running.Remove(file);
            box.Dirty = true;
            if (_memory!.TryGetValue(box.Id, out var memory) && MediaWorkflows.SameFolder(memory.Folder, box.Folder) && memory.Seen.Add(key)) Save();
        }
    }

    private static Dictionary<string, Memory> Load()
    {
        try
        {
            if (File.Exists(MemoryFile)) return JsonSerializer.Deserialize<Dictionary<string, Memory>>(File.ReadAllText(MemoryFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Warn("Workflow memory: " + ex.Message); }
        return new();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            string tmp = MemoryFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_memory));
            File.Move(tmp, MemoryFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Workflow memory: " + ex.Message); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            foreach (var box in _inboxes) box.Events?.Dispose();
            _inboxes.Clear();
        }
    }
}
