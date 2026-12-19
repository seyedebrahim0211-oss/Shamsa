using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace Shamsa.Services;

internal sealed class PhoneSession : IAsyncDisposable
{
    internal static bool Local(IPAddress ip) => ip.GetAddressBytes() is [10, _, _, _]
        or [192, 168, _, _] or [172, >= 16 and <= 31, _, _];

    internal static IPAddress[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up)
        .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
        .Where(Local).Distinct().ToArray();

    readonly WebApplication server;
    readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    readonly CancellationTokenSource stop = new();
    int receiving;
    internal string Link => server.Urls.Single() + "/" + token + "/";

    internal PhoneSession(IPAddress address, string[] paths, Func<string,long,Task<string?>>? choose = null)
    {
        if (!Local(address)) throw new ArgumentException("نشانی شبکه محلی معتبر نیست");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => {
            k.Listen(address, 0);
            k.Limits.MaxConcurrentConnections = 12;
            k.Limits.MaxRequestBodySize = 8L << 30;
        });
        server = builder.Build();
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var page = new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>نگارخانه</title><style>body{background:#0b1730;color:white;font:17px/2 Tahoma,sans-serif;max-width:36rem;margin:7vh auto;padding:20px}
            h2{color:#60e5d6}a,input{box-sizing:border-box;display:block;padding:14px;background:#203653;color:white;border:1px solid #536a85;border-radius:17px;margin:12px 0;width:100%;overflow-wrap:anywhere;text-decoration:none}</style><h2>نگارخانه · انتقال محلی</h2>
            """);
        for (int i = 0; i < files.Length; i++)
            page.Append($"<a download href='{i}'>↓ <bdi>{WebUtility.HtmlEncode(Path.GetFileName(files[i]))}</bdi></a>");
        if (choose != null) page.Append("""
            <label>ارسال به رایانه · تا ۸ گیگابایت<input id="pick" type="file"></label><output id="msg"></output>
            <script>const pick=document.querySelector('#pick'),msg=document.querySelector('#msg');
            pick.onchange=async()=>{const f=pick.files[0];if(!f)return;pick.disabled=true;msg.textContent='روی رایانه محل ذخیره را تأیید کنید…';
            try{const r=await fetch('in',{method:'POST',headers:{'X-Name':encodeURIComponent(f.name)},body:f});msg.textContent=r.ok?'ذخیره شد':'ارسال انجام نشد'}
            catch{msg.textContent='ارتباط قطع شد'}finally{pick.value='';pick.disabled=false}}</script>
            """);
        page.Append("<p>تا پایان انتقال، پنجرهٔ رایانه را باز نگه دارید.</p></html>");
        server.Run(async c => {
            var req = c.Request;
            var res = c.Response;
            res.Headers["Cache-Control"] = "no-store";
            res.Headers["Referrer-Policy"] = "no-referrer";
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'";
            if (c.Connection.RemoteIpAddress is not {} remote || !Local(remote) ||
                req.Host.Value != $"{address}:{c.Connection.LocalPort}" ||
                !req.Path.StartsWithSegments("/" + token, StringComparison.Ordinal, out var rest))
            { res.StatusCode = 404; return; }
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop.Token,c.RequestAborted);
            c.RequestAborted = cancel.Token;
            if (req.Method == "GET" && rest.Value == "/")
            {
                res.ContentType = "text/html; charset=utf-8";
                await res.WriteAsync(page.ToString(),cancel.Token);
                return;
            }
            if ((req.Method == "GET" || req.Method == "HEAD") &&
                int.TryParse(rest.Value?.TrimStart('/'),out var i) && i >= 0 && i < files.Length && File.Exists(files[i]))
            {
                await Results.File(files[i],"application/octet-stream",Path.GetFileName(files[i]),enableRangeProcessing:true).ExecuteAsync(c);
                return;
            }
            if (rest.Value != "/in" || req.Method != "POST" || choose == null ||
                req.Headers.Origin.ToString() != "http://" + req.Host.Value ||
                req.ContentLength is not long size || size > (8L << 30) || !req.Headers.ContainsKey("X-Name"))
            { res.StatusCode = 404; return; }
            if (Interlocked.Exchange(ref receiving,1) != 0) { res.StatusCode = 409; return; }
            try
            {
                var name = Path.GetFileName(Uri.UnescapeDataString(req.Headers["X-Name"].ToString()));
                if (name.Length is 0 or > 180 || name.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format)
                    || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { res.StatusCode = 400; return; }
                var dest = await choose(name,size).WaitAsync(cancel.Token);
                if (dest == null) { res.StatusCode = 403; return; }
                var temp = dest + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    await using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
                    {
                        await req.Body.CopyToAsync(output,131072,cancel.Token);
                        if (output.Length != size) throw new IOException();
                    }
                    cancel.Token.ThrowIfCancellationRequested();
                    File.Move(temp,dest,false);
                    res.StatusCode = 201;
                }
                finally { File.Delete(temp); }
            }
            catch (IOException) { res.StatusCode = 409; }
            finally { Interlocked.Exchange(ref receiving,0); }
        });
    }

    internal Task Start() => server.StartAsync(stop.Token);
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await server.StopAsync(limit.Token); }
        finally { await server.DisposeAsync(); stop.Dispose(); }
    }
}
