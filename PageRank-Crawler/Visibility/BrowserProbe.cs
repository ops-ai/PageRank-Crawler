using System.Text.Json;
using PageRank_Crawler.Evidence;
using PuppeteerSharp;

namespace PageRank_Crawler.Visibility;

public sealed class VisibilityRender
{
    public string Mode { get; set; } = "";
    public string RequestUrl { get; set; } = "";
    public string FinalUrl { get; set; } = "";
    public int Status { get; set; }
    public DateTimeOffset At { get; set; }
    public bool VisibleComplete { get; set; }
    public bool DomComplete { get; set; }
    public string? AcceptLanguage { get; set; }
    public string? GeoPermission { get; set; }
    public List<string> DomFacts { get; set; } = [];
    public List<string> VisibleFacts { get; set; } = [];
    public List<string> LinkedTargets { get; set; } = [];
    public bool LinksComplete { get; set; }
    public string? ParkingMarker { get; set; }
    public List<AdBox> Ads { get; set; } = [];
    public bool LayoutComplete { get; set; }
    public double? ContentTop { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Screenshot { get; set; }
    public bool PlayerFound { get; set; }
    public bool PlayerVisible { get; set; }
    public double? PlayerTop { get; set; }
    public double? PlayerWidth { get; set; }
    public double? PlayerHeight { get; set; }
    public string? PlayerState { get; set; }
}

public sealed record AdBox(
    string Tag,
    string Position,
    double X,
    double Y,
    double Width,
    double Height
);

internal static class BrowserProbe
{
    internal static async Task<VisibilityRender> Capture(
        IPage page,
        VisibilityInputs plan,
        Crawling.UrlNormalizer normalizer,
        string url,
        string mode,
        int status,
        string? language
    )
    {
        var store = plan.Stores.FirstOrDefault(s => s.Url == url);
        var finder = plan.Finders.FirstOrDefault(f => f.Url == url);
        var targets =
            finder
                ?.Variants.Select(v => plan.Stores.First(s => s.StoreId == v.StoreId).Url)
                .Distinct()
                .ToArray()
            ?? [];
        var facts = store?.Facts().Distinct().ToArray() ?? [];
        var player = plan.WatchPages.FirstOrDefault(w => w.Url == url)?.PlayerUrl;
        var json = await page.EvaluateFunctionAsync<string>(
            Script,
            new
            {
                facts,
                targets,
                player,
                parking = plan.Aliases.Any(a => a.Url == url),
            }
        );
        var r = JsonSerializer.Deserialize<VisibilityRender>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        )!;
        // Discard raw hrefs after normalization. Persist only approved store targets.
        r.LinkedTargets = r
            .LinkedTargets.Select(href => normalizer.Normalize(href))
            .OfType<string>()
            .Intersect(targets, StringComparer.Ordinal)
            .ToList();
        r.RequestUrl = url;
        r.FinalUrl = Destination(page.Url, normalizer);
        r.Mode = mode;
        r.Status = status;
        r.At = DateTimeOffset.UtcNow;
        r.AcceptLanguage = language;
        return r;
    }

    internal static string Destination(string url, Crawling.UrlNormalizer normalizer) =>
        EvidenceRecord.Clean(normalizer.Normalize(url) ?? url);

