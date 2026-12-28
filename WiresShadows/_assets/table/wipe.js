// Before/after wipe GIF. Each side gets its own 256-colour palette; frames store only what changed.
// Run from an empty temp folder: node wipe.js <out.gif>
const fs = require('fs'), cp = require('child_process');
const W = 1720, H = 720, N = W * H;
const SRC = 'D:/WireMods/WiresShadows/images/new2/gif/';
const OUT = process.argv[2];
fs.copyFileSync('D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets/Resources/fonts/averia_sans_libre/AveriaSansLibre-Bold.ttf', 'font.ttf');
const ff = a => cp.execFileSync('ffmpeg', ['-v', 'error', '-y', ...a]);

function layer(name, file, right, lines) {
  ff(['-i', SRC + file, '-vf', `scale=${W}:${H}:flags=lanczos`, '-f', 'rawvideo', '-pix_fmt', 'rgb24', name + '.raw']);
  const p = fs.readFileSync(name + '.raw');
  // soft dark corner behind the words
  const cx = right ? W : 0, rx = right ? 900 : 660, ry = right ? 300 : 250;
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) {
    const d = Math.hypot((x - cx) / rx, (y - H) / ry);
    if (d >= 1) continue;
    const k = 1 - 0.78 * Math.min(1, (1 - d) * 1.7), i = (y * W + x) * 3;
    p[i] *= k; p[i + 1] *= k; p[i + 2] *= k;
  }
  fs.writeFileSync(name + '.raw', p);
  const draw = lines.map(([text, size, color, up], n) => {
    fs.writeFileSync(`${name}${n}.txt`, text);
    return `drawtext=fontfile=font.ttf:textfile=${name}${n}.txt:fontsize=${size}:fontcolor=${color}:borderw=${size > 50 ? 4 : 2}:bordercolor=0x1a0f08:shadowx=3:shadowy=3:shadowcolor=black@0.7:x=${right ? 'w-tw-36' : '36'}:y=h-${up}-ascent`;
  }).join(',');
  ff(['-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', `${W}x${H}`, '-i', name + '.raw', '-vf', draw, '-f', 'rawvideo', '-pix_fmt', 'rgb24', name + '.txt.raw']);
  return fs.readFileSync(name + '.txt.raw');
}
// the same label top centre on both sides, so a picture stuck on its first frame says what it is
const box = { x0: W, x1: 0, y0: H, y1: 0 };
function label(name, p) {
  fs.writeFileSync(name + '.plain.raw', p);
  ff(['-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', `${W}x${H}`, '-i', name + '.plain.raw', '-vf',
    'drawtext=fontfile=font.ttf:text=Animated GIF:fontsize=22:fontcolor=0xbdbdbd:box=1:boxcolor=black@0.5:boxborderw=10:x=(w-tw)/2:y=24',
    '-f', 'rawvideo', '-pix_fmt', 'rgb24', name + '.gif.raw']);
  const q = fs.readFileSync(name + '.gif.raw');
  for (let y = 0; y < 100; y++) for (let x = W / 2 - 200; x < W / 2 + 200; x++)
    if (q[(y * W + x) * 3] !== p[(y * W + x) * 3]) {
      box.x0 = Math.min(box.x0, x); box.x1 = Math.max(box.x1, x); box.y0 = Math.min(box.y0, y); box.y1 = Math.max(box.y1, y);
    }
  return q;
}

const GOLD = '0xffb84d', WHITE = '0xf4ecdc', SOFT = '0xd8c7a4';
const A = label('a', layer('a', 'vanilla.jpg', false, [
  ['BEFORE', 76, GOLD, 90], ['Vanilla, 65 fps, max settings', 34, WHITE, 40]]));
const B = label('b', layer('b', 'mod.jpg', true, [
  ['AFTER', 76, GOLD, 130], ["Wire\u2019s Shadows, 90 fps, \u201cFull\u201d preset", 34, WHITE, 80],
  ['110 fps with only the performance options on', 27, SOFT, 36]]));

