// node onsets.js <exported Assets folder>   (needs ffmpeg)
// onsets.txt: how far into each of Valheim's footstep sounds the thud begins, in milliseconds:
// where the rise to half its loudest starts. Sounds that start at once are left out.
const fs = require('fs'), path = require('path'), cp = require('child_process');
const root = process.argv[2], meta = {}, prefabs = [];
(function walk(d) {
  for (const e of fs.readdirSync(d, { withFileTypes: true })) {
    const p = path.join(d, e.name);
    if (e.isDirectory()) walk(p);
    else if (e.name.endsWith('.meta')) {
      const m = fs.readFileSync(p, 'utf8').match(/guid: (\w+)/);
      if (m) meta[m[1]] = p.slice(0, -5);
    } else if (e.name.endsWith('.prefab')) prefabs.push(p);
  }
})(root);
const effects = new Set(), clips = new Set();
for (const p of prefabs) {
  for (const d of fs.readFileSync(p, 'utf8').split(/^--- /m)) {
    if (!d.includes('m_footstepCullDistance')) continue;
    for (const m of d.slice(d.indexOf('m_effects:'), d.indexOf('m_feet:')).matchAll(/guid: (\w+)/g)) effects.add(m[1]);
  }
}
for (const g of effects) {
  if (!meta[g]) continue;
  for (const d of fs.readFileSync(meta[g], 'utf8').split(/^--- /m)) {
    if (!d.includes('m_audioClips:')) continue;
    const list = d.slice(d.indexOf('m_audioClips:')).split(/\n  m_(?!audioClips)/)[0];
    for (const m of list.matchAll(/guid: (\w+)/g)) if (meta[m[1]]) clips.add(meta[m[1]]);
  }
}
const found = new Map();
for (const f of clips) {
  const b = cp.execFileSync('ffmpeg', ['-v', 'error', '-i', f, '-ac', '1', '-ar', '48000', '-f', 'f32le', '-'], { maxBuffer: 1 << 28 });
  const x = new Float32Array(b.buffer, b.byteOffset, b.length / 4), loud = [];
  for (let i = 0; i + 96 <= x.length; i += 96) { // 2 ms
    let s = 0;
    for (let j = 0; j < 96; j++) s += x[i + j] ** 2;
    loud.push(Math.sqrt(s / 96));
  }
  const top = Math.max(...loud);
  let at = loud.findIndex(v => v >= top * 0.5);
  while (at > 0 && loud[at - 1] > top * 0.1) at--;
  const name = path.basename(f, path.extname(f));
  if (at > 0) found.set(name, Math.max(at * 2, found.get(name) || 0));
}
fs.writeFileSync(path.join(__dirname, 'onsets.txt'), [...found].map(([n, ms]) => n + '|' + ms).sort().join('\n') + '\n');
console.log(clips.size + ' clips, ' + found.size + ' with a lead-in');
