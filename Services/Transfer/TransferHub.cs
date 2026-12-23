using System.Diagnostics;
using System.Windows;

namespace Shamsa.Services.Transfer;

/// <summary>
/// Owns the single <see cref="TransferNode"/>: started while the transfer window is open, or all the time when
/// "always visible" is on. Incoming requests are routed to the transfer window (opened on demand).
/// </summary>
internal static class TransferHub
{
    static volatile TransferNode? _node;
    static int _users;
    // Start and stop never overlap: a new node waits until the old one has let go of the ports.
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Creates the node; replaced by tests.</summary>
    internal static Func<Task<TransferNode>> Factory { get; set; } = TransferNode.CreateAsync;

    /// <summary>Set by the transfer window: shows the accept card, resolves to the save folder or null.</summary>
    public static Func<IncomingRequest, CancellationToken, Task<string?>>? Ask;
    public static Action<IncomingRequest>? ShowText;
    /// <summary>Opens the transfer window on the receive page when a request arrives and none is open.</summary>
    public static Action? OpenWindow;

    public static TransferNode? Node => _node;

    public static async Task<TransferNode> AcquireAsync()
    {
        Interlocked.Increment(ref _users);
        try { return await EnsureAsync(); }
        catch { Interlocked.Decrement(ref _users); throw; }
    }

    public static void Release()
    {
        Interlocked.Decrement(ref _users);
        _ = StopIfUnusedAsync();
    }

    /// <summary>Called at app start and when the "always visible" switch changes.</summary>
    public static void ApplyBackgroundSetting()
    {
        if (TransferSettings.Current.AlwaysOn) _ = EnsureSafeAsync();
        else _ = StopIfUnusedAsync();
    }

    static async Task EnsureSafeAsync()
    {
        try { await EnsureAsync(); }
        catch (Exception ex) { AppLog.Warn("Nearby transfer did not start: " + ex.Message); }
    }

