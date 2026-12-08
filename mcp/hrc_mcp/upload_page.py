"""上传页：一张自包含的静态页，不引用任何外部资源（内网、无 CDN）。种类识别和大小、个数校验都在后端，这里不重复。"""

from html import escape

_PAGE = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>上传考勤文件</title>
<style>
:root{--bg:#fff;--fg:#1f2328;--muted:#656d76;--line:#d0d7de;--accent:#0969da;--bad:#cf222e;--ok:#1a7f37}
@media (prefers-color-scheme:dark){:root{--bg:#0d1117;--fg:#e6edf3;--muted:#8d96a0;--line:#30363d;--accent:#4493f8;--bad:#f85149;--ok:#3fb950}}
body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.6 system-ui,-apple-system,"PingFang SC","Microsoft YaHei",sans-serif}
main{max-width:640px;margin:0 auto;padding:24px 16px}
.meta{color:var(--muted)}
#drop{border:2px dashed var(--line);border-radius:8px;padding:32px 16px;text-align:center;margin:16px 0}
#drop.over{border-color:var(--accent)}
ul{padding-left:0;list-style:none}
li{display:flex;justify-content:space-between;gap:8px;border-bottom:1px solid var(--line);padding:6px 0;word-break:break-all}
button{font:inherit;padding:6px 16px;border-radius:6px;border:1px solid var(--line);background:var(--bg);color:var(--fg);cursor:pointer}
#send{background:var(--accent);color:#fff;border-color:var(--accent)}
.bad{color:var(--bad)} .ok{color:var(--ok)}
</style></head><body><main>
<h1>上传考勤文件</h1>
<p class="meta">所属月份 __MONTH__ · 链接 __DEADLINE__ 前有效 · 默认只重算所属月份那一期，预览时可以在对话里改</p>
<div id="drop">把这个月整理好的 xlsx 拖到这里，或 <button type="button" id="pick">选择文件</button>
<input id="input" type="file" accept=".xlsx" multiple hidden></div>
<ul id="list"></ul>
<button type="button" id="send">上传</button>
<p id="msg" role="status"></p>
</main><script>
const files=[];
const $=id=>document.getElementById(id);
const list=$('list'),msg=$('msg'),send=$('send'),input=$('input'),drop=$('drop');
function render(){list.replaceChildren(...files.map((f,i)=>{const li=document.createElement('li');const s=document.createElement('span');s.textContent=f.name;
  const b=document.createElement('button');b.type='button';b.textContent='移除';b.onclick=()=>{files.splice(i,1);render()};li.append(s,b);return li}))}
function add(fl){const skipped=[];
  for(const f of fl){
    if(f.name.startsWith('~$')){skipped.push(f.name+'（Office 打开文件时留下的临时文件）');continue}
    if(files.some(x=>x.name===f.name&&x.size===f.size)){skipped.push(f.name+'（已经选过）');continue}
    files.push(f)}
  render();msg.className=skipped.length?'bad':'';msg.textContent=skipped.length?'没有加入：'+skipped.join('、'):''}
$('pick').onclick=()=>input.click();
input.onchange=()=>{add(input.files);input.value=''};
drop.ondragover=e=>{e.preventDefault();drop.classList.add('over')};
drop.ondragleave=()=>drop.classList.remove('over');
drop.ondrop=e=>{e.preventDefault();drop.classList.remove('over');add(e.dataTransfer.files)};
send.onclick=async()=>{
  if(!files.length){msg.className='bad';msg.textContent='还没有选文件';return}
  send.hidden=true;msg.className='';msg.textContent='正在上传…';
  const fd=new FormData();files.forEach(f=>fd.append('files',f,f.name));
  try{const r=await fetch(location.pathname,{method:'POST',body:fd});
    if(!(r.headers.get('content-type')||'').includes('json')){msg.className='bad';
      msg.textContent=r.status===413?'文件太大：一次上传合计不能超过 64 MB，请分两次传':'上传没有完成（服务器返回 '+r.status+'），请稍后重试';send.hidden=false;return}
    const j=await r.json();
    if(j.ok){msg.className='ok';msg.textContent='已收到 '+j.fileCount+' 个文件'+(j.droppedLockFiles?'（另有 '+j.droppedLockFiles+' 个 Office 临时文件已忽略）':'')+'，回到对话说「看看导入预览」。';
      const a=document.createElement('a');a.href=j.taskUrl;a.textContent='在 HR.C 里查看任务';msg.append(' ',a);files.length=0;render()}
    else{msg.className='bad';msg.textContent=j.message;send.hidden=false}}
  catch(e){msg.className='bad';msg.textContent='上传没有完成，请检查网络后重试';send.hidden=false}};
</script></body></html>"""

_GONE = """<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>链接已失效</title><style>body{margin:0;padding:24px 16px;font:15px/1.6 system-ui,sans-serif;background:#fff;color:#1f2328}
@media (prefers-color-scheme:dark){body{background:#0d1117;color:#e6edf3}}</style></head>
<body><p>链接已失效或已用过，请回到对话重新要一个上传链接。</p></body></html>"""


def render_page(month: str, deadline: str) -> str:
    return _PAGE.replace("__MONTH__", escape(month)).replace("__DEADLINE__", escape(deadline))


def render_gone(reusable: bool = False) -> str:
    """对账链接到期前可重传，不存在「已用过」。"""
    return _GONE.replace("链接已失效或已用过", "链接已失效") if reusable else _GONE


_RECONCILE_PAGE = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>上传企微月报</title>
<style>
:root{--bg:#fff;--fg:#1f2328;--muted:#656d76;--line:#d0d7de;--accent:#0969da;--bad:#cf222e;--ok:#1a7f37}
@media (prefers-color-scheme:dark){:root{--bg:#0d1117;--fg:#e6edf3;--muted:#8d96a0;--line:#30363d;--accent:#4493f8;--bad:#f85149;--ok:#3fb950}}
body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.6 system-ui,-apple-system,"PingFang SC","Microsoft YaHei",sans-serif}
main{max-width:640px;margin:0 auto;padding:24px 16px}
.meta{color:var(--muted)}
#drop{border:2px dashed var(--line);border-radius:8px;padding:32px 16px;text-align:center;margin:16px 0}
#drop.over{border-color:var(--accent)}
button{font:inherit;padding:6px 16px;border-radius:6px;border:1px solid var(--line);background:var(--bg);color:var(--fg);cursor:pointer}
.bad{color:var(--bad)} .ok{color:var(--ok)}
#msg p{margin:4px 0}
</style></head><body><main>
<h1>上传企微月报</h1>
<p class="meta">对账周期 __PERIOD__ · 链接 __DEADLINE__ 前有效 · 文件本身只在服务内存里读，不入库、不落盘，比对完即删，只有比对结果进对话；到期前可重传，重传会替换上一份</p>
<div id="drop">把企微导出的月报（xlsx 或 csv，一次一个文件）拖到这里，或 <button type="button" id="pick">选择文件</button>
<input id="input" type="file" accept=".xlsx,.csv" hidden></div>
<div id="msg" role="status"></div>
</main><script>
const $=id=>document.getElementById(id);
const msg=$('msg'),input=$('input'),drop=$('drop');
function say(cls,lines){msg.replaceChildren(...lines.map(t=>{const p=document.createElement('p');p.className=cls;p.textContent=t;return p}))}
async function send(f){
  if(!f)return;say('',['正在上传…']);
  const fd=new FormData();fd.append('file',f,f.name);
  try{const r=await fetch(location.pathname,{method:'POST',body:fd});
    if(!(r.headers.get('content-type')||'').includes('json')){
      say('bad',[r.status===413?'文件太大，请确认上传的是企微月报':'上传没有完成（服务器返回 '+r.status+'），请稍后重试']);return}
    const j=await r.json();
    if(!j.ok){say('bad',[j.message]);return}
    const lines=['认出 '+j.people+' 人。','会比的列：'+(j.compared.join('、')||'无')+'。','不比对的列（逐日、加班等）：'+j.notCompared+' 列。',
      j.unknown.length?'认不出、整列不比的列：'+j.unknown.join('、')+'。':'没有认不出的列。','回到对话说「传好了」。'];
    say('ok',lines)}
  catch(e){say('bad',['上传没有完成，请检查网络后重试'])}}
$('pick').onclick=()=>input.click();
input.onchange=()=>{send(input.files[0]);input.value=''};
drop.ondragover=e=>{e.preventDefault();drop.classList.add('over')};
drop.ondragleave=()=>drop.classList.remove('over');
drop.ondrop=e=>{e.preventDefault();drop.classList.remove('over');send(e.dataTransfer.files[0])};
</script></body></html>"""


def render_reconcile_page(period: str, deadline: str) -> str:
    return _RECONCILE_PAGE.replace("__PERIOD__", escape(period)).replace("__DEADLINE__", escape(deadline))
