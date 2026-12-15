using System.IO;
using System.Text;
using System.Text.Json;
using Studio;
using BBDown.Core;

static class PersistenceCheck
{
    public static void Run(string folder,string phase)
    {
        var initial=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var time=initial;
        if(phase=="before")time=initial.AddDays(7).AddSeconds(-1);
        if(phase is "after" or "logout")time=initial.AddDays(7);
        var session=Path.Combine(folder,"session.dat");
        var settings=Path.Combine(folder,"settings.json");
        var target=Path.Combine(folder,"测试目录 A");
        const string cookie="SESSDATA=test-persistence-value";
        const string token="test-tv-session";
        using var json=JsonDocument.Parse("""{"uname":"测试用户"}""");
        var w=new MainWindow(folder,()=>time){Opacity=0,ShowInTaskbar=false};
        switch(phase)
        {
            case "write":
                w.Show();
                w.Tabs.SelectedIndex=2;
                w.UpdateLayout();
                w.SettingsFolder.Text=target;
                if(w.Folder.Text!=target)throw new Exception("Settings binding failed");
                w.SetAccount(cookie,"",json.RootElement);
                w.Close();
                if(!File.Exists(settings)||!File.Exists(session)||
                    File.ReadAllText(settings).Contains(cookie)||
                    Encoding.UTF8.GetString(File.ReadAllBytes(session)).Contains(cookie))
                    throw new Exception("Files missing or not protected");
                break;
            case "before":
                if(w.Folder.Text!=target||Config.COOKIE!=cookie||w.AccountName.Text!="测试用户")
                    throw new Exception("Restart restore failed");
                w.Folder.Text=target+"2";
                w.Close();
                break;
            case "after":
                if(w.Folder.Text!=target+"2"||Config.COOKIE!=""||File.Exists(session)||w.AccountName.Text!="登录 / 账户")
                    throw new Exception("Expiry or path update failed");
                w.SetAccount("",token,json.RootElement);
                w.Close();
                break;
            case "logout":
                if(Config.TOKEN!=token||w.User.Text!="TV 已登录")throw new Exception("TV restore failed");
                w.SetAccount("","");
                if(File.Exists(session)||Config.TOKEN!="")throw new Exception("Logout failed");
                w.SetAccount(cookie,"",json.RootElement);
                time=time.AddDays(7);
                if(!w.ExpireIfNeeded()||File.Exists(session)||Config.COOKIE!="")throw new Exception("Running expiry failed");
                w.Close();
                break;
            default: throw new Exception("Unknown phase");
        }
        Console.WriteLine("PASS "+phase);
    }
}

