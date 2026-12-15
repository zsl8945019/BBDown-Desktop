using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BBDown;
using BBDown.Core;
using Microsoft.Win32;

namespace Studio;

record Settings(string Folder,string Proxy,int Limit,bool Merge,bool Subs,bool Open);
public partial class MainWindow : Window
{
    readonly string? config;
    Settings saved;
    readonly DispatcherTimer folderTimer=new(){Interval=TimeSpan.FromMilliseconds(650)};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(850)};
    readonly ObservableCollection<DownloadJob> jobs=new();
    internal Func<Part,bool,Task<Tracks>> TrackReader {get;init;}=Media.Read;
    Tracks? tracks;
    int revision,preview;
    bool busy;
    public MainWindow():this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BBDownDesktop")) { }

    internal MainWindow(string? profileDir,Func<DateTimeOffset>? clock=null)
    {
        if(profileDir!=null)
        {
            config=Path.Combine(profileDir,"settings.json");
            sessionPath=Path.Combine(profileDir,"session.dat");
        }
        now=clock??(()=>DateTimeOffset.UtcNow);
        InitializeComponent();
        Queue.ItemsSource=jobs;
        Limit.ItemsSource=Enumerable.Range(1,8);
        Settings s=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"BBDown"),"",2,true,false,false);
        try
        {
            if(File.Exists(config)) s=JsonSerializer.Deserialize<Settings>(File.ReadAllText(config))??s;
            if(s.Proxy.Length>0) System.Net.Http.HttpClient.DefaultProxy=new WebProxy(s.Proxy);
        }
        catch(Exception ex){Log(ex.Message);}
        saved=s;
        Folder.Text=s.Folder; Proxy.Text=s.Proxy; Limit.SelectedIndex=Math.Clamp(s.Limit,1,8)-1;
        Merge.IsChecked=s.Merge; Subs.IsChecked=s.Subs; AutoOpen.IsChecked=s.Open;
        folderTimer.Tick+=(_,_)=>RememberFolder();
        Folder.TextChanged+=(_,_)=>{folderTimer.Stop();folderTimer.Start();};
        Closed+=(_,_)=>{RememberFolder(); expiryTimer.Stop();debounce.Stop();};
        RestoreAccount();
        debounce.Tick+=Parse;
        AddBtn.IsEnabled=false;
        Closing+=(_,e)=>{
            if(!jobs.Any(j=>j.Active || j.State=="等待中")) return;
            e.Cancel=true;
            foreach(var j in jobs) j.Pause();
            Log("正在暂停队列。退出后不会保留队列，确认退出请再次关闭。");
        };
    }
    void Log(string message)
    {
        message=Regex.Replace(message,@"https?://\S+","[链接]");
        Status.Text=message;
        Logs.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
        Logs.ScrollToEnd();
    }
    void Browse(object sender,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog();
        if(d.ShowDialog(this)==true){Folder.Text=d.FolderName;RememberFolder();}
    }
    string DirectoryPath()=>Path.IsPathFullyQualified(Folder.Text.Trim())?Path.GetFullPath(Folder.Text.Trim()):throw new Exception("请指定完整保存路径");
    void RememberFolder()
    {
        folderTimer.Stop();
        if(config==null || !Path.IsPathFullyQualified(Folder.Text.Trim()))return;
        try
        {
            var folder=DirectoryPath();
            if(folder!=saved.Folder && !File.Exists(folder))
                SaveSettings(saved with {Folder=folder});
        }
        catch(Exception ex){Log("保存目录失败 · "+ex.Message);}
    }
    void SaveSettings(Settings value)
    {
        if(config!=null)WriteAtomic(config,JsonSerializer.SerializeToUtf8Bytes(value));
        saved=value;
    }
    void Save(object sender,RoutedEventArgs e)
    {
        try
        {
            var proxy=Proxy.Text.Trim();
            if(proxy!="" && (!Uri.TryCreate(proxy,UriKind.Absolute,out var u)||u.Scheme!="http"||u.UserInfo!="")) throw new Exception("请输入无账号密码的 HTTP 代理地址");
            SaveSettings(new Settings(DirectoryPath(),proxy,Limit.SelectedIndex+1,Merge.IsChecked==true,Subs.IsChecked==true,AutoOpen.IsChecked==true));
            Log("设置已保存，代理重启后生效"); Pump();
        }
        catch(Exception ex){Log(ex.Message);}
    }
    void Changed(object sender,TextChangedEventArgs e)
    {
        ++revision; debounce.Stop();
        Parts.ItemsSource=null; Count.Text="视频与分 P";
        if(Input.Text.Trim().Length>0) debounce.Start();
    }
    async void Parse(object? sender,EventArgs e)
    {
        debounce.Stop();
        if(busy){debounce.Start();return;}
        var version=++revision;
        busy=true; ParseBtn.IsEnabled=false;
        Parts.ItemsSource=null;
        try
        {
            Log("正在解析链接…");
            await CheckSession();
            var items=new List<Part>();
            foreach(var link in Input.Text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
            {
                if(version!=revision) return;
                try {items.AddRange(await Media.Resolve(link));}
                catch(Exception ex){Log("解析失败 · "+ex.Message);}
            }
            if(version!=revision) return;
            var parts=items.GroupBy(x=>(x.Page.aid,x.Page.cid)).Select(g=>g.FirstOrDefault(x=>x.Pick)??g.First()).ToList();
            if(parts.Count==0){Log("未找到可下载的视频，请查看运行日志");return;}
            Parts.ItemsSource=parts;
            var collection=parts[0].Collection;
            Count.Text=collection!=null && parts.All(p=>p.Collection==collection)
                ? $"合集 · {collection}   ({parts.Count} 项)" : $"视频与分 P   ·   {parts.Count} 项";
            Parts.SelectedItem=parts.FirstOrDefault(p=>p.Pick)??parts[0];
            Parts.ScrollIntoView(Parts.SelectedItem);
        }
        catch(Exception ex){Log(ex.Message);}
        finally {busy=false;ParseBtn.IsEnabled=true;}
    }
    static BitmapImage ImageOf(byte[] data)
    {
        using var stream=new MemoryStream(data);
        var image=new BitmapImage();
        image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();
        return image;
    }
    async Task LoadCover(string url,int version)
    {
        try
        {
            var bytes=await Media.Net.GetByteArrayAsync(url.Replace("http://","https://"));
            if(version==preview) Cover.Source=ImageOf(bytes);
        }
        catch {if(version==preview) Log("封面加载失败");}
    }
    async void SelectPart(object sender,SelectionChangedEventArgs e)
    {
        int version=++preview;
        AddBtn.IsEnabled=false; tracks=null; Cover.Source=null;TitleText.Text="等待解析";
        VideoBox.ItemsSource=AudioBox.ItemsSource=SubBox.ItemsSource=null;
        if(Parts.SelectedItem is not Part p)return;
        TitleText.Text=p.Title; TitleText.ToolTip=p.Name;
        _=LoadCover(p.Pic,version);
        try
        {
            Log("正在读取轨道…");
            var t=await TrackReader(p,true);
            if(version!=preview)return;
            tracks=t;
            VideoBox.ItemsSource=t.Videos.Select(x=>$"{x.dfn} · {x.codecs} · {x.bandwith} kbps").Prepend("自动 · 最高码率");
            AudioBox.ItemsSource=t.Audios.Select(x=>$"{x.codecs} · {x.bandwith} kbps").Prepend(t.Audios.Count>0?"自动 · 最高音质":"无独立音轨");
            SubBox.ItemsSource=t.Subs.Select(x=>x.lan).Prepend("全部可用字幕").Prepend("不保存字幕");
            VideoBox.SelectedIndex=AudioBox.SelectedIndex=0; SubBox.SelectedIndex=Subs.IsChecked==true?1:0;
            AddBtn.IsEnabled=true; Log("轨道已就绪，当前选项应用于所有勾选项");
        }
        catch(Exception ex){if(version==preview)Log("读取轨道失败 · "+ex.Message);}
    }
    void All(object sender,RoutedEventArgs e)
    {
        var parts=Parts.Items.Cast<Part>().ToList();
        var pick=parts.Any(p=>!p.Pick);
        foreach(var p in parts)p.Pick=pick;
        Parts.Items.Refresh();
    }
    void Add(object sender,RoutedEventArgs e)
    {
        if(tracks==null)return;
        try
        {
            var v=tracks.Videos.ElementAtOrDefault(VideoBox.SelectedIndex-1);
            var a=tracks.Audios.ElementAtOrDefault(AudioBox.SelectedIndex-1);
            var sub=SubBox.SelectedIndex switch {0=>null,1=>"*",_=>tracks.Subs[SubBox.SelectedIndex-2].lan};
            var opt=new Options(DirectoryPath(),v?.id,v?.codecs,a?.id,sub,Merge.IsChecked==true);
            var chosen=Parts.Items.Cast<Part>().Where(p=>p.Pick).ToList();
            if(chosen.Count==0){Log("请勾选至少一项");return;}
            foreach(var p in chosen) jobs.Add(new(p,opt,TrackReader));
            Tabs.SelectedIndex=1;Pump();
        }
        catch(Exception ex){Log(ex.Message);}
    }
    void Pump()
    {
        ExpireIfNeeded();
        while(jobs.Count(x=>x.Active)<=Limit.SelectedIndex && jobs.FirstOrDefault(x=>x.State=="等待中") is {} job)
            _=Execute(job);
    }
    internal Action<string>? CompletionNotice {get;set;}
    async Task Execute(DownloadJob job)
    {
        try
        {
            await job.Run();
            if(job.State=="已完成")
            {
                Log("已完成 · "+job.Name);
                if(AutoOpen.IsChecked==true) ShowFolder(job.Folder);
                
            }
        }
        catch(Exception ex){Log(job.Name+" · "+ex.Message);}
        finally{_ = Dispatcher.BeginInvoke(Pump);}
        if(!jobs.Any(x=>x.Active||x.State=="等待中") && job.State!="已暂停")
        {
            var summary=$"已完成 {jobs.Count(j=>j.State=="已完成")} 项，失败 {jobs.Count(j=>j.State=="失败")} 项。";
            if(CompletionNotice!=null) CompletionNotice(summary); else MessageBox.Show(this,summary,"队列已处理");
        }
    }
    void Pause(object s,RoutedEventArgs e)=>(Queue.SelectedItem as DownloadJob)?.Pause();
    void Resume(object s,RoutedEventArgs e)
    {
        if(Queue.SelectedItem is DownloadJob {Active:false,State:"已暂停" or "失败"} j){j.Set("等待中");Pump();}
    }
    void Remove(object s,RoutedEventArgs e)
    {
        if(Queue.SelectedItem is not DownloadJob j)return;
        if(j.Active){j.Pause();Log("暂停完成后可删除任务");return;}
        jobs.Remove(j);Log("已移除任务，磁盘文件保留");
    }
    static void ShowFolder(string path)=>Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={path}});
    void Open(object s,RoutedEventArgs e)
    {
        try{ShowFolder((Queue.SelectedItem as DownloadJob)?.Folder??DirectoryPath());}
        catch(Exception ex){Log(ex.Message);}
    }
}