// index 0 is transparent, 1..3 the wipe line's colours, the rest come from the picture
const UI = [[0, 0, 0], [60, 38, 16], [255, 214, 140], [255, 236, 190]];
function quantize(rgb) {
  const count = new Map();
  for (let i = 0; i < N * 3; i += 3) {
    const k = (rgb[i] >> 2) << 12 | (rgb[i + 1] >> 2) << 6 | rgb[i + 2] >> 2;
    count.set(k, (count.get(k) || 0) + 1);
  }
  const all = [...count].map(([k, n]) => [(k >> 12) * 4 + 2, (k >> 6 & 63) * 4 + 2, (k & 63) * 4 + 2, n]);
  const measure = list => {
    let best = 0, axis = 0, total = 0;
    for (const c of list) total += c[3];
    for (let a = 0; a < 3; a++) {
      let m = 0, v = 0;
      for (const c of list) m += c[a] * c[3];
      m /= total;
      for (const c of list) v += (c[a] - m) ** 2 * c[3];
      if (v > best) { best = v; axis = a; }
    }
    return { list, total, axis, score: list.length > 1 ? best : 0 };
  };
  const boxes = [measure(all)];
  while (boxes.length < 256 - UI.length) {
    let at = 0;
    for (let i = 1; i < boxes.length; i++) if (boxes[i].score > boxes[at].score) at = i;
    const b = boxes[at];
    if (!b.score) break;
    b.list.sort((x, y) => x[b.axis] - y[b.axis]);
    let sum = 0, cut = 1;
    for (; cut < b.list.length - 1; cut++) { sum += b.list[cut - 1][3]; if (sum >= b.total / 2) break; }
    boxes.splice(at, 1, measure(b.list.slice(0, cut)), measure(b.list.slice(cut)));
  }
  const pal = UI.concat(boxes.map(b => [0, 1, 2].map(a => Math.round(b.list.reduce((s, c) => s + c[a] * c[3], 0) / b.total))));
  const cache = new Int16Array(1 << 18).fill(-1);
  const near = (r, g, b) => {
    const k = (r >> 2) << 12 | (g >> 2) << 6 | b >> 2;
    if (cache[k] >= 0) return cache[k];
    let best = 1e9, at = UI.length;
    for (let i = UI.length; i < pal.length; i++) {
      const c = pal[i], d = 2 * (c[0] - r) ** 2 + 4 * (c[1] - g) ** 2 + 3 * (c[2] - b) ** 2;
      if (d < best) { best = d; at = i; }
    }
    return cache[k] = at;
  };
  // error diffusion, once per picture, so the grain never moves between frames
  const idx = new Uint8Array(N), work = Float32Array.from(rgb);
  const clamp = v => v < 0 ? 0 : v > 255 ? 255 : v | 0;
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) {
    const i = (y * W + x) * 3;
    const n = near(clamp(work[i]), clamp(work[i + 1]), clamp(work[i + 2]));
    idx[y * W + x] = n;
    for (let a = 0; a < 3; a++) {
      const e = (clamp(work[i + a]) - pal[n][a]) * 0.85;
      if (x + 1 < W) work[i + 3 + a] += e * 7 / 16;
      if (y + 1 < H) {
        if (x > 0) work[i + W * 3 - 3 + a] += e * 3 / 16;
        work[i + W * 3 + a] += e * 5 / 16;
        if (x + 1 < W) work[i + W * 3 + 3 + a] += e / 16;
      }
    }
  }
  return { pal, idx, near, rgb };
}
const sides = [quantize(A), quantize(B)];

// what each pixel shows with the line at x: 0 before, 1 after, 2.. a line colour
function scene(x) {
  const s = new Uint8Array(N);
  for (let y = 0; y < H; y++) {
    const row = y * W, edge = Math.max(0, Math.min(W, x));
    s.fill(0, row, row + edge); s.fill(1, row + edge, row + W);
  }
  if (x <= 0 || x >= W) return s;
  // a thin highlight line between the two, passing under the label
  for (let y = 0; y < H; y++) [1, 2, 3, 1].forEach((c, d) => {
    const px = x - 2 + d;
    if (px < 0 || px >= W || px >= box.x0 && px <= box.x1 && y >= box.y0 && y <= box.y1) return;
    s[y * W + px] = c + 1;
  });
  return s;
}

