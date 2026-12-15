using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Studio;
using BBDown;
using BBDown.Core;

static class Online
{
    public static void Run(string[] args)
    {
        bool login=args.Contains("--login");
        var w=new MainWindow(null) {ShowInTaskbar=login,Opacity=login?1:0};
        w.Show();
        w.CompletionNotice=Console.WriteLine;
        var loop=Dispatcher.CurrentDispatcher;
        loop.InvokeAsync(async ()=>{
            try
            {
                if(login)
                {
                    w.ShowAccount(true,Console.WriteLine);
                    if(Config.COOKIE=="" || !await BBDownUtil.CheckLogin(Config.COOKIE))
                        throw new Exception("Login not confirmed");
                    Console.WriteLine("NAV_AUTHENTICATED");
                }
                foreach(var input in args.Skip(1).Where(a=>!a.StartsWith("--")))
                {
                    var folder=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("Results",Guid.NewGuid().ToString("N")[..8])));
                    w.Folder.Text=folder.FullName;
                    w.AutoOpen.IsChecked=false;
                    w.Merge.IsChecked=true;
                    w.Tabs.SelectedIndex=0;
                    w.Input.Text=input;
                    await Until(()=>w.AddBtn.IsEnabled || w.Status.Text.Contains("失败") || w.Status.Text.Contains("未找到"),60);
                    if(!w.AddBtn.IsEnabled)throw new Exception("No playable tracks");
                    var parts=w.Parts.Items.Cast<Part>().ToList();
                    var selected=(Part)w.Parts.SelectedItem;
                    if(input.Contains("/ep") && (!input.EndsWith("ep"+selected.Page.epid)||parts.Count(x=>x.Pick)!=1))throw new Exception("Wrong episode selection");
                    if(args.Contains("--collection"))
                    {
                        Console.WriteLine($"{w.Count.Text} selected={selected.Page.index} picked={parts.Count(p=>p.Pick)} unique={parts.Select(p=>p.Id).Distinct().Count()}");
                        if(selected.Collection==null || !selected.Pick || parts.Count(p=>p.Pick)!=1 ||
                           parts.Any(p=>p.Id!=p.Page.aid||p.Page.dur<=0||string.IsNullOrWhiteSpace(p.Pic)))throw new Exception("Collection mismatch");
                        w.Parts.SelectedItem=parts.First(p=>p.Id!=selected.Id);
                        await Until(()=>w.AddBtn.IsEnabled || w.Status.Text.Contains("失败"),60);
                        if(!w.AddBtn.IsEnabled)throw new Exception("Cannot switch collection tracks");
                        w.AllBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if(parts.Any(p=>!p.Pick)||!w.AddBtn.IsEnabled)throw new Exception("Select all failed");
                        Console.WriteLine($"Checked={parts.Count(p=>p.Pick)}");
                        w.AllBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if(parts.Any(p=>p.Pick))throw new Exception("Deselect all failed");
                        Console.WriteLine($"Other item tracks={w.VideoBox.Items.Count-1} audio={w.AudioBox.Items.Count-1}");
                        continue;
                    }
                    bool multi=args.Contains("--multi");
                    foreach(var p in parts)p.Pick=multi||p==selected;
                    w.Limit.SelectedIndex=1;
                    w.Parts.SelectedItem=selected;
                    await Until(()=>w.AddBtn.IsEnabled || w.Status.Text.Contains("失败") || w.Status.Text.Contains("未找到"),60);
                    if(!w.AddBtn.IsEnabled)throw new Exception("No playable tracks");
                    Console.WriteLine($"Parts={parts.Count} Episode={selected.Page.epid} duration={selected.Page.dur} tracks={w.VideoBox.Items.Count-1} audio={w.AudioBox.Items.Count-1} folder={folder.Name}");
                    if(args.Contains("--probe"))continue;
                    w.AddBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(multi)
                    {
                        var jobs=w.Queue.Items.Cast<DownloadJob>().ToList();
                        await Until(()=>jobs.All(j=>j.State=="已完成"||j.State=="失败"),600);
                        Console.WriteLine($"batch={folder.Name} done={jobs.Count(x=>x.State=="已完成")}");
                        if(jobs.Any(x=>x.State=="失败"))throw new Exception("Online batch failed");
                        continue;
                    }
                    var job=w.Queue.Items.Cast<DownloadJob>().Last();
                    await Until(()=>job.State is "已完成" or "失败",600);
                    if(job.State!="已完成") throw new Exception("Download failed");
                    var file=Directory.GetFiles(folder.FullName,"video.mkv",SearchOption.AllDirectories).Single();
                    Console.WriteLine($"Complete bytes={new FileInfo(file).Length} path={folder.Name}");
                }
            }
            catch(Exception ex)
            {
                Console.WriteLine(ex.GetType().Name+": "+ex.Message);
                Console.WriteLine(w.Logs.Text);
                Environment.ExitCode=1;
            }
            finally{w.Close();loop.InvokeShutdown();}
        });
        Dispatcher.Run();
    }
    static async Task Until(Func<bool> ready,int seconds)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while(!ready())await Task.Delay(150,timeout.Token);
    }
}





