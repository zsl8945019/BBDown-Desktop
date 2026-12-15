using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using BBDown.Core.Util;

namespace Studio;

record Options(string Folder,string? VideoId,string? Codec,string? AudioId,string? Subtitle,bool Merge);
class DownloadJob(Part part,Options options,Func<Part,bool,Task<Tracks>>? readTracks=null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name=>part.Name;
    public string Folder=>options.Folder;
    public string State {get; private set;}="等待中";
    public double Percent {get; private set;}
    public string Speed {get; private set;}="—";
    public string Left {get; private set;}="—";
    public bool Active=>stop!=null;
    CancellationTokenSource? stop;
    string? videoKey, audioKey;
    string? work;
    string? destination;
    readonly string tag=Guid.NewGuid().ToString("N")[..8];
    public void Set(string state)
    {
        State=state;
        Speed=Left="—";
        Notify();
    }
    void Notify()=>PropertyChanged?.Invoke(this,new(null));
    public void Pause()
    {
        if(Active) {Set("暂停中");stop!.Cancel();}
        else if(State=="等待中") Set("已暂停");
    }
    static string Safe(string value)
    {
        var s=string.Concat(value.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c));
        return s[..Math.Min(90,s.Length)].TrimEnd(' ','.');
    }
    public async Task Run()
    {
        using var source=new CancellationTokenSource();
        stop=source;
        var ct=source.Token;
        try
        {
            Set("获取轨道");
            var t=await (readTracks??Media.Read)(part,options.Subtitle!=null);
            ct.ThrowIfCancellationRequested();
            var video=options.VideoId==null?t.Videos.First():t.Videos.FirstOrDefault(x=>x.id==options.VideoId && x.codecs==options.Codec)
                ??throw new Exception("该分 P 无所选清晰度或编码，请重新选择");
            var audio=options.AudioId==null?t.Audios.FirstOrDefault():t.Audios.FirstOrDefault(x=>x.id==options.AudioId)
                ??throw new Exception("该分 P 无所选音轨");
            // Pin auto-selection so refreshed URLs never resume a different representation.
            string chosenVideo=video.id+"|"+video.codecs+"|"+video.bandwith;
            string chosenAudio=audio==null?"none":audio.id+"|"+audio.codecs+"|"+audio.bandwith;
            videoKey??=chosenVideo;
            audioKey??=chosenAudio;
            if(videoKey!=chosenVideo || audioKey!=chosenAudio)
                throw new IOException("可用轨道已变化，请重新添加任务，避免续传错轨");
            Directory.CreateDirectory(Folder);
            destination??=Path.Combine(Folder,$"P{part.Page.index} {Safe(part.Page.title.Length>0?part.Page.title:part.Title)} [{tag}]");
            work??=destination+".partial";
            Directory.CreateDirectory(work);
            string FileAt(string file)=>Path.Combine(work,file);
            var v=FileAt("video.mp4");
            var a=FileAt("audio.m4a");
            Set("下载中");
            double split=audio==null?99:88;
            await Download(video.baseUrl,v,0,split,ct);
            if(audio!=null) await Download(audio.baseUrl,a,split,99-split,ct);
            if(options.Subtitle!=null)
            {
                Set("保存字幕");
                var selected=t.Subs.Where(x=>options.Subtitle=="*"||x.lan==options.Subtitle).ToArray();
                if(selected.Length==0 && options.Subtitle!="*") throw new Exception("该分 P 无所选字幕");
                foreach(var s in selected)
                {
                    ct.ThrowIfCancellationRequested();
                    await SubUtil.SaveSubtitleAsync(s.url,FileAt("subtitle."+Safe(s.lan)+".srt"));
                }
            }
            ct.ThrowIfCancellationRequested();
            if(options.Merge && audio!=null)
            {
                Set("合并中");
                await Merge(v,a,FileAt("video.mkv"),ct);
                ct.ThrowIfCancellationRequested();
                File.Delete(v); File.Delete(a);
            }
            Directory.Move(work,destination);
            Percent=100; Set("已完成");
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){Set("已暂停");}
        catch {Set("失败"); throw;}
        finally {stop=null;}
    }
    async Task Download(string url,string path,double start,double weight,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                Set("下载中");
                await Transfer(url,path,start,weight,ct);
                return;
            }
            catch(Exception ex) when(attempt<2 && !ct.IsCancellationRequested &&
                (ex is HttpRequestException { StatusCode:null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout }
                    or TaskCanceledException or HttpIOException))
            {
                Set("重试中");
                await Task.Delay(TimeSpan.FromSeconds(1<<attempt),ct);
            }
        }
    }
    // Range 不可用时重写当前轨道，避免把整段内容追加到残片。
    internal async Task Transfer(string url,string path,double start,double weight,CancellationToken ct)
    {
        if(File.Exists(path)) return;
        var partial=path+".part";
        long offset=File.Exists(partial)?new FileInfo(partial).Length:0;
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(offset>0) request.Headers.Range=new RangeHeaderValue(offset,null);
        using var response=await Media.Net.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable && offset>0)
        {
            File.Delete(partial); await Transfer(url,path,start,weight,ct); return;
        }
        response.EnsureSuccessStatusCode();
        var h=response.Content.Headers;
        if(response.StatusCode!=HttpStatusCode.PartialContent) offset=0;
        else if(h.ContentRange?.From!=offset) throw new IOException("续传位置不一致");
        long? total=h.ContentRange?.Length??(h.ContentLength+offset);
        using var stream=await response.Content.ReadAsStreamAsync(ct);
        long received=0, tick=0;
        var watch=Stopwatch.StartNew();
        await using(var output=new FileStream(partial,offset==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None,81920,true))
        {
            var buffer=new byte[131072];
            int n;
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            while(true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                try { n=await stream.ReadAsync(buffer,idle.Token).ConfigureAwait(false); }
                catch(OperationCanceledException) when(!ct.IsCancellationRequested) {throw new TaskCanceledException("读取超时");}
                idle.CancelAfter(Timeout.Infinite);
                if(n==0)break;
                await output.WriteAsync(buffer.AsMemory(0,n),ct);
                received+=n;
                if(watch.ElapsedMilliseconds-tick<300) continue;
                tick=watch.ElapsedMilliseconds;
                double rate=received/watch.Elapsed.TotalSeconds;
                Speed=$"{rate/1048576:F2} MB/s";
                if(total>0)
                {
                    Percent=start+weight*(offset+received)/total.Value;
                    Left=TimeSpan.FromSeconds(Math.Max(0,(total.Value-offset-received)/rate)).ToString(@"hh\:mm\:ss");
                }
                Notify();
            }
        }
        if(received==0 || (total.HasValue && received+offset!=total)) throw new IOException("轨道长度异常，请重试");
        File.Move(partial,path);
    }
    internal static async Task Merge(string video,string audio,string target,CancellationToken ct)
    {
        var executable=Path.Combine(AppContext.BaseDirectory,"Tools","ffmpeg.exe");
        if(!File.Exists(executable)) executable=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified).Select(dir=>Path.Combine(dir,"ffmpeg.exe")).FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("未找到 FFmpeg，请安装并加入 PATH，或取消自动合并");
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
        foreach(var arg in new[]{"-nostdin","-loglevel","error","-y","-protocol_whitelist","file","-f","mov","-i",video,"-protocol_whitelist","file","-f","mov","-i",audio,"-map","0:v:0","-map","1:a:0","-c","copy",target}) start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;
        var errors=process.StandardError.ReadToEndAsync();
        using var reg=ct.Register(()=>{try{process.Kill(true);}catch(InvalidOperationException){}});
        await process.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        if(process.ExitCode!=0) throw new IOException("FFmpeg 合并失败 "+await errors);
    }
}


