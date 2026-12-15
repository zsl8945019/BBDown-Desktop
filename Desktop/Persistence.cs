using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using BBDown;
using BBDown.Core;

namespace Studio;

public partial class MainWindow
{
    sealed record Session(string Cookie,string Token,string Name,DateTimeOffset Created)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTimeOffset Expires=>Created.AddDays(7);
    }

    readonly string? sessionPath;
    readonly Func<DateTimeOffset> now;
    readonly DispatcherTimer expiryTimer=new();
    Session? activeSession;

    static void WriteAtomic(string file,byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,data);
            File.Move(temp,file,true);
        }
        finally { File.Delete(temp); }
    }

    internal void SetAccount(string cookie,string token,JsonElement profile=default)
    {
        expiryTimer.Stop();
        Config.COOKIE=cookie;
        Config.TOKEN=token;
        bool loggedIn=cookie.Length!=0||token.Length!=0;
        UpdateAccountHeader(loggedIn,token.Length!=0,profile);
        activeSession=loggedIn?new Session(cookie,token,AccountName.Text,now()):null;
        if(loggedIn)ScheduleExpiry();
        if(sessionPath==null)return;
        if(activeSession==null){DeleteSession();return;}
        try
        {
            byte[] plain=JsonSerializer.SerializeToUtf8Bytes(activeSession);
            try
            {
                var encrypted=ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser);
                WriteAtomic(sessionPath,encrypted);
            }
            finally {CryptographicOperations.ZeroMemory(plain);}
            Log($"登录成功，本机保留至 {activeSession.Expires.LocalDateTime:yyyy-MM-dd HH:mm}");
        }
        catch(Exception)
        {
            Log("未能加密保存登录信息，本次登录仅在当前窗口有效。");
            DeleteSession();
        }
    }

    void DeleteSession()
    {
        if(sessionPath==null)return;
        try {File.Delete(sessionPath);}
        catch(Exception){Log("本机登录缓存清除失败，请检查用户目录权限。");}
    }

    void RestoreAccount()
    {
        expiryTimer.Tick+=(_,_)=>ScheduleExpiry();
        if(sessionPath==null || !File.Exists(sessionPath))return;
        try
        {
            var plain=ProtectedData.Unprotect(File.ReadAllBytes(sessionPath),null,DataProtectionScope.CurrentUser);
            try {activeSession=JsonSerializer.Deserialize<Session>(plain)??throw new InvalidDataException();}
            finally {CryptographicOperations.ZeroMemory(plain);}
            if(activeSession.Cookie.Length==0 && activeSession.Token.Length==0)throw new InvalidDataException();
            if(ExpireIfNeeded())return;
            Config.COOKIE=activeSession.Cookie;
            Config.TOKEN=activeSession.Token;
            UpdateAccountHeader(true,Config.TOKEN.Length!=0,default);
            AccountName.Text=activeSession.Name;
            ScheduleExpiry();
            if(Config.COOKIE.Length!=0)Loaded+=async (_,_)=>await CheckSession();
        }
        catch(Exception)
        {
            Log("无法读取本机登录信息，请重新登录。");
            SetAccount("","");
        }
    }

    void ScheduleExpiry()
    {
        expiryTimer.Stop();
        if(ExpireIfNeeded() || activeSession==null)return;
        // Recheck after sleep or clock changes without extending the original deadline.
        expiryTimer.Interval=TimeSpan.FromSeconds(Math.Clamp((activeSession.Expires-now()).TotalSeconds,1,60));
        expiryTimer.Start();
    }

    internal bool ExpireIfNeeded()
    {
        if(activeSession==null)return false;
        var utc=now();
        if(utc>=activeSession.Created && utc<activeSession.Expires)return false;
        Log("本机登录已过期，请重新登录。");
        SetAccount("","");
        return true;
    }

    async Task CheckSession()
    {
        ExpireIfNeeded();
        var session=activeSession;
        await BBDownUtil.CheckLogin(Config.COOKIE,()=>{
            if(session==null || session.Cookie.Length==0 || !ReferenceEquals(session,activeSession) || !IsLoaded)return;
            Log("B 站登录已失效，请重新登录。");
            SetAccount("","");
        });
    }
}
