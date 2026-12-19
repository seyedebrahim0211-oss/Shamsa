using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Shamsa.Views;

internal static partial class QuickPanel
{
    static readonly HttpClient http=new(new HttpClientHandler {AllowAutoRedirect=false})
        { Timeout=TimeSpan.FromSeconds(75),MaxResponseContentBufferSize=4_000_000 };

    static UIElement Assistant()
    {
        var provider=new ComboBox {ItemsSource=new[]{"Gemini","OpenAI","Claude","OpenRouter"},SelectedIndex=0,Margin=new Thickness(4)};
        var key=new PasswordBox {Margin=new Thickness(4),Padding=new Thickness(6),FlowDirection=FlowDirection.LeftToRight};
        var model=Box("شناسه مدل");model.FlowDirection=FlowDirection.LeftToRight;
        string[] models=["gemini-2.5-flash","gpt-4.1-mini","claude-sonnet-4-5","openai/gpt-4.1-mini"];
        model.Text=models[0];
        var ask=Box("پرسش یا متن",true);
        var answer=Box("پاسخ",true);answer.IsReadOnly=true;
        var follow=new CheckBox { Content="همراه با آخرین پرسش و پاسخ",Foreground=System.Windows.Media.Brushes.White, Margin=new Thickness(6) };
        string last="";
        int revision=0;
        provider.SelectionChanged+=(_,_)=>{
            revision++;key.Clear();last="";answer.Clear();follow.IsChecked=false;
            model.Text=models[provider.SelectedIndex];
        };
        bool running=false;
        async Task Send(string prefix)
        {
            if(running)return;
            int id=provider.SelectedIndex,request=revision;
            var name=model.Text.Trim();
            var text=ask.Text.Trim();
            if(key.Password.Trim().Length==0 || text.Length==0 || name.Length==0 ||
                !name.All(c=>char.IsAsciiLetterOrDigit(c)||"_:.-/".Contains(c)) || name.Contains("..") || (id==0&&name.Contains('/')))
            {answer.Text="مدل، کلید و متن را بررسی کنید.";return;}
            var prompt=(follow.IsChecked==true?last:"")+"\n"+prefix+"\n"+text;
            string[] urls=[$"https://generativelanguage.googleapis.com/v1beta/models/{name}:generateContent",
                "https://api.openai.com/v1/chat/completions","https://api.anthropic.com/v1/messages","https://openrouter.ai/api/v1/chat/completions"];
            using var req=new HttpRequestMessage(HttpMethod.Post,urls[id]);
            if(id==0)req.Headers.Add("x-goog-api-key",key.Password.Trim());
            else if(id==2){req.Headers.Add("x-api-key",key.Password.Trim());req.Headers.Add("anthropic-version","2023-06-01");}
            else req.Headers.Authorization=new("Bearer",key.Password.Trim());
            req.Content=id==0?JsonContent.Create(new{contents=new[]{new{parts=new[]{new{text=prompt}}}}}):
                JsonContent.Create(new{model=name,max_tokens=2048,messages=new[]{new{role="user",content=prompt}}});
            running=true;
            answer.Text="در حال دریافت…";
            try
            {
                using var res=await http.SendAsync(req);
                if(request!=revision)return;
                if(!res.IsSuccessStatusCode){answer.Text=$"پاسخ سرویس {(int)res.StatusCode} · کلید، موجودی و نام مدل را بررسی کنید.";return;}
                using var doc=JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                var root=doc.RootElement;
                answer.Text=(id switch{
                    0=>root.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text"),
                    2=>root.GetProperty("content")[0].GetProperty("text"),
                    _=>root.GetProperty("choices")[0].GetProperty("message").GetProperty("content")
                }).GetString()??"";
                last=text+"\n"+answer.Text;
            }
            catch(Exception){if(request==revision)answer.Text="ارتباط یا خواندن پاسخ ناموفق بود.";}
            finally{running=false;}
        }
        var card=Card(Label("دستیار نگارخانه",20),Label("با ارسال، متن به سرویس انتخابی می‌رود و ممکن است هزینه داشته باشد. کلید فقط در همین صفحه می‌ماند."),
            provider,Label("مدل"),model,Label("کلید API شخصی"),key,ask,follow,
            Row(AsyncBtn("بپرس",()=>Send("")),AsyncBtn("ترجمه فارسی",()=>Send("به فارسی ترجمه کن")),AsyncBtn("خلاصه",()=>Send("خلاصه فارسی بنویس")),
                Btn("ثبت پاسخ به‌عنوان کار",()=>{if(last.Length>0 && last.EndsWith(answer.Text) && answer.Text.Length>0){Data.Tasks.Add(new(answer.Text));Save();Page(Agenda);}})),answer);
        card.Unloaded+=(_,_)=>{revision++;key.Clear();};
        return card;
    }
}
