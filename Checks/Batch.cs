using Studio;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using static BBDown.Core.Entity.Entity;

static class Batch
{
    // Only the metadata and media origin are local. WPF, scheduler, file transfer and muxing are real.
    public static void Run(int count)
    {
        var folder=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("Results","batch-"+Guid.NewGuid().ToString("N")[..8])));
        var video=Path.Combine(folder.FullName,"video.mp4");
        var audio=Path.Combine(folder.FullName,"audio.m4a");
        var ffmpeg=Path.Combine(AppContext.BaseDirectory,"Tools","ffmpeg.exe");
        using var make=Process.Start(ffmpeg,$"-nostdin -v error -f lavfi -i color=s=160x90:d=1 -f lavfi -i sine=duration=1 -map 0:v -c:v mpeg4 \"{video}\" -map 1:a -c:a aac \"{audio}\"");
        make.WaitForExit();
        if(make.ExitCode!=0)throw new Exception("Fixture creation failed");
        byte[] v=File.ReadAllBytes(video),a=File.ReadAllBytes(audio);
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var stop=new CancellationTokenSource();
        int requests=0;
        var server=Task.Run(async ()=>{
            while(!stop.IsCancellationRequested)
            {
                var client=await listener.AcceptTcpClientAsync(stop.Token);
                _=Respond(client);
            }
        });
        async Task Respond(TcpClient client)
        {
            using(client)
            {
                try
                {
                    var stream=client.GetStream();
                    using var reader=new StreamReader(stream);
                    var first=await reader.ReadLineAsync();
                    while(await reader.ReadLineAsync() is {Length:>0}){}
                    var data=first.Contains("GET /v")?v:a;
                    var number=Interlocked.Increment(ref requests);
                    await Task.Delay(25);
                    if(number==1)
                    {
                        await stream.WriteAsync("HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                        return;
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
                    await stream.WriteAsync(data);
                }
                catch(IOException){}
            }
        }
        string url="http://"+listener.LocalEndpoint;
        var tracks=new Tracks([new Video{id="1",dfn="test",baseUrl=url+"/video",codecs="mpeg4"}],
            [new Audio{id="2",dfn="test",baseUrl=url+"/audio",codecs="aac",dur=1,bandwith=128}],[]);
        var window=new MainWindow(null) {Opacity=0,ShowInTaskbar=false,TrackReader=(_,_)=>Task.FromResult(tracks),CompletionNotice=Console.WriteLine};
        window.Show();
        var loop=Dispatcher.CurrentDispatcher;
        loop.InvokeAsync(async ()=>{
            try
            {
                window.AutoOpen.IsChecked=false; window.Merge.IsChecked=true;
                window.Folder.Text=folder.FullName;
                window.Limit.SelectedIndex=3;
                window.Parts.ItemsSource=Enumerable.Range(1,count).Select(i=>new Part("1",new(i,"1",i.ToString(),"","测试 "+i,1,"",0),"Batch","")).ToList();
                window.Parts.SelectedIndex=0;
                window.SubBox.SelectedIndex=0;
                window.AddBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var jobs=window.Queue.Items.Cast<DownloadJob>().ToList();
                if(jobs.Count!=count)throw new Exception("Incorrect queue size");
                var peak=0;
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
                while(jobs.Any(x=>x.Active||x.State=="等待中"))
                {
                    peak=Math.Max(peak,jobs.Count(x=>x.Active));
                    await Task.Delay(25,deadline.Token);
                }
                var files=Directory.GetFiles(folder.FullName,"*.mkv",SearchOption.AllDirectories);
                Console.WriteLine($"batch={folder.Name} peak={peak} requests={requests} merged={files.Length} completed={jobs.Count(x=>x.State=="已完成")}");
                if(peak!=4||requests!=count*2+1||files.Length!=count||jobs.Any(x=>x.Percent!=100||x.State!="已完成")||files.Any(x=>new FileInfo(x).Length<1000))
                    throw new Exception("Batch failed: "+window.Logs.Text[..Math.Min(window.Logs.Text.Length,300)]);
            }
            catch(Exception ex){Console.WriteLine(ex.Message);Environment.ExitCode=1;}
            finally{stop.Cancel();window.Close();loop.InvokeShutdown();}
        });
        Dispatcher.Run();
    }
}

