using System.Text.Json;
using static BBDown.Core.Entity.Entity;

namespace Studio;

static class CollectionReader
{
    static JsonElement Field(JsonElement value,string key) =>
        value.ValueKind==JsonValueKind.Object && value.TryGetProperty(key,out var field) ? field : default;

    static IEnumerable<JsonElement> Items(JsonElement value,string key)
    {
        var items=Field(value,key);
        if(items.ValueKind==JsonValueKind.Array)
            foreach(var item in items.EnumerateArray()) yield return item;
    }

    static string Text(JsonElement value,string key,string fallback="")
    {
        var text=Field(value,key).ToString().Trim();
        return text.Length==0?fallback:text;
    }

    // Keep season order for display. Track requests must use the individual aid/cid pair.
    public static List<Part> Expand(JsonElement season,List<Part> original)
    {
        if(original.Count==0)return original;
        var title=Text(season,"title","视频合集");
        var result=new List<Part>();
        var seen=new HashSet<(string,string)>();
        var selected=original.Where(p=>p.Pick).Select(p=>(p.Page.aid,p.Page.cid)).ToHashSet();
        foreach(var section in Items(season,"sections"))
        foreach(var ep in Items(section,"episodes"))
        {
            var arc=Field(ep,"arc");
            var aid=Text(ep,"aid",Text(arc,"aid"));
            if(!long.TryParse(aid,out var id)||id<=0)continue;
            var name=Text(ep,"title",Text(arc,"title","av"+aid));
            var cover=Text(arc,"pic",Text(season,"cover",original[0].Pic));
            var pages=Items(ep,"pages").ToArray();
            if(pages.Length==0)pages=[Field(ep,"page")];
            for(var i=0;i<pages.Length;i++)
            {
                var page=pages[i];
                var cid=Text(page,"cid",Text(ep,"cid"));
                if(!long.TryParse(cid,out var contentId)||contentId<=0||!seen.Add((aid,cid)))continue;
                var label=pages.Length==1?name:$"{name} · P{i+1} {Text(page,"part")}";
                int.TryParse(Text(page,"duration",Text(arc,"duration")),out var duration);
                long.TryParse(Text(arc,"pubdate"),out var published);
                var entry=new Page(result.Count+1,aid,cid,"",label,duration,"",published,cover);
                result.Add(new Part(aid,entry,label,cover){Collection=title,Pick=selected.Contains((aid,cid))});
            }
        }
        // An incomplete season must never hide the requested video or one of its pages.
        return result.Count>original.Count && original.All(p=>seen.Contains((p.Page.aid,p.Page.cid))) ? result : original;
    }
}
