# Writes the clip as an animated WebP in which every frame replaces its rectangle (never blends),
# so see-through pixels can't build up or stay behind.
import subprocess, struct, sys, os, tempfile
W, H, FPS = 1680, 720, 25
out, q = sys.argv[1], sys.argv[2]
# optionally another clip: width, height and the folder its frames are in
frames_in = 'proj/out/menus'
if len(sys.argv) > 3:
    W, H, frames_in = int(sys.argv[3]), int(sys.argv[4]), sys.argv[5]
src = subprocess.Popen(['ffmpeg', '-v', 'error', '-framerate', '50', '-i', frames_in + '/f%04d.png', '-vf',
    "fps=25,format=rgba,lutrgb=a='round(val/17)*17'", '-f', 'rawvideo', '-pix_fmt', 'rgba', '-'], stdout=subprocess.PIPE)
tmp = tempfile.mkdtemp()
def u24(n): return struct.pack('<I', n)[:3]
def rect(a, b):
    stride = W * 4
    ys = [y for y in range(H) if a[y*stride:(y+1)*stride] != b[y*stride:(y+1)*stride]]
    if not ys: return None
    x0, x1 = W, 0
    for y in ys:
        ra, rb = memoryview(a)[y*stride:(y+1)*stride], memoryview(b)[y*stride:(y+1)*stride]
        lo, hi = 0, W
        while lo < hi:   # first differing pixel
            m = (lo + hi) // 2
            if ra[:(m+1)*4] == rb[:(m+1)*4]: lo = m + 1
            else: hi = m
        x0 = min(x0, lo)
        lo, hi = 0, W - 1
        while lo < hi:   # last differing pixel
            m = (lo + hi + 1) // 2
            if ra[m*4:] != rb[m*4:]: lo = m
            else: hi = m - 1
        x1 = max(x1, lo + 1)
    x0 &= ~1; y0 = ys[0] & ~1
    return x0, y0, x1 - x0, ys[-1] + 1 - y0
frames = []   # [x, y, w, h, ticks, raw bytes of the rectangle]
prev = None
while True:
    cur = src.stdout.read(W*H*4)
    if len(cur) < W*H*4: break
    r = (0, 0, W, H) if prev is None else rect(prev, cur)
    if r is None: frames[-1][4] += 1
    else:
        x, y, w, h = r
        frames.append([x, y, w, h, 1, b''.join(cur[((y+j)*W+x)*4:((y+j)*W+x+w)*4] for j in range(h))])
    prev = cur
from concurrent.futures import ThreadPoolExecutor
def encode(i):
    x, y, w, h, ticks, raw = frames[i]
    f = os.path.join(tmp, f'{i}.webp')
    subprocess.run(['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pix_fmt', 'rgba', '-s', f'{w}x{h}', '-i', '-',
        '-c:v', 'libwebp', '-lossless', '0', '-q:v', q, '-compression_level', '4', f], input=raw, check=True)
    d = open(f, 'rb').read(); os.remove(f)
    data, p = b'', 12
    while p < len(d):
        tag, n = d[p:p+4], struct.unpack('<I', d[p+4:p+8])[0]
        if tag in (b'ALPH', b'VP8 ', b'VP8L'): data += d[p:p+8+n+(n & 1)]
        p += 8 + n + (n & 1)
    body = u24(x//2) + u24(y//2) + u24(w-1) + u24(h-1) + u24(ticks*1000//FPS) + bytes([2]) + data   # 2: don't blend
    return b'ANMF' + struct.pack('<I', len(body)) + body
with ThreadPoolExecutor(os.cpu_count()) as pool: chunks = list(pool.map(encode, range(len(frames))))
def chunk(tag, body): return tag + struct.pack('<I', len(body)) + body + (b'\0' if len(body) & 1 else b'')
payload = b'WEBP' + chunk(b'VP8X', bytes([0x12, 0, 0, 0]) + u24(W-1) + u24(H-1)) + chunk(b'ANIM', bytes(4) + struct.pack('<H', 0)) + b''.join(chunks)
open(out, 'wb').write(b'RIFF' + struct.pack('<I', len(payload)) + payload)
print(len(frames), 'frames,', sum(f[4] for f in frames), 'ticks,', os.path.getsize(out), 'bytes')
