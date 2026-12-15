using BBDown;
using BBDown.Core;
using BBDown.Core.Fetcher;
using BBDown.Core.Util;
using System.Net.Http;
using System.Text.RegularExpressions;
using static BBDown.Core.Entity.Entity;

namespace Studio;

record Part(string Id, Page Page, string Title, string Pic)
{
    public bool Pick { get; set; } = true;
    public string? Collection { get; init; }
    public string Name => Collection==null ? $"{Title}   ·   P{Page.index}  {Page.title}" : $"{Page.index:D2}   {Title}";
    public string Time => TimeSpan.FromSeconds(Math.Max(0, Page.dur)).ToString("c");
}
record Tracks(List<Video> Videos, List<Audio> Audios, List<Subtitle> Subs);

static class Media
{
    public static readonly HttpClient Net = new(new HttpClientHandler { UseCookies=false, AutomaticDecompression=System.Net.DecompressionMethods.All });
    static Media()
    {
        Net.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");
        Net.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", HTTPUtil.UserAgent);
    }
    public static async Task<List<Part>> Resolve(string input,bool expandCollection=true)
    {
        if (Regex.IsMatch(input, @"^cv\d+$")) input="https://www.bilibili.com/read/"+input;
        if (Uri.TryCreate(input,UriKind.Absolute,out var u))
        {
            if (u.Scheme is not ("http" or "https") || !(u.Host.EndsWith(".bilibili.com") || u.Host is "bilibili.com" or "b23.tv" or "bili2233.cn"))
                throw new Exception("请使用 B 站链接");
            if (u.AbsolutePath.StartsWith("/read/"))
            {
                var html=await Net.GetStringAsync(u);
                var body=Regex.Match(html,@"(?is)id=.article-content.(.*?)(?:</article>|<script|$)");
                if(!body.Success) throw new Exception("无法定位专栏正文，请粘贴其中的视频链接");
                var ids=Regex.Matches(body.Value,@"(?:video/|data-bvid=[""'])(BV\w{10}|av\d+)")
                    .Select(m=>m.Groups[1].Value).Distinct();
                var result=new List<Part>();
                foreach(var id in ids) result.AddRange(await Resolve(id,false));
                if(result.Count==0) throw new Exception("专栏中没有识别到视频链接");
                return result;
            }
            var list=Regex.Match(input,@"/lists/(\d+)");
            if(list.Success) input="https://space.bilibili.com/channel/"+(input.Contains("type=series")?"series":"collection")+"detail?sid="+list.Groups[1].Value;
        }
        else if(!Regex.IsMatch(input,@"^(BV\w{10}|(?:av|ep|ss)?\d+)$")) throw new Exception("请输入完整链接或视频编号");
        var key=await BBDownUtil.GetAvIdAsync(input);
        var fetcher=FetcherFactory.CreateFetcher(key,false);
        var info=await fetcher.FetchAsync(key);
        var parts=info.PagesInfo.Select(p=>new Part(key,p,info.Title,string.IsNullOrWhiteSpace(p.cover)?info.Pic:p.cover)).ToList();
        // A link to a particular episode should not queue an entire season by accident.
        var ep=Regex.Match(input,@"(?:^|/)ep(\d+)(?:[/?#]|$)");
        var page=Regex.Match(input,@"[?&]p=(\d+)(?:[&#]|$)");
        if(ep.Success || page.Success)
        {
            var target=parts.FirstOrDefault(item=>ep.Success
                ? item.Page.epid==ep.Groups[1].Value
                : item.Page.index.ToString()==page.Groups[1].Value);
            if(target==null)throw new Exception("找不到指定分集，请检查链接或访问权限");
            foreach(var item in parts)item.Pick=item==target;
        }
        if(expandCollection && !info.IsBangumi && !info.IsSteinGate &&
           fetcher is NormalInfoFetcher { UgcSeason: { } season })
            return CollectionReader.Expand(season,parts);
        return parts;
    }
    public static async Task<Tracks> Read(Part part,bool subtitles)
    {
        var p=part.Page;
        var data=await Parser.ExtractTracksAsync(part.Id,p.aid,p.cid,p.epid,Config.TOKEN.Length>0,false,false,"");
        if(data.VideoTracks.Count==0) throw new Exception("未返回 DASH 视频轨道，请检查登录、权限或链接");
        var subs=subtitles ? await SubUtil.GetSubtitlesAsync(p.aid,p.cid,p.epid,p.index,false) : new List<Subtitle>();
        return new(data.VideoTracks.OrderByDescending(x=>x.bandwith).ToList(),data.AudioTracks.OrderByDescending(x=>x.bandwith).ToList(),subs);
    }
}