    private const string Script = """
        async ({facts,targets,player,parking})=>{
          const clean=s=>s.replace(/\s+/gu,' ').trim().toLowerCase();
          let text='', domComplete=true, nodes=0;
          if(facts.length && document.body){
            const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);
            while(walk.nextNode()){
              if(++nodes>40000 || text.length>200000){domComplete=false;break;}
              const n=walk.currentNode;
              if(!n.parentElement?.closest('script,style,noscript,template,form,input,select,textarea,[contenteditable=true]'))
                text+=' '+n.nodeValue.slice(0,200001);
              if(n.nodeValue.length>200000){domComplete=false;break;}
            }
          }
          const visible=(facts.length || parking)?clean(document.body?.innerText??''):'';
          text=clean(text);
          const links=document.links,linked=new Set();let hrefBytes=0,linksComplete=links.length<=5000;
          if(targets.length)for(let i=0;i<Math.min(links.length,5000);i++){
            const a=links[i]; if(a.localName!=='a'||a.relList.contains('nofollow'))continue;
            if(a.href.length>4096){linksComplete=false;continue;}
            hrefBytes+=a.href.length;if(hrefBytes>524288){linksComplete=false;break;}
            linked.add(a.href);
          }
          let geoPermission=null;
          if(targets.length){try{geoPermission=(await navigator.permissions.query({name:'geolocation'})).state;}catch{}}
          const viewport={width:innerWidth,height:innerHeight};
          const adSelector='ins.adsbygoogle,[data-ad-slot],[aria-label="advertisement" i],iframe[src]';
          const adElements=new Set();const ads=[];
          const adCandidates=document.querySelectorAll(adSelector);
          const shown=e=>e.checkVisibility({visibilityProperty:true,opacityProperty:true}) && e.getBoundingClientRect().width>0 && e.getBoundingClientRect().height>0;
          const placement=e=>{
            const own=getComputedStyle(e).position;
            for(let n=e;n;n=n.parentElement){const p=getComputedStyle(n).position;if(p==='fixed'||p==='sticky')return p;}
            return own;
          };
          for(const e of Array.from(adCandidates).slice(0,256)){
            if(e.matches('iframe') && !e.matches('[data-ad-slot],[aria-label="advertisement" i]')){
              let host;try{host=new URL(e.src).hostname;}catch{continue;}
              if(!/(^|\.)(doubleclick\.net|googlesyndication\.com)$/.test(host))continue;
            }
            adElements.add(e);const b=e.getBoundingClientRect();
            if(shown(e)&&b.bottom>0&&b.right>0&&b.top<innerHeight&&b.left<innerWidth)
              ads.push({tag:e.localName,position:placement(e),x:b.x,y:b.y,width:b.width,height:b.height});
          }
          const candidates=document.querySelectorAll('h1,h2,p,main img,article img');
          let contentTop=null;
          for(const e of Array.from(candidates).slice(0,512)){
            if(e.closest('nav,footer,aside')||Array.from(adElements).some(a=>a.contains(e))||!shown(e))continue;
            if(!(e.innerText||e.alt||'').trim())continue;
            const top=e.getBoundingClientRect().top;contentTop=contentTop==null?top:Math.min(top,contentTop);
          }
          let playerFound=false,playerVisible=false,playerTop=null,playerWidth=null,playerHeight=null,playerState=null;
          if(player)for(const e of document.querySelectorAll('video,iframe[src]')){
            const urls=e.localName==='video'?[e.currentSrc,e.src,...Array.from(e.querySelectorAll('source')).map(s=>s.src)]:[e.src];
            if(!urls.includes(player))continue;
            playerFound=true;playerVisible=shown(e);const b=e.getBoundingClientRect();playerTop=b.top;playerWidth=b.width;playerHeight=b.height;
            playerState=e.localName==='iframe'?'embedded frame; playback unknown':e.error?'media error':e.readyState>=1?'metadata loaded':'availability unknown';
            if(playerVisible)break;
          }
          const parkingMarker=parking?visible.match(/\b(this domain (?:name )?is (?:for sale|parked)|buy this domain|domain parking powered by)\b/)?.[0]:null;
          return JSON.stringify({...viewport,domComplete:domComplete&&!!document.body,geoPermission,domFacts:facts.filter(f=>text.includes(clean(f))),
            visibleComplete:!!document.body && visible.length<=200000,visibleFacts:facts.filter(f=>visible.slice(0,200000).includes(clean(f))),linkedTargets:[...linked],linksComplete,
            parkingMarker,ads:ads.slice(0,24),contentTop,layoutComplete:adCandidates.length<=256&&candidates.length<=512&&ads.length<=24,
            playerFound,playerVisible,playerTop,playerWidth,playerHeight,playerState});
        }
        """;
}
