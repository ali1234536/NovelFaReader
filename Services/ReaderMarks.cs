using System;
using System.Collections.Generic;
using System.Text;

namespace EpubReader.Services
{
    public sealed class BookmarkItem
    {
        public string Date;
        public int Idx;
        public int Off;
        public string Snippet;
        public string Chapter;
    }

    public sealed class HighlightItem
    {
        public string Id;
        public int Idx;
        public int S;
        public int E;
        public string Color;   // مثل #fde047
        public string Text;
        public string Chapter;
        public string Date;
    }

    // نشانک دقیق و هایلایت چندرنگ برای EPUB. جای هر دو با «شماره‌ی بخش + فاصله‌ی نویسه‌ای از ابتدای متن بخش» ذخیره می‌شه،
    // پس با عوض شدن فونت یا اندازه‌ی صفحه هم دقیقاً همون جمله پیدا می‌شه.
    public static class MarkStore
    {
        private const int Max = 500;

        private static string B64(string s)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        }

        private static string FromB64(string s)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(s));
            }
            catch
            {
                return "";
            }
        }

        // ---- نشانک‌ها: date|idx|off|b64(snippet)|b64(chapter) ----
        public static List<BookmarkItem> LoadBookmarks(string bookId)
        {
            List<BookmarkItem> list = new List<BookmarkItem>();
            if (string.IsNullOrEmpty(bookId))
            {
                return list;
            }
            foreach (string part in AppSettings.Get("Bm." + bookId, "").Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = part.Split('|');
                int idx, off;
                if (f.Length != 5 || !int.TryParse(f[1], out idx) || !int.TryParse(f[2], out off))
                {
                    continue;
                }
                list.Add(new BookmarkItem { Date = f[0], Idx = idx, Off = off, Snippet = FromB64(f[3]), Chapter = FromB64(f[4]) });
            }
            return list;
        }

        public static void SaveBookmarks(string bookId, List<BookmarkItem> list)
        {
            if (string.IsNullOrEmpty(bookId))
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            int start = Math.Max(0, list.Count - Max);
            for (int i = start; i < list.Count; i++)
            {
                if (sb.Length > 0)
                {
                    sb.Append(';');
                }
                BookmarkItem b = list[i];
                sb.Append(b.Date).Append('|').Append(b.Idx).Append('|').Append(b.Off).Append('|').Append(B64(b.Snippet)).Append('|').Append(B64(b.Chapter));
            }
            AppSettings.Set("Bm." + bookId, sb.ToString());
            AppSettings.Save();
        }

        // اگه نزدیک همین جا نشانکی هست پاکش می‌کنه (false)، وگرنه نشانک تازه می‌سازه (true)
        public static bool ToggleBookmark(string bookId, int idx, int off, string snippet, string chapter)
        {
            List<BookmarkItem> list = LoadBookmarks(bookId);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Idx == idx && Math.Abs(list[i].Off - off) <= 400)
                {
                    list.RemoveAt(i);
                    SaveBookmarks(bookId, list);
                    return false;
                }
            }
            list.Add(new BookmarkItem { Date = DateTime.Now.ToString("yyyy-MM-dd"), Idx = idx, Off = off, Snippet = snippet ?? "", Chapter = chapter ?? "" });
            SaveBookmarks(bookId, list);
            return true;
        }

        // ---- هایلایت‌ها: id|idx|s|e|color(بدون #)|b64(text)|b64(chapter)|date ----
        public static List<HighlightItem> LoadHighlights(string bookId)
        {
            List<HighlightItem> list = new List<HighlightItem>();
            if (string.IsNullOrEmpty(bookId))
            {
                return list;
            }
            foreach (string part in AppSettings.Get("Hl." + bookId, "").Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = part.Split('|');
                int idx, s, e;
                if (f.Length != 8 || !int.TryParse(f[1], out idx) || !int.TryParse(f[2], out s) || !int.TryParse(f[3], out e))
                {
                    continue;
                }
                list.Add(new HighlightItem { Id = f[0], Idx = idx, S = s, E = e, Color = "#" + f[4], Text = FromB64(f[5]), Chapter = FromB64(f[6]), Date = f[7] });
            }
            return list;
        }

        public static void SaveHighlights(string bookId, List<HighlightItem> list)
        {
            if (string.IsNullOrEmpty(bookId))
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            int start = Math.Max(0, list.Count - Max);
            for (int i = start; i < list.Count; i++)
            {
                if (sb.Length > 0)
                {
                    sb.Append(';');
                }
                HighlightItem h = list[i];
                sb.Append(h.Id).Append('|').Append(h.Idx).Append('|').Append(h.S).Append('|').Append(h.E).Append('|')
                  .Append((h.Color ?? "#fde047").TrimStart('#')).Append('|').Append(B64(h.Text)).Append('|').Append(B64(h.Chapter)).Append('|').Append(h.Date);
            }
            AppSettings.Set("Hl." + bookId, sb.ToString());
            AppSettings.Save();
        }

        private static bool SafeToken(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return false;
            }
            foreach (char c in s)
            {
                if (!char.IsLetterOrDigit(c) || c > 'z')
                {
                    return false;
                }
            }
            return true;
        }

        public static void AddHighlight(string bookId, HighlightItem h)
        {
            if (!SafeToken(h.Id))
            {
                return;
            }
            List<HighlightItem> list = LoadHighlights(bookId);
            // هایلایت‌های هم‌پوشان با تازه جایگزین می‌شن (صفحه هم همین کار رو می‌کنه)
            list.RemoveAll((HighlightItem x) => x.Id == h.Id || (x.Idx == h.Idx && x.S < h.E && x.E > h.S));
            list.Add(h);
            SaveHighlights(bookId, list);
        }

        public static void RemoveHighlight(string bookId, string id)
        {
            List<HighlightItem> list = LoadHighlights(bookId);
            if (list.RemoveAll((HighlightItem x) => x.Id == id) > 0)
            {
                SaveHighlights(bookId, list);
            }
        }

        public static void RecolorHighlight(string bookId, string id, string color)
        {
            List<HighlightItem> list = LoadHighlights(bookId);
            foreach (HighlightItem h in list)
            {
                if (h.Id == id)
                {
                    h.Color = color;
                    SaveHighlights(bookId, list);
                    return;
                }
            }
        }

        public static string HighlightsJs(string bookId)
        {
            StringBuilder sb = new StringBuilder("[");
            bool first = true;
            foreach (HighlightItem h in LoadHighlights(bookId))
            {
                if (!SafeToken(h.Id) || !System.Text.RegularExpressions.Regex.IsMatch(h.Color ?? "", "^#[0-9a-fA-F]{6}$"))
                {
                    continue;
                }
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                sb.Append("{id:'").Append(h.Id).Append("',idx:").Append(h.Idx).Append(",s:").Append(h.S).Append(",e:").Append(h.E).Append(",c:'").Append(h.Color).Append("'}");
            }
            return sb.Append(']').ToString();
        }
    }

    // اسکریپت صفحه‌ی EPUB: نشانک دقیق (کلید B) + هایلایت چندرنگ؛ منوی رنگ‌ها توی نوار انتخاب متن (ReaderSelect) هست
    public static class ReaderMarks
    {
        public const string PageScript = @"(function(){
if(window.__mk){return;}window.__mk=1;
function post(m){try{window.chrome.webview.postMessage(m);}catch(x){}}
var COLORS=['#fde047','#86efac','#7dd3fc','#f9a8d4','#fdba74'];
window.__hlColors=COLORS;
var data=(window.__hlData&&window.__hlData.slice)?window.__hlData.slice():[];
var INL=/^(SPAN|A|B|I|EM|STRONG|U|FONT|SUP|SUB|MARK|SMALL|CITE|ABBR|CODE|S|DEL|INS)$/;
var st=document.createElement('style');
st.textContent='.rdr-hl{border-radius:3px;color:#17171a !important;cursor:pointer;-webkit-box-decoration-break:clone;box-decoration-break:clone;}.rdr-hl *{color:#17171a !important;}';
(document.head||document.documentElement).appendChild(st);
function chapByIdx(i){return document.querySelector('.rdr-chap[data-idx=\''+i+'\']');}
function chapOf(n){while(n&&n!==document.body&&n!==document){if(n.nodeType===1&&n.classList&&n.classList.contains('rdr-chap')){return n;}n=n.parentNode;}return null;}
function offOf(c,node,o){try{var r=document.createRange();r.setStart(c,0);r.setEnd(node,o);return r.toString().length;}catch(e){return -1;}}
function pointAt(c,off){var w=document.createTreeWalker(c,NodeFilter.SHOW_TEXT,null,false),n,t=0,last=null;while((n=w.nextNode())){var L=n.nodeValue.length;if(off<t+L){return {node:n,o:off-t};}t+=L;last=n;}return last?{node:last,o:last.nodeValue.length}:null;}
function applyOne(h){
  var c=chapByIdx(h.idx);if(!c){return;}
  var w=document.createTreeWalker(c,NodeFilter.SHOW_TEXT,null,false),n,t=0,list=[];
  while((n=w.nextNode())){
    var L=n.nodeValue.length,a=t,b=t+L;t=b;
    if(b<=h.s){continue;}if(a>=h.e){break;}
    var s0=Math.max(h.s,a)-a,e0=Math.min(h.e,b)-a;if(e0<=s0){continue;}
    var v=n.nodeValue.substring(s0,e0);
    if(/^\s*$/.test(v)&&!INL.test((n.parentNode&&n.parentNode.tagName)||'')){continue;}
    list.push({n:n,s:s0,e:e0});
  }
  for(var i=0;i<list.length;i++){
    var it=list[i],node=it.n;
    if(it.e<node.nodeValue.length){node.splitText(it.e);}
    var mid=it.s>0?node.splitText(it.s):node;
    var sp=document.createElement('span');sp.className='rdr-hl';sp.setAttribute('data-hid',h.id);sp.style.backgroundColor=h.c;
    mid.parentNode.insertBefore(sp,mid);sp.appendChild(mid);
  }
}
function applyChap(c){if(c.__hlOk){return;}c.__hlOk=1;var i=c.getAttribute('data-idx');for(var k=0;k<data.length;k++){if(String(data[k].idx)===String(i)){applyOne(data[k]);}}}
function applyAll(){var cs=document.querySelectorAll('.rdr-chap');for(var i=0;i<cs.length;i++){applyChap(cs[i]);}}
function unwrapId(id){var ss=document.querySelectorAll('.rdr-hl[data-hid=\''+id+'\']');for(var i=0;i<ss.length;i++){var s=ss[i],p=s.parentNode;if(!p){continue;}while(s.firstChild){p.insertBefore(s.firstChild,s);}p.removeChild(s);p.normalize();}}
function selInfo(){
  var s=window.getSelection();if(!s||!s.rangeCount||s.isCollapsed){return null;}
  var r=s.getRangeAt(0),c=chapOf(r.startContainer),c2=chapOf(r.endContainer);if(!c||c!==c2){return null;}
  var a=offOf(c,r.startContainer,r.startOffset),b=offOf(c,r.endContainer,r.endOffset);if(a<0||b<=a){return null;}
  return {idx:parseInt(c.getAttribute('data-idx'),10),s:a,e:b,t:r.toString().replace(/\s+/g,' ').trim()};
}
window.__hlAdd=function(color){
  var o=selInfo();if(!o||!o.t){return;}
  for(var k=data.length-1;k>=0;k--){var d=data[k];if(d.idx===o.idx&&d.s<o.e&&d.e>o.s){unwrapId(d.id);post('hld|'+d.id);data.splice(k,1);}}
  var h={id:'h'+Date.now().toString(36)+Math.floor(Math.random()*46656).toString(36),idx:o.idx,s:o.s,e:o.e,c:color};
  data.push(h);applyOne(h);
  try{window.getSelection().removeAllRanges();}catch(x){}
  post('hla|'+h.id+'|'+h.idx+'|'+h.s+'|'+h.e+'|'+encodeURIComponent(color)+'|'+encodeURIComponent(o.t.slice(0,500)));
};
window.__hlRecolor=function(id,c){
  for(var k=0;k<data.length;k++){if(data[k].id===id){data[k].c=c;}}
  var ss=document.querySelectorAll('.rdr-hl[data-hid=\''+id+'\']');for(var i=0;i<ss.length;i++){ss[i].style.backgroundColor=c;}
  post('hlc|'+id+'|'+encodeURIComponent(c));
};
window.__hlRemove=function(id){unwrapId(id);for(var k=data.length-1;k>=0;k--){if(data[k].id===id){data.splice(k,1);}}post('hld|'+id);};
window.__hlText=function(id){var ss=document.querySelectorAll('.rdr-hl[data-hid=\''+id+'\']');var t='';for(var i=0;i<ss.length;i++){t+=ss[i].textContent;}return t.replace(/\s+/g,' ').trim();};
window.__hlReload=function(arr){
  for(var k=0;k<data.length;k++){unwrapId(data[k].id);}
  data=(arr&&arr.slice)?arr.slice():[];
  var cs=document.querySelectorAll('.rdr-chap');for(var i=0;i<cs.length;i++){cs[i].__hlOk=0;}
  applyAll();
};
function anchor(){
  var r=null;try{r=document.caretRangeFromPoint(Math.round(innerWidth/2),30);}catch(e){}
  if(!r){return '';}
  var c=chapOf(r.startContainer);if(!c){return '';}
  var off=offOf(c,r.startContainer,r.startOffset);if(off<0){return '';}
  var t=c.textContent||'',k=0;
  while(off>0&&k<40&&!/\s/.test(t.charAt(off-1))){off--;k++;}
  var sn=t.substr(off,90).replace(/\s+/g,' ').trim();
  return c.getAttribute('data-idx')+'|'+off+'|'+encodeURIComponent(sn);
}
window.__mkPost=function(){var r=anchor();if(r){post('bmr|'+r);}};
window.__mkGo=function(idx,off){
  var c=chapByIdx(idx);if(!c){return false;}
  var p=pointAt(c,off);var d=document.documentElement,bd=document.body;
  var y=null;
  if(p){
    var r=document.createRange();r.setStart(p.node,p.o);r.setEnd(p.node,Math.min(p.o+1,p.node.nodeValue.length));
    var b=r.getBoundingClientRect();
    if(b&&(b.height||b.width)){y=Math.max(d.scrollTop||0,bd.scrollTop||0)+b.top-28;}
    else if(p.node.parentNode&&p.node.parentNode.getBoundingClientRect){y=Math.max(d.scrollTop||0,bd.scrollTop||0)+p.node.parentNode.getBoundingClientRect().top-28;}
  }
  if(y===null){y=c.offsetTop;}
  if(y<0){y=0;}d.scrollTop=y;bd.scrollTop=y;return true;
};
window.__hlGo=function(idx,s){return window.__mkGo(idx,s);};
document.addEventListener('keydown',function(e){
  if(e.ctrlKey||e.altKey||e.metaKey){return;}
  var t=e.target;if(t&&(t.tagName==='INPUT'||t.tagName==='TEXTAREA'||t.isContentEditable)){return;}
  if(e.code==='KeyB'){window.__mkPost();}
},false);
var lastBh=0;
document.addEventListener('mousemove',function(e){
  if(e.clientY<48||e.clientY>innerHeight-48){var n=Date.now();if(n-lastBh>400){lastBh=n;post('bh|1');}}
},{passive:true});
function init(){applyAll();try{new MutationObserver(function(){applyAll();}).observe(document.body,{childList:true});}catch(e){}}
if(document.readyState==='loading'){document.addEventListener('DOMContentLoaded',init);}else{init();}
})();";
    }
}
