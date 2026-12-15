using Studio;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BBDown;

class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if(args.FirstOrDefault()=="--persistence"){PersistenceCheck.Run(args[1],args[2]);return;}
        if(args.FirstOrDefault()=="--batch"){Batch.Run(int.Parse(args[1]));return;}
        if(args.FirstOrDefault()=="--online"){Online.Run(args);return;}
        var window=new MainWindow(null) {ShowInTaskbar=false,Opacity=0};
        window.Show();
        window.UpdateLayout();
        using var profile=System.Text.Json.JsonDocument.Parse("""{"uname":"哔哩_测试账号","mid":1234}""");
        window.UpdateAccountHeader(true,false,profile.RootElement);
        if(window.AccountName.Text!="哔哩_测试账号")throw new Exception("Nickname missing");
        window.UpdateAccountHeader(false,false,default);
        if(window.AccountName.Text!="登录 / 账户")throw new Exception("Logout label missing");
        Console.WriteLine("Account header passed");
        window.Close();
        Console.WriteLine("WPF loaded");
        Task.Run(async ()=>{
            await CheckRange(true);
            await CheckRange(false);
            if(args.Contains("--merge"))
            {
                var dir=Directory.CreateTempSubdirectory();
                var video=Path.Combine(dir.FullName,"sample.mp4");
                var audio=Path.Combine(dir.FullName,"sample.m4a");
                var target=Path.Combine(dir.FullName,"video.mkv");
                using var make=System.Diagnostics.Process.Start("ffmpeg.exe", $"-v error -f lavfi -i color=s=160x90:d=1 -f lavfi -i sine=duration=1 -map 0:v -c:v mpeg4 \"{video}\" -map 1:a -c:a aac \"{audio}\"");
                await make.WaitForExitAsync();
                await DownloadJob.Merge(video,audio,target,CancellationToken.None);
                if(new FileInfo(target).Length<1000)throw new Exception("Mux failed");
                Console.WriteLine("Mux passed");
                File.Delete(video);File.Delete(audio);File.Delete(target);dir.Delete();
            }
            if(args.Length>0 && !args[0].StartsWith("--"))
            {
                await BBDownUtil.CheckLogin("");
                var part=(await Media.Resolve(args[0])).First();
                Console.WriteLine(part.Name); if(string.IsNullOrEmpty(part.Pic)) throw new Exception("Missing cover");
                var tracks=await Media.Read(part,true);
                Console.WriteLine($"Video={tracks.Videos.Count} Audio={tracks.Audios.Count} Subs={tracks.Subs.Count}");
            }
        }).GetAwaiter().GetResult();
    }
    static async Task CheckRange(bool resume)
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());
        await File.WriteAllTextAsync(path+".part","abc");
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var reply=Task.Run(async ()=>{
            using var client=await server.AcceptTcpClientAsync();
            var stream=client.GetStream();
            using var reader=new StreamReader(stream);
            bool range=false;
            while(await reader.ReadLineAsync() is {Length:>0} line)
                range|=line.Equals("Range: bytes=3-",StringComparison.OrdinalIgnoreCase);
            if(!range)throw new Exception("Missing Range");
            var content=resume?"206 Partial Content\r\nContent-Range: bytes 3-5/6\r\nContent-Length: 3\r\n\r\ndef":"200 OK\r\nContent-Length: 6\r\n\r\nabcdef";
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 "+content));
        });
        var job=new DownloadJob(null,null);
        await job.Transfer("http://"+server.LocalEndpoint,path,0,100,new CancellationTokenSource(5000).Token);
        await reply;
        if(File.ReadAllText(path)!="abcdef")throw new Exception("Corrupt file");
        File.Delete(path);
        Console.WriteLine(resume?"Range passed":"Restart passed");
    }
}






