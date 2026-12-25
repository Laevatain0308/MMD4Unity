"""Create a self-contained local gallery of the Unity Replay renders."""
from pathlib import Path
import base64
import html

root=Path('Temp/MmdPhysics')
out=Path('Builds/MmdPhysicsTrial')
out.mkdir(exist_ok=True,parents=True)
pages=[]
for p in sorted(root.glob('*.input')):
    meta=p.with_suffix('.label')
    title=meta.read_text(encoding='utf-8-sig') if meta.exists() else p.stem
    frames=[]
    for tick in (300,571,1164,1192):
        images=[]
        for backend in ('bullet','jolt'):
            data=p.with_suffix(f'.{tick}.{backend}.png').read_bytes()
            images.append('<img alt="'+backend+'" src="data:image/png;base64,'+base64.b64encode(data).decode()+'">')
        frames.append('<div class="pair">'+''.join(images)+'</div>')
    pages.append((html.escape(title),''.join(frames)))
if not pages: raise RuntimeError("No renders")
page="""<!doctype html><html lang="zh"><meta charset="UTF-8"><title>MMD · 物理同帧对照</title>
<style>
body{background:#131720;color:#e4e8f2;font:16px system-ui;margin:2em auto;padding:0 16px;max-width:960px}
h1{font-size:24px}small{color:#bbc6d5}select,button{background:#292f3b;color:inherit;border:0;border-radius:7px;padding:9px;font:inherit;margin:5px 3px;max-width:100%}
button[aria-pressed=true]{background:#95dee1;color:#132536}.pair,header{display:grid;grid-template-columns:1fr 1fr;text-align:center;gap:3px}
header{padding:10px}img{width:100%}[hidden]{display:none}
</style><h1>MMD 物理同帧对照</h1>
<small>Unity 预览场景 · 同一相机和动作 · 60 Hz · 以下为独立模拟结果，未包含原版 MMD 参考帧喵。</small>
<p><select aria-label="模型和动作" id="pair">"""
page+=''.join('<option>'+title+'</option>' for title,_ in pages)+'</select><br>'
page+=''.join(f'<button onclick="show({i})">{tick/60:.3f} s</button>' for i,tick in enumerate((300,571,1164,1192)))
page+='</p><header><strong>Bullet 2.75</strong><strong>Jolt 5.3.0</strong></header>'
page+=''.join(content for _,content in pages)
page+="""
<script>
const pick=document.getElementById('pair');let frame=3;
function show(k){
 frame=k;
 document.querySelectorAll('.pair').forEach((e,i)=>e.hidden=i!==4*pick.selectedIndex+k);
 document.querySelectorAll('button').forEach((e,i)=>e.setAttribute('aria-pressed',String(i===k)));
}
pick.onchange=()=>show(frame);show(frame);
</script></html>"""
(out/'comparison.html').write_text(page,encoding='utf8')
