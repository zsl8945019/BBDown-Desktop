using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using BBDown;
using BBDown.Core;
using QRCoder;

namespace Studio;

public partial class MainWindow
{
    internal void UpdateAccountHeader(bool loggedIn,bool tv,JsonElement profile)
    {
        User.Text=tv?"TV 已登录":loggedIn?"网页已登录":"访客";
        AccountName.Text=loggedIn?"我的账户":"登录 / 账户";
        if(!loggedIn || profile.ValueKind!=JsonValueKind.Object)return;
        foreach(var key in new[]{"uname","name"})
        {
            if(profile.TryGetProperty(key,out var name) && name.ValueKind==JsonValueKind.String
                && !string.IsNullOrWhiteSpace(name.GetString()))
            {
                AccountName.Text=name.GetString()!;
                return;
            }
        }
        if(profile.TryGetProperty("mid",out var mid) && mid.ValueKind==JsonValueKind.Number && mid.TryGetInt64(out var uid) && uid>0)
            AccountName.Text=$"UID {uid}";
    }
    sealed class LoginFailure(string message):Exception(message);
    // 账户窗口关闭时取消二维码轮询。
    void Account(object sender,RoutedEventArgs e)
    {
        ShowAccount(false);
    }
    internal void ShowAccount(bool startWeb,Action<string>? signal=null)
    {
        if(jobs.Any(j=>j.Active)||busy){Log("请先暂停下载并等待解析结束");return;}
        var panel=new StackPanel{Margin=new Thickness(22)};
        var dialog=new Window{Title="B 站账户 · 登录保留 7 天",Owner=this,Icon=this.Icon,Content=panel,Width=380,Height=520,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var image=new Image{Width=206,Height=206};
        var note=new TextBlock{Text=activeSession is {} current
            ? $"本机登录保留至 {current.Expires.LocalDateTime:yyyy-MM-dd HH:mm}，可随时退出"
            : "登录信息将在本机加密保存 7 天，可随时退出",TextWrapping=TextWrapping.Wrap};
        var password=new PasswordBox{Padding=new Thickness(6),ToolTip="粘贴自己的 SESSDATA 或完整 Cookie"};
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        panel.Children.Add(row);panel.Children.Add(image);panel.Children.Add(note);
        panel.Children.Add(new TextBlock{Text="或输入 SESSDATA / Cookie",Margin=new Thickness(0,14,0,5)});
        panel.Children.Add(password);
        CancellationTokenSource? pending=null;
        dialog.Closed+=(_,_)=>pending?.Cancel();
        void Finish(string cookie,string token,JsonElement profile=default)
        {
            SetAccount(cookie,token,profile);
            dialog.Close();Changed(this,null!);
        }
        void ActionButton(StackPanel parent,string text,Action action)
        {
            var button=new Button{Content=text};button.Click+=(_,_)=>action();parent.Children.Add(button);
        }
        async void Start(bool tv,bool manual=false)
        {
            pending?.Cancel();pending=new();
            var ct=pending.Token;
            image.Source=null;
            try
            {
                string cookie=password.Password.Trim();
                string session="";
                using var auth=new HttpClient(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false});
                auth.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",BBDown.Core.Util.HTTPUtil.UserAgent);
                auth.DefaultRequestHeaders.Referrer=new Uri("https://www.bilibili.com/");
                if(!manual)
                {
                    note.Text="正在请求二维码…";
                    var values=BBDownUtil.GetTVLoginParms();
                    async Task<JsonElement> Request(bool poll,string key="")
                    {
                        string url="https://passport.bilibili.com/x/passport-login/web/qrcode/"+(poll?"poll?qrcode_key="+Uri.EscapeDataString(key)+"&source=main-fe-header":"generate?source=main-fe-header");
                        if(tv) url=poll?"https://passport.bilibili.com/x/passport-tv-login/qrcode/poll":"https://passport.snm0516.aisee.tv/x/passport-tv-login/qrcode/auth_code";
                        using var response=tv?await auth.PostAsync(url,new FormUrlEncodedContent(values.ToDictionary()),ct):await auth.GetAsync(url,ct);
                        response.EnsureSuccessStatusCode();
                        if(!tv && poll && response.Headers.TryGetValues("Set-Cookie",out var set))
                        {
                            var cookies=set.Select(value=>value.Split(';')[0].Trim())
                                .Where(value=>value.Split('=')[0] is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid");
                            session=string.Join("; ",cookies);
                        }
                        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
                    }
                    var data=(await Request(false)).GetProperty("data");
                    var key=data.GetProperty(tv?"auth_code":"qrcode_key").ToString();
                    if(tv)
                    {
                        values.Set("auth_code",key);values.Set("ts",BBDownUtil.GetTimeStamp(true));values.Remove("sign");
                        values.Add("sign",BBDownUtil.GetSign(BBDownUtil.ToQueryString(values)));
                    }
                    using var qr=QRCodeGenerator.GenerateQrCode(data.GetProperty("url").ToString(),QRCodeGenerator.ECCLevel.M);
                    using var png=new PngByteQRCode(qr);
                    ct.ThrowIfCancellationRequested();
                    image.Source=ImageOf(png.GetGraphic(6));note.Text="请扫码并在手机上确认";
                    signal?.Invoke("QR_READY");
                    pending.CancelAfter(TimeSpan.FromMinutes(3));
                    while(true)
                    {
                        await Task.Delay(1800,ct);
                        var result=await Request(true,key);
                        ct.ThrowIfCancellationRequested();
                        var state=tv?result:result.GetProperty("data");
                        var code=state.GetProperty("code").ToString();
                        if(code=="86038")throw new LoginFailure("二维码已过期，请重新点击扫码");
                        if(code!="86101" && code!="86039") signal?.Invoke("POLL "+code);
                        if(code=="86090")note.Text="请在手机上确认登录";
                        if(code!="0")continue;
                        if(tv){var dataTV=result.GetProperty("data");Finish("",dataTV.GetProperty("access_token").ToString(),dataTV);return;}
                        if(session.Contains("SESSDATA="))
                        {
                            signal?.Invoke("SESSION_HEADER");
                            cookie=session;
                        }
                        else
                        {
                            signal?.Invoke("SESSION_FALLBACK");
                            var query=new Uri(state.GetProperty("url").ToString()).Query.TrimStart('?');
                            cookie=string.Join("; ",query.Split('&').Where(v=>v.StartsWith("SESSDATA=")||v.StartsWith("bili_jct=")||v.StartsWith("DedeUserID=")));
                        }
                        break;
                    }
                }
                if(cookie.Length==0) throw new Exception("请输入登录信息");
                if(!cookie.Contains('=')) cookie="SESSDATA="+cookie;
                using var req=new HttpRequestMessage(HttpMethod.Get,"https://api.bilibili.com/x/web-interface/nav");
                req.Headers.Add("Cookie",cookie);
                using var res=await auth.SendAsync(req,ct);
                var nav=JsonSerializer.Deserialize<JsonElement>(await res.Content.ReadAsStringAsync(ct));
                signal?.Invoke("NAV "+nav.GetProperty("code").GetInt32());
                if(!nav.TryGetProperty("data",out var account)||account.ValueKind!=JsonValueKind.Object
                   || !account.TryGetProperty("isLogin",out var valid)||!valid.GetBoolean())
                    throw new LoginFailure("账号校验未通过，接口状态 "+nav.GetProperty("code").GetInt32());
                ct.ThrowIfCancellationRequested();Finish(cookie,"",account);
            }
            catch(OperationCanceledException){if(pending.Token==ct)note.Text="登录已取消或超时";}
            catch(LoginFailure err){signal?.Invoke(err.Message);if(!ct.IsCancellationRequested)note.Text=err.Message;}
            catch(Exception ex){signal?.Invoke("LOGIN_ERROR "+ex.GetType().Name);if(!ct.IsCancellationRequested)note.Text="登录失败，请检查网络、登录信息或刷新二维码";}
        }
        ActionButton(row,"网页扫码",()=>Start(false));ActionButton(row,"TV 扫码",()=>Start(true));ActionButton(row,"退出登录",()=>Finish("",""));
        ActionButton(panel,"验证登录",()=>Start(false,true));
        if(startWeb) dialog.ContentRendered+=(_,_)=>Start(false);
        dialog.ShowDialog();
    }
}