const out = [];
const u16 = v => [v & 255, v >> 8];
function lzw(data, bytes) {
  const CLEAR = 256, END = 257;
  let dict = new Map(), next = 258, size = 9, acc = 0, bits = 0, block = [];
  const emit = code => {
    acc |= code << bits; bits += size;
    while (bits >= 8) {
      block.push(acc & 255); acc >>>= 8; bits -= 8;
      if (block.length === 255) { bytes.push(255, ...block); block = []; }
    }
  };
  bytes.push(8); emit(CLEAR);
  let cur = data[0];
  for (let i = 1; i < data.length; i++) {
    const k = cur << 8 | data[i], hit = dict.get(k);
    if (hit !== undefined) { cur = hit; continue; }
    emit(cur);
    if (next < 4096) {
      dict.set(k, next);
      if (next === 1 << size && size < 12) size++;
      next++;
    } else { emit(CLEAR); dict = new Map(); next = 258; size = 9; }
    cur = data[i];
  }
  emit(cur); emit(END);
  if (bits) block.push(acc & 255);
  if (block.length) bytes.push(block.length, ...block);
  bytes.push(0);
}

let shown = null, frames = [];
function frame(x, delay) {
  const s = scene(x);
  let x0 = W, x1 = -1, y0 = H, y1 = -1;
  for (let y = 0; y < H; y++) for (let px = 0; px < W; px++) {
    if (shown && shown[y * W + px] === s[y * W + px]) continue;
    if (px < x0) x0 = px; if (px > x1) x1 = px; if (y < y0) y0 = y; if (y > y1) y1 = y;
  }
  if (x1 < 0) { frames[frames.length - 1].delay += delay; return; }
  // the palette of whichever picture this frame uncovers more of
  let n0 = 0, n1 = 0;
  for (let y = y0; y <= y1; y++) for (let px = x0; px <= x1; px++) {
    const i = y * W + px;
    if (shown && shown[i] === s[i]) continue;
    if (s[i] === 0) n0++; else if (s[i] === 1) n1++;
  }
  const own = n1 > n0 ? 1 : 0, q = sides[own];
  const w = x1 - x0 + 1, h = y1 - y0 + 1, data = new Uint8Array(w * h);
  for (let y = 0; y < h; y++) for (let px = 0; px < w; px++) {
    const i = (y + y0) * W + px + x0, c = s[i];
    if (shown && shown[i] === c) continue; // 0: leave what is there
    if (c >= 2) data[y * w + px] = c - 1;
    else if (c === own) data[y * w + px] = q.idx[i];
    else { const p = sides[c].rgb; data[y * w + px] = q.near(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]); }
  }
  frames.push({ delay, x0, y0, w, h, data, pal: q.pal });
  shown = s;
}

const ease = t => t < 0.5 ? 4 * t * t * t : 1 - (-2 * t + 2) ** 3 / 2;
function sweep(from, to, steps, hold) {
  for (let i = 1; i <= steps; i++) frame(Math.round(from + (to - from) * ease(i / steps)), i === steps ? hold : 4);
}
const mid = W / 2;
frame(W, 120);
sweep(W, mid, 22, 180);
sweep(mid, 0, 22, 220);
sweep(0, mid, 22, 120);
sweep(mid, W, 22, 120);

out.push(...Buffer.from('GIF89a'), ...u16(W), ...u16(H), 0x70, 0, 0);
out.push(0x21, 0xff, 11, ...Buffer.from('NETSCAPE2.0'), 3, 1, 0, 0, 0);
for (const f of frames) {
  out.push(0x21, 0xf9, 4, 0x05, ...u16(f.delay), 0, 0);
  out.push(0x2c, ...u16(f.x0), ...u16(f.y0), ...u16(f.w), ...u16(f.h), 0x87);
  for (let i = 0; i < 256; i++) out.push(...(f.pal[i] || [0, 0, 0]));
  const bytes = [];
  lzw(f.data, bytes);
  for (let i = 0; i < bytes.length; i++) out.push(bytes[i]);
}
out.push(0x3b);
fs.writeFileSync(OUT, Buffer.from(out));
console.log(`${frames.length} frames, ${(out.length / 1048576).toFixed(1)} MB`);
