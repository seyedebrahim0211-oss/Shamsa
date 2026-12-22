using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Shamsa.Services.Transfer;

namespace Shamsa.Services;

/// <summary>
/// Network helpers for nearby transfer and the phone browser page (used when the phone has no LocalSend app).
/// The page talks to <see cref="TransferNode"/> over plain HTTP on the local network only.
/// </summary>
internal static class PhoneSession
{
    internal static bool Local(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [10, _, _, _]
        or [192, 168, _, _] or [172, >= 16 and <= 31, _, _];

    static readonly string[] VirtualHints = ["hyper-v", "virtual", "vmware", "virtualbox", "vbox", "wsl", "docker", "loopback", "pseudo", "tap-", "tunnel", "vpn", "wireguard", "zerotier", "tailscale", "hamachi"];

    /// <summary>True for adapters that phones on the Wi-Fi can never reach (Hyper-V/WSL switches, VPNs, VMs).</summary>
    internal static bool IsVirtual(string name, string description) =>
        // The hotspot of Windows itself runs on a "Wi-Fi Direct Virtual Adapter", and phones do connect to that one.
        !description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase) && (VirtualHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase) || description.Contains(h, StringComparison.OrdinalIgnoreCase))
        || name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase));

    static IEnumerable<(NetworkInterface Nic, UnicastIPAddressInformation Address)> Candidates() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (Nic: n, Props: n.GetIPProperties()))
            // Real LAN adapters first: has a gateway, not virtual, Wi-Fi before Ethernet.
            .OrderByDescending(x => !IsVirtual(x.Nic.Name, x.Nic.Description))
            .ThenByDescending(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .ThenByDescending(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .SelectMany(x => x.Props.UnicastAddresses.Where(a => Local(a.Address)).Select(a => (x.Nic, a)));

    /// <summary>Private IPv4 addresses of this PC, best guess for "the Wi-Fi the phone is on" first.</summary>
    internal static IPAddress[] Addresses()
    {
        try { return Candidates().Select(c => c.Address.Address).Distinct().ToArray(); }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Addresses on real adapters only; every address when the PC has nothing but virtual ones.</summary>
    internal static IPAddress[] LanAddresses()
    {
        try
        {
            var real = Candidates().Where(c => !IsVirtual(c.Nic.Name, c.Nic.Description)).Select(c => c.Address.Address).Distinct().ToArray();
            return real.Length > 0 ? real : Addresses();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Routers of the real adapters. On a phone hotspot this is the phone itself.</summary>
    internal static IPAddress[] Gateways()
    {
        try
        {
            return Candidates().Where(c => !IsVirtual(c.Nic.Name, c.Nic.Description))
                .SelectMany(c => c.Nic.GetIPProperties().GatewayAddresses.Select(g => g.Address)).Where(Local).Distinct().ToArray();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Name of one offered file in the links of the page.</summary>
    internal static string FileKey(string path) => FilesVersion([path]);

    /// <summary>Everything in one download, stored without compression: iPhones block several downloads from one tap.</summary>
    internal static async Task WriteZipAsync(IReadOnlyList<string> files, Stream output, CancellationToken ct)
    {
        await using var zip = await System.IO.Compression.ZipArchive.CreateAsync(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files.Where(File.Exists))
        {
            string name = Path.GetFileName(path);
            for (int n = 2; !used.Add(name); n++) name = $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}";
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17, true);
            var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(File.GetLastWriteTime(path) is { Year: >= 1980 and < 2108 } t ? t : DateTime.Now);
            await using var target = await entry.OpenAsync(ct);
            await input.CopyToAsync(target, 1 << 17, ct);
        }
    }

    /// <summary>Changes whenever the offered files change, so an open phone page knows when to reload.</summary>
    internal static string FilesVersion(IReadOnlyList<string> files) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', files))))[..16];

    /// <summary>Address + mask of each real (non-virtual) LAN adapter, for the subnet scan.</summary>
    internal static (IPAddress Address, IPAddress Mask)[] Subnets()
    {
        try
        {
            return Candidates().Where(c => !IsVirtual(c.Nic.Name, c.Nic.Description))
                .Select(c => (c.Address.Address, c.Address.IPv4Mask ?? IPAddress.Parse("255.255.255.0")))
                .DistinctBy(c => c.Item1).ToArray();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>All host addresses of a subnet, capped to a /24 around the address so a scan stays quick.</summary>
    internal static IEnumerable<IPAddress> Hosts(IPAddress address, IPAddress mask)
    {
        uint ip = BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
        uint m = BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        if (m < 0xFFFFFF00) m = 0xFFFFFF00;
        uint net = ip & m, last = ~m;
        for (uint h = 1; h < last; h++)
        {
            if ((net | h) == ip) continue;
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, net | h);
            yield return new IPAddress(bytes);
        }
    }

    /// <summary>The mobile page: download what the PC offers, send files or a short text to the PC.</summary>
    internal static string Page(string alias, IReadOnlyList<string> files)
    {
        var list = new StringBuilder();
        long total = 0;
        for (int i = 0; i < files.Count; i++)
        {
            long size = 0;
            try { size = new FileInfo(files[i]).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            total += size;
            var name = WebUtility.HtmlEncode(Path.GetFileName(files[i]));
            list.Append($"<a class='file' download href='f/{FileKey(files[i])}'><span class='ico'>{Kind(files[i])}</span><span class='meta'><bdi class='name'>{name}</bdi><small>{TransferProtocol.Size(size)}</small></span><span class='dl'>↓</span></a>");
        }
        var hasFiles = files.Count > 0;
        return Template
            .Replace("{{COUNT}}", TransferProtocol.Fa(files.Count))
            .Replace("{{VERSION}}", FilesVersion(files))
            .Replace("{{HASFILES}}", hasFiles ? "" : "hidden")
            .Replace("{{MANY}}", files.Count > 1 ? "" : "hidden")
            .Replace("{{ZIP}}", files.Count > 1 && total < 3L << 30 ? "true" : "false")
            .Replace("{{ALIAS}}", WebUtility.HtmlEncode(alias))
            .Replace("{{FILES}}", list.ToString()); // last: a file name may itself contain a placeholder
    }

    static string Kind(string path) => TransferProtocol.MimeOf(path) switch
    {
        var m when m.StartsWith("image/") => "🖼",
        var m when m.StartsWith("video/") => "🎬",
        var m when m.StartsWith("audio/") => "🎵",
        "application/pdf" => "📕",
        "application/zip" or "application/vnd.rar" or "application/x-7z-compressed" => "🗜",
        "application/vnd.android.package-archive" => "📦",
        _ => "📄"
    };

    const string Template = """
<!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#0b1426"><title>نگارخانه · انتقال</title>
<style>
:root{--bg:#0b1426;--card:#13213d;--hi:#1b2d52;--line:#2a3f66;--text:#f1f5f9;--muted:#94a3b8;--accent:#14b8a6;--accent2:#2dd4bf;--gold:#e5b85b;--bad:#f43f5e;--ok:#10b981}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
html,body{margin:0;background:var(--bg);color:var(--text)}
body{font:15px/1.7 Vazirmatn,"Segoe UI",Tahoma,system-ui,sans-serif;min-height:100vh;
background:radial-gradient(120% 60% at 100% 0,#14b8a633,transparent 60%),radial-gradient(90% 50% at 0 100%,#e5b85b1f,transparent 60%),var(--bg)}
main{max-width:34rem;margin:0 auto;padding:20px 16px 40px}
header{display:flex;align-items:center;gap:14px;margin:6px 0 20px}
.pc{width:54px;height:54px;border-radius:18px;display:grid;place-items:center;font-size:26px;flex:none;
background:linear-gradient(135deg,var(--accent),#0e7490);box-shadow:0 10px 30px #14b8a655;position:relative}
.pc:after{content:"";position:absolute;inset:-6px;border-radius:22px;border:2px solid #2dd4bf55;animation:ring 2.4s infinite}
@keyframes ring{0%{transform:scale(.9);opacity:1}100%{transform:scale(1.25);opacity:0}}
h1{font-size:19px;margin:0;line-height:1.4}
.sub{color:var(--muted);font-size:13px}
.dot{display:inline-block;width:8px;height:8px;border-radius:50%;background:var(--ok);margin-left:6px;box-shadow:0 0 0 3px #10b98133}
section{background:#13213dd9;border:1px solid var(--line);border-radius:22px;padding:16px;margin:14px 0;backdrop-filter:blur(8px)}
h2{font-size:15px;margin:0 0 12px;display:flex;align-items:center;gap:8px}
h2 .n{background:var(--hi);color:var(--accent2);border-radius:99px;padding:0 10px;font-size:12px}
.file{display:flex;align-items:center;gap:12px;padding:10px 12px;margin:8px 0;border-radius:16px;background:var(--hi);color:var(--text);text-decoration:none;border:1px solid transparent}
.file:active{border-color:var(--accent)}
.ico{width:40px;height:40px;border-radius:12px;display:grid;place-items:center;background:#0b1426;font-size:20px;flex:none}
.meta{flex:1;min-width:0;display:flex;flex-direction:column}
.name{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
small{color:var(--muted);font-size:12px}
.dl{width:34px;height:34px;border-radius:50%;display:grid;place-items:center;background:var(--accent);color:#fff;font-weight:bold;flex:none}
.btn{display:block;width:100%;border:0;border-radius:16px;padding:14px;font:inherit;font-weight:bold;color:#fff;
background:linear-gradient(135deg,var(--accent),#0d9488);box-shadow:0 8px 24px #14b8a644;margin-top:10px}
.btn.ghost{background:var(--hi);box-shadow:none;color:var(--text);border:1px solid var(--line)}
.btn:disabled{opacity:.5}
.drop{display:flex;flex-direction:column;align-items:center;gap:6px;padding:26px 12px;border:2px dashed #2dd4bf66;border-radius:20px;
background:#0b142680;text-align:center;cursor:pointer;transition:.2s}
.drop.on{border-color:var(--accent2);background:#14b8a61a}
.drop b{font-size:16px}.big{font-size:38px;line-height:1}
input[type=file]{display:none}
textarea{width:100%;min-height:74px;border-radius:14px;border:1px solid var(--line);background:#0b1426;color:var(--text);font:inherit;padding:10px;resize:vertical}
.up{margin-top:12px}
.row{padding:8px 0;border-bottom:1px solid #2a3f6655}.row:last-child{border:0}
.row .top{display:flex;justify-content:space-between;gap:10px;font-size:13px}
.bar{height:6px;border-radius:9px;background:#0b1426;overflow:hidden;margin-top:6px}
.bar i{display:block;height:100%;width:0;background:linear-gradient(90deg,var(--accent2),var(--accent));border-radius:9px;transition:width .2s}
.row.done .bar i{background:var(--ok)}.row.fail .bar i{background:var(--bad)}
.status{margin-top:12px;padding:12px;border-radius:14px;background:var(--hi);font-size:14px;display:none}
.status.show{display:block}.status.ok{background:#10b98122;color:#6ee7b7}.status.bad{background:#f43f5e22;color:#fda4af}
.total{display:flex;justify-content:space-between;color:var(--muted);font-size:12px;margin-top:8px}
footer{color:var(--muted);font-size:12px;text-align:center;margin-top:18px}
[hidden]{display:none!important}
</style></head><body><main>
<header><div class="pc">💻</div><div><h1><bdi>{{ALIAS}}</bdi></h1><div class="sub"><span class="dot" id="dot"></span><span id="link">متصل از طریق شبکهٔ محلی</span></div></div></header>

<section {{HASFILES}}><h2>دریافت از رایانه <span class="n">{{COUNT}} فایل</span></h2>{{FILES}}
<button class="btn ghost" id="all" {{MANY}}>دانلود همه</button></section>

<section><h2>ارسال به رایانه</h2>
<label class="drop" id="drop"><span class="big">⇪</span><b>انتخاب عکس، ویدیو یا هر فایل</b><small>چند فایل را با هم انتخاب کنید · روی رایانه تأیید می‌شود</small>
<input id="pick" type="file" multiple></label>
<div class="up" id="list"></div><div class="total" id="total" hidden><span id="tp"></span><span id="ts"></span></div>
<button class="btn" id="cancel" hidden>لغو ارسال</button>
<div class="status" id="msg"></div></section>

<section><h2>ارسال متن یا لینک</h2><textarea id="text" placeholder="متن، لینک یا یادداشت…"></textarea>
<button class="btn ghost" id="sendText">ارسال متن</button></section>
<footer>نگارخانه · انتقال مستقیم در شبکهٔ خانگی، بدون اینترنت</footer>
</main><script>
const $=s=>document.querySelector(s),fa=n=>Number(n).toLocaleString('fa-IR');
function size(b){const u=['بایت','کیلوبایت','مگابایت','گیگابایت'];let i=0;while(b>=1024&&i<3){b/=1024;i++}return fa(i?b.toFixed(b<10?1:0):b)+' '+u[i]}
function say(t,k){const m=$('#msg');m.textContent=t;m.className='status show '+(k||'')}
const ios=/iphone|ipad|ipod/i.test(navigator.userAgent)||(/macintosh/i.test(navigator.userAgent)&&navigator.maxTouchPoints>1);
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const reasons={400:'رایانه این فهرست فایل را نپذیرفت؛ تعداد کمتری انتخاب کنید',403:'رایانه درخواست را نپذیرفت',404:'این صفحه قدیمی شده؛ کد QR را دوباره اسکن کنید',409:'رایانه مشغول انتقال دیگری است؛ کمی بعد امتحان کنید',413:'فهرست فایل خیلی بلند است؛ تعداد کمتری انتخاب کنید',429:'کمی صبر کنید و دوباره بزنید',500:'رایانه نتوانست در پوشهٔ دریافت بنویسد',507:'روی رایانه فضای کافی نیست'};
const info={alias:(/android/i.test(navigator.userAgent)?'گوشی اندروید':ios?'آیفون':'مرورگر'),version:'2.0',deviceModel:navigator.platform||null,deviceType:'web',fingerprint:''};
$('#all')&&($('#all').onclick=()=>{if(ios&&{{ZIP}}){location.href='all.zip';return}document.querySelectorAll('a.file').forEach((a,i)=>setTimeout(()=>a.click(),i*900))});
const drop=$('#drop');['dragenter','dragover'].forEach(e=>drop.addEventListener(e,ev=>{ev.preventDefault();drop.classList.add('on')}));
['dragleave','drop'].forEach(e=>drop.addEventListener(e,ev=>{ev.preventDefault();drop.classList.remove('on')}));
drop.addEventListener('drop',ev=>send([...ev.dataTransfer.files]));
$('#pick').onchange=()=>{send([...$('#pick').files]);$('#pick').value=''};
let current=null,busy=false;
async function prepare(files){
 const r=await fetch('prepare',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({info,files})});
 if(r.status!==200)return{status:r.status};const a=await r.json();return{status:200,...a};
}
async function send(list){
 if(!list.length||busy)return;busy=true;drop.style.pointerEvents='none';
 const map={},ids=[];list.forEach((f,i)=>{const id='w'+i;ids.push(id);map[id]={id,fileName:f.name,size:f.size,fileType:f.type||'application/octet-stream',metadata:f.lastModified?{modified:new Date(f.lastModified).toISOString()}:undefined}});
 const box=$('#list');box.innerHTML=list.map((f,i)=>`<div class="row" id="r${i}"><div class="top"><bdi>${f.name.replace(/[<&>]/g,'')}</bdi><small>${size(f.size)}</small></div><div class="bar"><i></i></div></div>`).join('');
 say('روی رایانه درخواست را تأیید کنید…');
 let r;try{r=await prepare(map)}catch{say('ارتباط با رایانه برقرار نشد','bad');return done()}
 if(r.status==204){say('ارسال شد ✓','ok');return done()}
 if(r.status!=200){say(reasons[r.status]||'ارسال انجام نشد','bad');return done()}
 const s=r;current=s.sessionId;$('#cancel').hidden=false;$('#total').hidden=false;
 const total=list.reduce((a,f)=>a+f.size,0);let base=0,t0=performance.now(),fails=0;say('در حال ارسال… صفحهٔ گوشی را روشن نگه دارید.');
 for(let i=0;i<list.length;i++){
  const tok=s.files[ids[i]],row=$('#r'+i);if(!tok){row.classList.add('done');row.querySelector('i').style.width='100%';base+=list[i].size;continue}
  let ok=false;
  for(let n=0;n<3&&!ok&&current;n++){if(n)await wait(1500*n);ok=await new Promise(res=>{const x=new XMLHttpRequest();current_x=x;
   x.open('POST',`upload?sessionId=${encodeURIComponent(s.sessionId)}&fileId=${ids[i]}&token=${tok}`);
   x.upload.onprogress=e=>{const p=e.loaded/list[i].size;row.querySelector('i').style.width=(p*100)+'%';
    const sent=base+e.loaded,sec=(performance.now()-t0)/1000;$('#tp').textContent=fa(Math.round(sent*100/Math.max(total,1)))+'٪ · '+size(sent)+' از '+size(total);
    $('#ts').textContent=sec>0.5?size(sent/sec)+'/ث':''};
   x.onload=()=>res(x.status>=200&&x.status<300);x.onerror=x.onabort=()=>res(false);x.send(list[i])})}
  base+=list[i].size;row.classList.add(ok?'done':'fail');row.querySelector('i').style.width='100%';if(!ok)fails++;
  if(!current)break;
 }
 if(!current)say('ارسال لغو شد','bad');else say(fails?`${fa(fails)} فایل ارسال نشد`:'همهٔ فایل‌ها رسید ✓',fails?'bad':'ok');
 done();
}
let current_x=null;
function done(){busy=false;current=null;drop.style.pointerEvents='';$('#cancel').hidden=true}
$('#cancel').onclick=()=>{const id=current;current=null;current_x&&current_x.abort();if(id)fetch('cancel?sessionId='+encodeURIComponent(id),{method:'POST'})};
$('#sendText').onclick=async()=>{const t=$('#text').value.trim();if(!t)return;$('#sendText').disabled=true;
 try{const r=await prepare({t:{id:'t',fileName:'message.txt',size:new Blob([t]).size,fileType:'text/plain',preview:t}});
  say(r.status==204?'متن روی رایانه نمایش داده شد ✓':(reasons[r.status]||'ارسال متن انجام نشد'),r.status==204?'ok':'bad');if(r.status==204)$('#text').value=''}
 catch{say('ارتباط با رایانه برقرار نشد','bad')}finally{$('#sendText').disabled=false}};
// Files added on the PC later show up by themselves, unless something is being sent or typed.
const version='{{VERSION}}';
function online(ok,text){$('#dot').style.background=ok?'':'var(--bad)';$('#link').textContent=text||(ok?'متصل از طریق شبکهٔ محلی':'ارتباط با رایانه قطع است؛ پنجرهٔ «انتقال نزدیک» را باز نگه دارید')}
setInterval(async()=>{if(busy||document.hidden)return;
 try{const r=await fetch('version',{cache:'no-store'});online(r.ok,r.ok?'':reasons[404]);if(r.ok&&!busy&&!$('#text').value&&(await r.text())!==version)location.reload()}catch{online(false)}},4000);
</script></body></html>
""";
}
