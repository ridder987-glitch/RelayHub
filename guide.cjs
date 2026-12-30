const fs=require('node:fs')
const [heading,...sections]=fs.readFileSync('Guide.md','utf8').replace(/\r/g,'').trim().split(/^## /m)
const n=i=>String(i+1).padStart(2,'0')
const title=s=>s.split('\n')[0]
const esc=s=>s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;')
const rich=s=>esc(s).replace(/\[([^\]]+)\]\((https:\/\/[^)]+)\)/g,'<a href="$2">$1</a>').replace(/\b(RH_[A-Z_]+|rh_[a-z_]+|RelayHubSetup\.exe|cursor_demo|[0-9]{5}|AI-HANDOFF\.md|START-HERE\.md)\b/g,'<code>$1</code>')
const contents=sections.map((s,i)=>n(i)+'   '+title(s))
const intro=fs.readFileSync('00-START-HERE.txt','utf8').replace(/\r/g,'').trim()
const [first,ask,fallback]=intro.split('\n\n')
const plain=intro+'\n\n'+'RELAYHUB     /     1.0.0     /     WINDOWS + 3DS\n'+heading.split('\n')[1]+'\n\nCONTENTS\n'+contents.join('\n')+'\n\n'+sections.map((s,i)=>'─'.repeat(65)+'\n'+contents[i].toUpperCase()+'\n'+'─'.repeat(65)+'\n'+s.slice(title(s).length+1).replace(/^### /gm,'').replace(/\[([^\]]+)\]\((https:\/\/[^)]+)\)/g,'$1 ($2)')).join('')
fs.writeFileSync('START-HERE.txt',plain.replace(/\n/g,'\r\n'))
function render(s,i){
 let out='<section id="s'+n(i)+'"><h2><em>'+n(i)+'</em>'+title(s)+'</h2>', current=''
 function block(tag){if(tag===current)return;if(current)out+='</'+current+'>';if(tag)out+='<'+tag+'>';current=tag}
 for(let l of s.trim().split('\n').slice(1)){
  if(!l)continue
  if(l.startsWith('    ')){block('pre');out+=esc(l.slice(4))+'\n';continue}
  if(l.startsWith('- ')){block('ul');out+='<li>'+rich(l.slice(2))+'</li>';continue}
  if(/^\d+\. /.test(l)){block('ol');out+='<li value="'+parseInt(l)+'">'+rich(l.replace(/^\d+\. /,''))+'</li>';continue}
  block('');out+=l.startsWith('### ')?'<h3>'+rich(l.slice(4))+'</h3>':'<p>'+rich(l)+'</p>'
 }
 block('');return out+'<a class="top" href="#top">Back to contents ↑</a></section>'
}
const html=`<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>RelayHub • Owner and developer guide</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f4f7f9;color:#21344b;font:16px/1.62 "Segoe UI",Arial,sans-serif}main{margin:auto;width:min(1120px,94%);padding:36px 0 80px;display:grid;grid-template-columns:272px minmax(0,1fr);gap:34px}
header{background:#102236;color:white;border-top:5px solid #52e3c5;padding:36px max(3%,calc((100% - 1120px)/2)) 42px}header small,nav b{font-size:12px;letter-spacing:2px;font-weight:700;color:#66e5cc}
h1{font-size:48px;letter-spacing:-1.8px;line-height:1.1;margin:15px 0 8px}h1 span{color:#61e8c9}header p{font-size:19px;color:#d3e2f2;margin:0}
nav{position:sticky;top:14px;align-self:start;max-height:96vh;overflow:auto}nav b{display:block;color:#466982;padding:0 10px 10px}nav a{color:#2d445b;display:flex;gap:12px;text-decoration:none;font-weight:600;font-size:14px;line-height:1.35;padding:9px;border-radius:6px}nav a:hover,nav a:focus{background:#d9f4ee;color:#005f53}
em,code,pre{font-family:Consolas,monospace}em{color:#087469;font-weight:bold;font-style:normal}article{min-width:0}section{background:white;border:1px solid #dee7eb;border-radius:15px;margin-bottom:24px;padding:30px 36px;scroll-margin-top:14px}section:target{border-color:#279989}
h2{display:flex;gap:14px;align-items:center;font-size:25px;line-height:1.25;letter-spacing:-.4px;margin:0 0 17px;color:#102236}h2 em{padding:8px 10px;border-radius:8px;background:#dbf8ef;font-size:17px}h3{margin:27px 0 8px;font-size:18px}p,li{overflow-wrap:anywhere}ul,ol{padding-left:24px}li{margin:10px 0;padding-left:6px}li::marker{font-weight:700;color:#087469}a{color:#1260ad;text-underline-offset:3px}code{font-size:.92em;color:#145f71;background:#ebf5f8;border-radius:4px;padding:1px 3px}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#152e45;border-radius:8px;color:#a5f9e4;padding:14px 18px;font-size:14px}.top{display:inline-block;margin-top:8px;font-size:13px;font-weight:600}
header .start{padding:0 0 22px;border-bottom:1px solid #345064;margin-bottom:23px;max-width:960px}
.start strong{display:block;font-size:clamp(17px,2.4vw,22px);line-height:1.38;color:#69efd0}
.start blockquote{background:#1c3851;color:#fff;padding:14px 19px;border-radius:0 9px 9px 0;border-left:4px solid #61e8c9;margin:13px 0;font-size:clamp(16px,2vw,19px);line-height:1.5;user-select:all;cursor:text}
.start p{font-size:14px;line-height:1.55}
@media print{.start strong,.start blockquote,.start p{color:black;background:white}}
@media(max-width:850px){main{display:block}nav{position:static;max-height:none;margin:0 0 26px}section{padding:22px}h2{font-size:22px}header{padding:25px 5%}h1{font-size:39px}}
@media print{body{background:white;font-size:11pt}main{display:block;width:100%}header,section{background:white;color:black;border:none;padding:0}header p,header small,h1 span{color:black}nav,.top{display:none}h2,h3{break-after:avoid}li,pre{break-inside:avoid}pre{color:black}a[href^="https"]::after{content:" (" attr(href) ")"}}
</style><body id="top"><header><div class="start"><strong>${esc(first)}</strong><blockquote>${esc(ask)}</blockquote><p>${esc(fallback)}</p></div><small>OWNER &amp; DEVELOPER GUIDE &nbsp; / &nbsp; 1.0.0</small><h1>Relay<span>Hub</span></h1><p>${heading.split('\n')[1]}</p></header><main><nav aria-label="Contents"><b>CONTENTS</b>${sections.map((s,i)=>'<a href="#s'+n(i)+'"><em>'+n(i)+'</em>'+title(s)+'</a>').join('')}</nav><article>${sections.map(render).join('')}</article></main></body></html>`
fs.writeFileSync('README.html',html)