    static async Task<TransferNode> EnsureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_node is { Disposed: false } running) return running;
            var node = await Factory();
            node.Receiver.Approve = ApproveAsync;
            node.Receiver.SubfolderFor = name => TransferSettings.Current.SortByKind ? SmartOrganizerService.CategoryFolders[FileKinds.FromExtension(Path.GetExtension(name))] : null;
            node.Receiver.TextReceived += r => _ = DeliverTextAsync(r);
            node.Receiver.SessionFinished += Finished;
            _node = node;
            AppLog.Info($"Nearby transfer on https:{node.Port} web:{node.WebPort} multicast:{node.MulticastListening}");
            return node;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Stops the node unless somebody asked for it again while this call was waiting.</summary>
    internal static async Task StopIfUnusedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (Volatile.Read(ref _users) > 0 || TransferSettings.Current.AlwaysOn) return;
            await DisposeNodeAsync();
        }
        finally { Gate.Release(); }
    }

    /// <summary>Stops the node whoever uses it (the app is closing).</summary>
    public static async Task StopAsync()
    {
        await Gate.WaitAsync();
        try { await DisposeNodeAsync(); }
        finally { Gate.Release(); }
    }

    static async Task DisposeNodeAsync()
    {
        var node = _node;
        _node = null;
        if (node == null) return;
        try { await node.DisposeAsync(); } catch (Exception ex) { AppLog.Warn("Nearby transfer stop: " + ex.Message); }
    }

    /// <summary>Shows a received text; opens the window first when it is closed, otherwise the text would be lost.</summary>
    static async Task DeliverTextAsync(IncomingRequest request)
    {
        var app = Application.Current;
        if (app == null) return;
        try
        {
            if (ShowText == null) await app.Dispatcher.InvokeAsync(() => { if (ShowText == null) OpenWindow?.Invoke(); });
            for (int i = 0; ShowText == null && i < 50; i++) await Task.Delay(100);
            Ui(() => ShowText?.Invoke(request));
        }
        catch (Exception ex) { AppLog.Warn("Received text was not shown: " + ex.Message); }
    }

    static async Task<string?> ApproveAsync(IncomingRequest request, CancellationToken ct)
    {
        if (TransferSettings.IsTrusted(request.Verified))
        {
            Notifier.Show($"در حال دریافت {TransferProtocol.Fa(request.Files.Count)} فایل از «{request.Alias}» (دستگاه مورد اعتماد)…");
            return TransferSettings.Current.SaveFolder;
        }
        var ask = await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (Ask == null) OpenWindow?.Invoke();
            return Ask;
        });
        // A freshly opened window registers itself once loaded.
        for (int i = 0; ask == null && i < 50 && !ct.IsCancellationRequested; i++)
        {
            await Task.Delay(100, CancellationToken.None);
            ask = Ask;
        }
        if (ask == null) return null;
        Notifier.Show($"«{request.Alias}» می‌خواهد {TransferProtocol.Fa(request.Files.Count)} فایل بفرستد؛ در پنجرهٔ انتقال تأیید کنید.");
        var task = await Application.Current.Dispatcher.InvokeAsync(() => ask(request, ct));
        return await task;
    }

    static void Finished(TransferSession s)
    {
        if (!s.Incoming) return;
        var arrived = s.Items.Where(i => i.State == TransferState.Done && i.Path != null).Select(i => i.Path!).ToArray();
        var first = arrived.FirstOrDefault();
        ReceiveHistory.Add(s);
        if (TransferSettings.Current.CopyWhenDone && arrived.Length > 0) Ui(() => ShellActions.TrySetClipboardFiles(arrived));
        if (s.State != TransferState.Done)
        {
            // With the window closed nobody would ever know that something is missing.
            if (Ask == null) Notifier.Show($"دریافت از «{s.PeerAlias}» کامل نشد: {s.Message}", first);
            return;
        }
        Notifier.Show($"{TransferProtocol.Fa(s.Items.Count)} فایل از «{s.PeerAlias}» دریافت شد" + (TransferSettings.Current.CopyWhenDone ? " و آمادهٔ چسباندن است." : "."), first);
        if (TransferSettings.Current.OpenFolderWhenDone && first != null)
            Ui(() => ShellActions.RevealInExplorer(first));
    }

    static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);
}

/// <summary>Windows Firewall rule so phones can reach the transfer ports (UAC prompt, local subnet only).</summary>
internal static class TransferFirewall
{
    public const string RuleName = "Negarkhaneh Nearby Transfer";

    public static bool RuleExists()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{RuleName}\" verbose")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            if (p == null) return true;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            if (p.ExitCode != 0) return false;
            // A rule left by another copy of the program does not let this one through. Console output garbles
            // non-ASCII paths, so those are only checked by rule name.
            var exe = Environment.ProcessPath;
            return exe == null || exe.Any(c => c > 127) || output.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return true; } // unknown: don't nag
    }

    /// <summary>
    /// Removes rules Windows made for this exe (a dismissed prompt leaves "block" rules that beat any allow rule)
    /// and allows inbound traffic from the local subnet only, on every network profile.
    /// </summary>
    public static async Task<bool> AllowAsync()
    {
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (exe == null) return false;
        // The path goes into an elevated cmd.exe line: refuse anything cmd could interpret instead of quoting it.
        exe = Path.GetFullPath(exe);
        if (!File.Exists(exe) || exe.IndexOfAny(new[] { '"', '&', '|', '<', '>', '^', '%', '!', '\r', '\n' }) >= 0)
        {
            AppLog.Warn("Firewall rule skipped: unsafe characters in the program path.");
            return false;
        }
        var script = $"/c netsh advfirewall firewall delete rule name=all program=\"{exe}\" dir=in & " +
                     $"netsh advfirewall firewall delete rule name=\"{RuleName}\" & " +
                     $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=any remoteip=localsubnet";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", script) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return RuleExists();
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // UAC declined
    }
}
