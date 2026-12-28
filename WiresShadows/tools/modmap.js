// Builds ..\modmap.html from the code graph in ..\src\graphify-out: every function, what calls it,
// what it calls, its comment and its code. Run: node tools\modmap.js
const fs = require("fs"), path = require("path");
const src = path.join(__dirname, "..", "src");
const g = JSON.parse(fs.readFileSync(path.join(src, "graphify-out", "graph.json"), "utf8"));
const links = g.links || g.edges;

const files = {};
const read = f => files[f] || (files[f] = fs.existsSync(path.join(src, f))
  ? fs.readFileSync(path.join(src, f), "utf8").replace(/^\uFEFF/, "").replace(/\r/g, "").split("\n") : null);

// braces and semicolons outside strings and comments
const bare = s => s.replace(/"(\\.|[^"\\])*"|'(\\.|[^'\\])*'/g, '""').replace(/\/\/.*$/, "");
function body(lines, at) {
  let depth = 0, open = false, arrow = false;
  for (let i = at; i < lines.length; i++) {
    const s = bare(lines[i]);
    if (!open && s.includes("=>")) arrow = true;
    for (const c of s) {
      if (c === "{") { depth++; open = true; }
      else if (c === "}") depth--;
      else if (c === ";" && depth === 0 && (arrow || !open)) return lines.slice(at, i + 1);
    }
    if (open && depth === 0 && !arrow) return lines.slice(at, i + 1);
  }
  return lines.slice(at, at + 1);
}
function above(lines, at) {
  const note = [], attrs = [];
  for (let i = at - 1; i >= 0; i--) {
    const s = lines[i].trim();
    if (s.startsWith("//")) note.unshift(s.replace(/^\/+\s?/, ""));
    else if (s.startsWith("[")) attrs.unshift(s);
    else break;
  }
  return { note: note.join(" "), attrs: attrs.join(" ") };
}
// the nearest [HarmonyPatch] at or above: the Valheim function a Prefix / Postfix hangs on
function patched(lines, at) {
  for (let i = at; i >= 0 && i > at - 60; i--) {
    const m = lines[i].match(/HarmonyPatch\(typeof\((?:[\w.]+\.)?(\w+)\)\s*(?:,\s*(?:nameof\([\w.]*?(\w+)\)|"(\w+)"))?/);
    if (m) return m[1] + (m[2] || m[3] ? "." + (m[2] || m[3]) : "");
  }
  return "";
}

const all = Object.keys(g.nodes).length && g.nodes;
const hooks = new Map(); // function name -> the event it's signed up to
const walk = d => fs.readdirSync(d, { withFileTypes: true }).flatMap(e =>
  ["bin", "obj", "graphify-out"].includes(e.name) ? [] :
  e.isDirectory() ? walk(path.join(d, e.name)) : e.name.endsWith(".cs") ? [path.join(d, e.name)] : []);
for (const f of walk(src))
  for (const m of fs.readFileSync(f, "utf8").matchAll(/\b([\w.]*on[A-Z]\w+|[\w.]*\.sceneLoaded|[\w.]*SettingChanged|[\w.]*Changed)\s*\+=\s*(\w+)\s*;/g))
    hooks.set(path.relative(src, f).replace(/\\/g, "/") + ":" + m[2], m[1]);

const fn = new Map();
for (const n of all) {
  if (!n._callable || n._callable_class || !n.source_file) continue;
  const lines = read(n.source_file);
  if (!lines) continue;
  const at = parseInt((n.source_location || "L1").slice(1), 10) - 1;
  const parts = n.label.replace(/\(.*$/, "").split(".").filter(Boolean);
  const name = parts.pop(), type = parts.join(".") || path.basename(n.source_file, ".cs").split(".")[0];
  const { note, attrs } = above(lines, at);
  fn.set(n.id, { name, type,
    file: n.source_file.replace(/\\/g, "/"), line: at + 1, note, attrs, code: body(lines, at).join("\n"),
    calls: [], by: [] });
}
for (const e of links) {
  if (e.relation !== "calls" && e.relation !== "indirect_call") continue;
  const a = fn.get(e.source), b = fn.get(e.target);
  if (!a || !b || a === b) continue;
  if (!a.calls.includes(e.target)) a.calls.push(e.target);
  if (!b.by.includes(e.source)) b.by.push(e.source);
}

// The graph misses some calls (between the files of one class, and functions handed over by name),
// so each body is read too: Name in its own class, or Type.Name anywhere.
const known = new Map();
for (const [id, f] of fn) { const k = f.type.split(".").pop() + "." + f.name; (known.get(k) || known.set(k, []).get(k)).push(id); }
for (const [id, f] of fn) {
  const text = f.code.split("\n").map(bare).join("\n");
  for (const m of text.matchAll(/(?:\b([A-Za-z_]\w*)\s*\.\s*)?\b([A-Za-z_]\w*)\b(?=\s*(\(|[;,)]))/g)) {
    const [, on, name, next] = m;
    const owner = on && on !== "this" ? on : f.type.split(".").pop();
    if (!on && next !== "(" && !/(\+=|-=|\(|,)\s*$/.test(text.slice(Math.max(0, m.index - 4), m.index))) continue;
    for (const to of known.get(owner + "." + name) || []) {
      if (to === id) continue;
      if (!f.calls.includes(to)) f.calls.push(to);
      if (!fn.get(to).by.includes(id)) fn.get(to).by.push(id);
    }
  }
}

for (const f of fn.values()) {
  const lines = read(f.file);
  if (/^(Prefix|Postfix|Transpiler|Finalizer)$/.test(f.name) || /Harmony(Prefix|Postfix|Transpiler)/.test(f.attrs)) {
    f.group = "patch"; f.on = patched(lines, f.line - 1);
  } else if (hooks.has(f.file + ":" + f.name)) {
    f.on = hooks.get(f.file + ":" + f.name);
    f.group = /Camera\.on/.test(f.on) ? "draw" : "event";
  } else if (/^(Update|LateUpdate|FixedUpdate)$/.test(f.name)) f.group = "frame";
  else if (/^(Awake|Start|OnEnable|OnDisable|OnDestroy)$/.test(f.name)) f.group = "life";
  else if (!f.by.length) f.group = "other";
}

const data = JSON.stringify(Object.fromEntries(fn)).replace(/</g, "\\u003c");
const page = `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>Wire's Shadows mod map</title>
<style>
:root{--bg:#fdf6ec;--panel:#fff;--ink:#2b2433;--dim:#7d7488;--line:#d9cfe3;--hi:#ffe3a3;--code:#f4eef9}
@media (prefers-color-scheme:dark){:root{--bg:#191620;--panel:#231f2d;--ink:#ece7f4;--dim:#9d93ad;--line:#40394f;--hi:#5a4a1e;--code:#15121b}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.4 "Segoe UI",sans-serif;display:flex;height:100vh}
nav{width:300px;min-width:300px;border-right:2px solid var(--line);display:flex;flex-direction:column;background:var(--panel)}
h1{font-size:17px;margin:12px 12px 6px}
input{margin:0 12px 8px;padding:7px 10px;border:2px solid var(--line);border-radius:14px;background:var(--bg);color:var(--ink)}
#list{overflow:auto;padding:0 8px 20px}
details{margin:4px 0}summary{cursor:pointer;font-weight:600;padding:4px}
.row{cursor:pointer;padding:2px 8px 2px 18px;border-radius:8px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.row:hover{background:var(--hi)}.row.on{background:var(--hi);font-weight:600}
.row small{color:var(--dim)}
main{flex:1;overflow:auto;padding:16px 20px}
#graph{position:relative;display:grid;grid-template-columns:1fr 1fr 1fr;gap:50px;align-items:center;margin-bottom:14px}
#graph svg{position:absolute;inset:0;width:100%;height:100%;pointer-events:none}
.col{display:flex;flex-direction:column;gap:6px;min-width:0}.col h3{margin:0;font-size:12px;color:var(--dim);text-align:center}
.bub{position:relative;border:2px solid var(--c);border-radius:16px;padding:5px 12px;background:var(--panel);cursor:pointer;overflow-wrap:anywhere}
.bub:hover{background:var(--hi)}.bub small{display:block;color:var(--dim);font-size:11px}
.mid .bub{background:var(--hi);font-size:17px;font-weight:700;border-width:3px}
.note{background:var(--panel);border-left:5px solid var(--c);padding:8px 12px;border-radius:6px;margin:8px 0;max-width:90ch}
pre{background:var(--code);border-radius:10px;padding:12px;overflow:auto;font:12.5px/1.45 Consolas,monospace}
</style></head><body>
<nav><h1>🗺️ Wire's Shadows mod map</h1><input id="q" placeholder="🔎 function, file or Valheim name"><div id="list"></div></nav>
<main><div id="graph"></div><div id="info"></div></main>
<script id="data" type="application/json">${data}</script>
<script>
const F=JSON.parse(document.getElementById("data").textContent),ids=Object.keys(F);
const G={frame:["🫀 Every frame","#e5578a"],draw:["📷 Every frame, as a camera draws","#3f8fd8"],patch:["🪝 Hooked into Valheim","#e08a2e"],
event:["🔔 On an event","#8b6fd6"],life:["🌱 Starting and stopping","#3faa6a"],other:["🧩 No caller found","#8a8a99"]};
const esc=s=>String(s).replace(/[&<>"]/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"}[c]));
const hue=s=>{let h=0;for(const c of s)h=(h*31+c.charCodeAt(0))%360;return"hsl("+h+" 60% 55%)"};
const label=id=>F[id].type+"."+F[id].name+(F[id].on?" ← "+F[id].on:"");
const sort=a=>a.sort((x,y)=>label(x).localeCompare(label(y)));
const row=id=>'<div class="row" data-id="'+esc(id)+'" title="'+esc(label(id))+'">'+esc(F[id].type+"."+F[id].name)+(F[id].on?" <small>← "+esc(F[id].on)+"</small>":"")+"</div>";
let cur;
function list(){
  const q=document.getElementById("q").value.trim().toLowerCase();let h="";
  if(q){const hit=sort(ids.filter(i=>(label(i)+" "+F[i].file).toLowerCase().includes(q)));h=hit.map(row).join("")||"<p>nothing 🙈</p>";}
  else{
    for(const k in G){const m=sort(ids.filter(i=>F[i].group===k));h+="<details"+(k==="frame"||k==="draw"?" open":"")+"><summary>"+G[k][0]+" ("+m.length+")</summary>"+m.map(row).join("")+"</details>";}
    const by={};ids.forEach(i=>(by[F[i].file]=by[F[i].file]||[]).push(i));
    h+="<details><summary>📁 Everything, by file ("+ids.length+")</summary>"+Object.keys(by).sort().map(f=>"<details><summary>"+esc(f)+"</summary>"+by[f].sort((a,b)=>F[a].line-F[b].line).map(row).join("")+"</details>").join("")+"</details>";
  }
  document.getElementById("list").innerHTML=h;mark();
}
const mark=()=>document.querySelectorAll(".row").forEach(r=>r.classList.toggle("on",r.dataset.id===cur));
const bub=id=>'<div class="bub" data-id="'+esc(id)+'" style="--c:'+hue(F[id].file)+'">'+esc(F[id].name)+"<small>"+esc(F[id].type)+" · "+F[id].calls.length+" calls</small></div>";
function show(id){
  cur=id;const f=F[id],c=hue(f.file);
  document.getElementById("graph").innerHTML="<svg></svg>"+
    '<div class="col in"><h3>called by</h3>'+(sort(f.by.slice()).map(bub).join("")||(f.group?'<div class="bub" style="--c:'+G[f.group][1]+'">'+G[f.group][0]+(f.on?"<small>"+esc(f.on)+"</small>":"")+"</div>":""))+"</div>"+
    '<div class="col mid"><div class="bub" style="--c:'+c+'">'+esc(f.name)+"<small>"+esc(f.type)+"</small></div></div>"+
    '<div class="col out"><h3>calls</h3>'+(f.calls.map(bub).join("")||"<h3>nothing else in the mod</h3>")+"</div>";
  document.getElementById("info").innerHTML=(f.note?'<div class="note" style="--c:'+c+'">'+esc(f.note)+"</div>":"")+
    "<p><b>src/"+esc(f.file)+":"+f.line+"</b></p><pre>"+esc(f.code)+"</pre>";
  draw();mark();history.replaceState(null,"","#"+encodeURIComponent(id));document.querySelector("main").scrollTop=0;
}
function draw(){
  const g=document.getElementById("graph"),s=g.querySelector("svg"),mid=g.querySelector(".mid .bub");if(!s)return;
  const o=g.getBoundingClientRect(),m=mid.getBoundingClientRect();let h="";
  const path=(x1,y1,x2,y2,c)=>{const k=(x2-x1)/2;h+='<path d="M'+x1+" "+y1+"C"+(x1+k)+" "+y1+" "+(x2-k)+" "+y2+" "+x2+" "+y2+'" fill="none" stroke="'+c+'" stroke-width="2" opacity=".7"/>';};
  g.querySelectorAll(".in .bub").forEach(b=>{const r=b.getBoundingClientRect();path(r.right-o.left,r.top+r.height/2-o.top,m.left-o.left,m.top+m.height/2-o.top,b.style.getPropertyValue("--c"));});
  g.querySelectorAll(".out .bub").forEach(b=>{const r=b.getBoundingClientRect();path(m.right-o.left,m.top+m.height/2-o.top,r.left-o.left,r.top+r.height/2-o.top,b.style.getPropertyValue("--c"));});
  s.innerHTML=h;
}
document.addEventListener("click",e=>{const t=e.target.closest("[data-id]");if(t)show(t.dataset.id);});
document.getElementById("q").addEventListener("input",list);
addEventListener("resize",draw);
list();
const start=decodeURIComponent(location.hash.slice(1));
show(F[start]?start:ids.find(i=>F[i].name==="RunFrame")||ids[0]);
</script></body></html>`;
fs.writeFileSync(path.join(__dirname, "..", "modmap.html"), page);
const n = {}; for (const f of fn.values()) n[f.group || "inner"] = (n[f.group || "inner"] || 0) + 1;
console.log(fn.size, "functions", JSON.stringify(n), (page.length / 1e6).toFixed(2) + " MB");
