using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Shamsa.Services;

internal record ModelPart(string Url,long Size,string Hash);
internal static class ModelTransfer
{
    static readonly HttpClient Client=new(new HttpClientHandler{UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
    static readonly SemaphoreSlim Gate=new(1);
    internal static ModelPart[] Parts(string key)=>key switch{
        "general"=>[
            new("https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesr-general-x4v3.pth",4885111,"8dc7edb9ac80ccdc30c3a5dca6616509367f05fbc184ad95b731f05bece96292"),
            new("https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesr-general-wdn-x4v3.pth",4885111,"1641f8c4464b9f097c9fdda5589273713f67cf59f3d909e0bd688f0cee269dca"),
        ],
        "faces"=>[
            new("https://github.com/TencentARC/GFPGAN/releases/download/v1.3.4/GFPGANv1.4.pth",348632874,"e2cd4703ab14f4d01fd1383a8a8b266f9a5833dacee8e6a79d3bf21a1b6be5ad"),
            new("https://github.com/opencv/opencv_zoo/raw/25f423d0e04c31a17254620e58febd7386da523b/models/face_detection_yunet/face_detection_yunet_2023mar.onnx",232589,"8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4"),
        ],
        "dust"=>[
            new("https://huggingface.co/unsloth/FLUX.2-klein-4B-GGUF/resolve/a09d5bb51ac4000ccd9643d10e9db3ed14200508/flux-2-klein-4b-Q4_0.gguf",2460394048,"d7d4c306c1ad9568a26d33cfd32a35aefdb180ca134e76e40d7acdf04b7e62f5"),
            new("https://huggingface.co/black-forest-labs/FLUX.2-klein-4B/resolve/e7b7dc27f91deacad38e78976d1f2b499d76a294/vae/diffusion_pytorch_model.safetensors",168120878,"ca70d2202afe6415bdbcb8793ba8cd99fd159cfe6192381504d6c4d3036e0f04"),
        ],
        "fine-detail"=>[
            new("https://huggingface.co/kandinskylab/Kandinsky-ImageSR-2.0/resolve/44f95143faaac940723baba66e82ad01e8f0cba7/transformer/config.json",737,"6ea93df1a9e2279ca858862bbe1b03b1c3fa4568c1c26961022005b0b550bf9f"),
            new("https://huggingface.co/kandinskylab/Kandinsky-ImageSR-2.0/resolve/44f95143faaac940723baba66e82ad01e8f0cba7/transformer/diffusion_pytorch_model.safetensors",7929931224,"ec04f8d456b197bb0281d0ea7bb263f096d4ba3899233fa5c2ff8aceea8796af"),
            new("https://huggingface.co/kandinskylab/Kandinsky-ImageSR-2.0/resolve/44f95143faaac940723baba66e82ad01e8f0cba7/vae/diffusion_pytorch_model.safetensors",167666902,"f5b59a26851551b67ae1fe58d32e76486e1e812def4696a4bea97f16604d40a3"),
        ],
        _=>throw new ArgumentException()
    };
    internal static async Task Install(string cli,string key,Action<string> progress,CancellationToken token){
        await Gate.WaitAsync(token);
        try{
            var files=new List<string>();
            var parts=Parts(key);
            foreach(var p in parts){
                string file=Cache(p);
                await Fetch(Client,p,file,s=>progress($"{key} · {files.Count+1}/{parts.Length} · {s}"),token);
                files.Add(file);
            }
            progress("در حال تأیید و نصب "+key);
            await RePixel.RunAsync(cli,["models","install-files",key,"--accept-terms",..files],token);
            foreach(var file in files)File.Delete(file);
        }finally{Gate.Release();}
    }
    static string Cache(ModelPart p)=>Path.Combine(AppPaths.DataDir,"Downloads",p.Hash+".part");
    internal static async Task Fetch(HttpClient client,ModelPart part,string file,Action<string> report,CancellationToken token){
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await using var target=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,131072,true);
        if(target.Length>part.Size)target.SetLength(0);
        for(int attempt=0;;attempt++){
            token.ThrowIfCancellationRequested();
            try{
                if(target.Length<part.Size){
                    long offset=target.Length;
                    report($"اتصال · {offset/1048576} از {part.Size/1048576} مگابایت");
                    using var request=new HttpRequestMessage(HttpMethod.Get,part.Url);
                    if(offset>0)request.Headers.Range=new(offset,null);
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(TimeSpan.FromSeconds(60));
                    using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,idle.Token);
                    if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable){target.SetLength(0);throw new IOException();}
                    response.EnsureSuccessStatusCode();
                    if(response.StatusCode==HttpStatusCode.PartialContent){
                        var range=response.Content.Headers.ContentRange;
                        if(range?.From!=offset||range.Length!=part.Size)throw new IOException();
                    }else target.SetLength(0);
                    target.Position=target.Length;
                    await using var input=await response.Content.ReadAsStreamAsync(idle.Token);
                    var buffer=new byte[131072];long last=0;
                    while(target.Length<part.Size){
                        idle.CancelAfter(TimeSpan.FromSeconds(60));
                        int n=await input.ReadAsync(buffer,idle.Token);
                        if(n==0||target.Length+n>part.Size)throw new IOException();
                        await target.WriteAsync(buffer.AsMemory(0,n),token);
                        if(Environment.TickCount64-last>=250){
                            report($"{100d*target.Length/part.Size:F1}٪ · {target.Length/1048576} از {part.Size/1048576} مگابایت");
                            last=Environment.TickCount64;
                        }
                    }
                }
                report("بررسی صحت فایل…");
                target.Position=0;
                if(Convert.ToHexStringLower(await SHA256.HashDataAsync(target,token))==part.Hash)return;
                target.SetLength(0);
                throw new InvalidDataException("فایل معتبر نیست. دریافت را دوباره شروع کنید.");
            }catch(Exception e)when(!token.IsCancellationRequested&&e is HttpRequestException or IOException or OperationCanceledException){
                if(attempt>=3)throw new IOException("دریافت کامل نشد. اتصال به سرور و فضای دیسک را بررسی کنید. برای ادامه دوباره دریافت را بزنید.",e);
                report($"تلاش مجدد {attempt+1} از ۳…");
                await Task.Delay(1500<<attempt,token);
            }
        }
    }
    internal static async Task<FileStream> Verified(string cli,CancellationToken token){
        var file=File.OpenRead(cli);
        try{
            if(Convert.ToHexStringLower(await SHA256.HashDataAsync(file,token))!="692c9e473fe6ff9f37a43dec84199789a5b887a0081b2f60700f1a537027ff32")
                throw new IOException("موتور ترمیم معتبر نیست. نگارخانه را دوباره نصب کنید.");
            return file;
        }catch{file.Dispose();throw;}
    }
}
