// Inside the document extraction function. Node identifiers are scoped to this render.
const study = [];
const safe = value => /^(data|blob):/i.test(String(value))?'[embedded URI]':short(String(value ?? '')).replace(/([?&](?:[^=&\s]*(?:token|signature|password|secret|credential)|key|api_key|sig)=)[^&#\s]*/gi,'$1[redacted]').slice(0,512);
const add = (kind, subject, source, cells) => {
  const values = {};
  for (const [key,value] of Object.entries(cells)) {
    if (value != null && value !== '' && !(typeof value === 'number' && !Number.isFinite(value))) values[key] = safe(value);
  }
  if (Object.keys(values).length) study.push({kind,subject:safe(subject),source,values});
};
const source = 'rendered DOM';
const viewport = {width:innerWidth,height:innerHeight};
const nav = performance.getEntriesByType('navigation')[0];
const paints = performance.getEntriesByType('paint');
const docEl = document.documentElement;
const overlap = rect => Math.max(0,Math.min(innerWidth,rect.right)-Math.max(0,rect.left)) *
  Math.max(0,Math.min(innerHeight,rect.bottom)-Math.max(0,rect.top));
const vpArea = innerWidth*innerHeight;
const sampled = Array.from(document.querySelectorAll('h1,h2,h3,p,a,img,video,audio,iframe,main,article,section,div[role],button,object,embed')).slice(0,24);
const references = new Map();
const properties = ['backgroundAttachment','backgroundColor','backgroundImage','backgroundRepeat','backgroundPositionX',
  'backgroundPositionY','backgroundSize','borderBottomColor','borderLeftColor','borderRightColor','borderTopColor',
  'borderBottomWidth','borderLeftWidth','borderRightWidth','borderTopWidth','borderBottomStyle','borderLeftStyle',
  'borderRightStyle','borderTopStyle','clip','direction','display','fontFamily','fontSize','fontStyle','fontWeight',
  'color','listStyleImage','listStyleType','marginBottom','marginLeft','marginRight','marginTop','opacity','overflowX',
  'overflowY','paddingBottom','paddingLeft','paddingRight','paddingTop','position','textAlign','textDecoration','textShadow','visibility','zIndex'];
let overlay = 0;
for (const [index, el] of sampled.entries()) {
  const node = 'node-'+index, style = getComputedStyle(el), rect = el.getBoundingClientRect();
  const cells = {};
  for (const prop of properties) cells[prop] = style[prop];
  const gradient = style.backgroundImage.match(/(repeating-)?(linear|radial|conic)-gradient\((.*)\)/);
  if (gradient) {
    cells.gradientType=gradient[2]; cells.gradientRepeat=!!gradient[1]; cells.gradientColors=gradient[3].match(/rgba?\([^)]+\)/g)?.join(' | ');
  }
  cells.backgroundImageUrl = style.backgroundImage.match(/url\(["']?([^"')]+)/)?.[1];
  cells.backgroundSizeHeight=style.backgroundSize.match(/^[^\s,]+\s+([^\s,]+)$/)?.[1];
  cells.hasBackground=style.backgroundImage !== 'none' || !['transparent','rgba(0, 0, 0, 0)'].includes(style.backgroundColor);
  cells.shadowColor=style.textShadow.match(/rgba?\([^)]+\)/)?.[0];
  add('style',node,source,cells);
  const rgba=style.color.match(/^rgba?\(([\d.]+),\s*([\d.]+),\s*([\d.]+)(?:,\s*([\d.]+))?\)$/);
  if(rgba) add('color',node,'computed foreground sRGB', {red:+rgba[1]/255,green:+rgba[2]/255,blue:+rgba[3]/255,alpha:+(rgba[4]??1)});
  const ref=el.currentSrc || el.getAttribute('src') && el.src || el.href;
  if(ref && /^https?:/.test(ref)) {
    const ids=references.get(ref)||[]; ids.push(node); references.set(ref,ids);
  }
  const privateNode=el.closest('input,textarea,select,[contenteditable]:not([contenteditable=false]),form');
  const directText=privateNode?null:Array.from(el.childNodes).filter(n=>n.nodeType===Node.TEXT_NODE).map(n=>n.textContent).join(' ').trim();
  const shown=el.checkVisibility({visibilityProperty:true,opacityProperty:true}) && rect.width>0 && rect.height>0;
  add('node',node,source,{tag:el.localName,type:el.nodeType,name:el.nodeName,url:ref,
    clickable:el.matches('a[href],button,summary,[role=button]'),inLink:!!el.closest('a[href]'),
    text:shown?directText:null,fontSize:style.fontSize,x:rect.x,y:rect.y,top:rect.top,right:rect.right,
    bottom:rect.bottom,left:rect.left,width:rect.width,height:rect.height});
  for(const key of ['rel','role','lang','dir','alt','type','src','href']) if(el.hasAttribute(key))
    add('attribute',node,source,{name:key,value:el.getAttribute(key)});
  if(el.localName==='img' && el.currentSrc) {
    const image={width:el.naturalWidth||null,height:el.naturalHeight||null,external:new URL(el.currentSrc,document.baseURI).origin!==location.origin};
    if(inspectPixels && el.complete && el.naturalWidth>0 && new URL(el.currentSrc,document.baseURI).origin===location.origin) {
      try {
        const canvas=document.createElement('canvas');canvas.width=9;canvas.height=8;
        const ctx=canvas.getContext('2d',{willReadFrequently:true});ctx.drawImage(el,0,0,9,8);
        const pixels=ctx.getImageData(0,0,9,8).data, bins=new Map();let colorful=0, n=0, bits='';
        const luminance=i=>.299*pixels[i]+.587*pixels[i+1]+.114*pixels[i+2];
        for(let i=0;i<pixels.length;i+=4) {
          if((i/4)%9<8)bits+=luminance(i)>luminance(i+4)?'1':'0';
          if(!pixels[i+3])continue;
          const [r,g,b]=pixels.slice(i,i+3); n++; if(Math.max(r,g,b)-Math.min(r,g,b)>=32)colorful++;
          const bin=[r>>4,g>>4,b>>4].join(',');bins.set(bin,(bins.get(bin)||0)+1);
        }
        if(n) {image.coloredFraction=colorful/n;image.dominantRgbBin=[...bins].sort((a,b)=>b[1]-a[1])[0][0];
          image.dHash=BigInt('0b'+bits).toString(16).padStart(16,'0');}
      } catch { /* Pixel access depends on browser origin and decode state. */ }
    }
    add('image',el.currentSrc,'browser intrinsic pixels; 9x8 sRGB sample',image);
  }
}
const overlayCandidates = document.body?.getElementsByTagName('*') ?? [];
const overlaySample = Math.min(overlayCandidates.length, 256);
for (let i=0; i<overlaySample; i++) {
  const el=overlayCandidates[i];
  if (['fixed','sticky'].includes(getComputedStyle(el).position) &&
      el.checkVisibility({visibilityProperty:true,opacityProperty:true}))
    overlay=Math.max(overlay,overlap(el.getBoundingClientRect()));
}
const flash=Array.from(document.querySelectorAll('object[type="application/x-shockwave-flash"],embed[type="application/x-shockwave-flash"]')).slice(0,32);
add('viewport',location.href,source,{...viewport,contentWidth:docEl.scrollWidth,contentHeight:docEl.scrollHeight,
  scrollX,scrollY,frameName:window.name||null,viewport:innerWidth+'x'+innerHeight,overlaySample,overlayCapped:overlayCandidates.length>overlaySample,
  direction:getComputedStyle(docEl).direction,declaredDir:docEl.dir,overflowPx:Math.max(0,docEl.scrollWidth-innerWidth),
  maxOverlayFraction:vpArea?overlay/vpArea:null,flashFraction:vpArea?Math.min(1,flash.reduce((a,e)=>a+overlap(e.getBoundingClientRect()),0)/vpArea):null,
  sampleNodes:sampled.length,partialUrl:location.href,title:document.title,initialUrl:nav?.name});
if(nav) add('render',location.href,'Navigation/Paint Timing ms',{documentBuildMs:nav.domInteractive-nav.responseEnd,
  loadMs:nav.loadEventEnd>0?nav.loadEventEnd:null,firstPaintMs:paints.find(p=>p.name==='first-paint')?.startTime});
for(const r of [nav,...performance.getEntriesByType('resource').slice(0,64)].filter(Boolean)){
  const detail=r.responseStart>0;
  const delta=(a,b)=>detail && a>0 && b>=a?b-a:null;
  add('timing',r.name,'browser PerformanceResourceTiming ms',{name:r.name,kind:r.initiatorType,startMs:r.startTime,finishMs:r.responseEnd,durationMs:r.duration,
    connectMs:delta(r.connectStart,r.connectEnd),tlsMs:delta(r.secureConnectionStart,r.connectEnd),ttfbMs:delta(r.requestStart,r.responseStart),
    transferMs:delta(r.responseStart,r.responseEnd),transferBytes:detail?r.transferSize:null,decodedBytes:detail?r.decodedBodySize:null,
    nodeIds:references.get(r.name)?.join(','),delivery:r.deliveryType});
}
for(const a of Array.from(document.querySelectorAll('a[hreflang][href]')).slice(0,24))
  add('alternateAnchor',a.href,source,{url:a.href,language:a.hreflang,text:a.innerText});
for (const el of Array.from(document.querySelectorAll('video,audio')).slice(0,12)) {
  const media=el.currentSrc || el.querySelector('source[src]')?.src || el.src;
  if(!media) continue;
  add('media',media,'HTMLMediaElement',{kind:el.localName,durationSec:Number.isFinite(el.duration)?el.duration:null,width:el.videoWidth||null,
    height:el.videoHeight||null,poster:el.poster||null,lang:el.lang||null});
  for(const t of Array.from(el.querySelectorAll('track[src]')).slice(0,8)) add('track',t.src,source,{media,mediaKind:el.localName,kind:t.kind,language:t.srclang});
}
