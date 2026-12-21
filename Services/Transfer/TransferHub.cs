using System.Diagnostics;
using System.Windows;

namespace Shamsa.Services.Transfer;

/// <summary>
/// Owns the single <see cref="TransferNode"/>: started while the transfer window is open, or all the time when
/// "always visible" is on. Incoming requests are routed to the transfer window (opened on demand).
/// </summary>
internal static class TransferHub
{
    static TransferNode? _node;
    static Task<TransferNode>? _starting;
    static int _users;

    /// <summary>Set by the transfer window: shows the accept card, resolves to the save folder or null.</summary>
    public static Func<IncomingRequest, CancellationToken, Task<string?>>? Ask;
    public static Action<IncomingRequest>? ShowText;
    /// <summary>Opens the transfer window on the receive page when a request arrives and none is open.</summary>
    public static Action? OpenWindow;

    public static TransferNode? Node => _node;

    public static async Task<TransferNode> AcquireAsync()
    {
        _users++;
        return await EnsureAsync();
    }

    public static void Release()
    {
        _users = Math.Max(0, _users - 1);
        if (_users == 0 && !TransferSettings.Current.AlwaysOn) _ = StopAsync();
    }

    /// <summary>Called at app start and when the "always visible" switch changes.</summary>
    public static void ApplyBackgroundSetting()
    {
        if (TransferSettings.Current.AlwaysOn) _ = EnsureSafeAsync();
        else if (_users == 0) _ = StopAsync();
    }

    static async Task EnsureSafeAsync()
    {
        try { await EnsureAsync(); }
        catch (Exception ex) { AppLog.Warn("Nearby transfer did not start: " + ex.Message); }
    }

    static Task<TransferNode> EnsureAsync()
    {
        if (_node != null) return Task.FromResult(_node);
        return _starting ??= StartAsync();
    }

    static async Task<TransferNode> StartAsync()
    {
        try
        {
            var node = await TransferNode.CreateAsync();
            node.Receiver.Approve = ApproveAsync;
            node.Receiver.TextReceived += r => Ui(() => ShowText?.Invoke(r));
            node.Receiver.SessionFinished += Finished;
            _node = node;
            AppLog.Info($"Nearby transfer on https:{node.Port} web:{node.WebPort} multicast:{node.MulticastListening}");
            return node;
        }
        finally { _starting = null; }
    }

    public static async Task StopAsync()
    {
        var node = _node;
        _node = null;
        if (node != null)
            try { await node.DisposeAsync(); } catch (Exception ex) { AppLog.Warn("Nearby transfer stop: " + ex.Message); }
    }

    static async Task<string?> ApproveAsync(IncomingRequest request, CancellationToken ct)
    {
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
        if (!s.Incoming || s.State != TransferState.Done) return;
        var first = s.Items.FirstOrDefault()?.Path;
        Notifier.Show($"{TransferProtocol.Fa(s.Items.Count)} فایل از «{s.PeerAlias}» دریافت شد.", first);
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
            using var p = Process.Start(new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{RuleName}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            if (p == null) return true;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            return p.ExitCode == 0;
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
