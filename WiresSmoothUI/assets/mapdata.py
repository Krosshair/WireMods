# reads (never writes) a world's header and the character file for the explored map and pins
import gzip, os, re, struct, sys, glob, json
if len(sys.argv) < 3:
    sys.exit('usage: python mapdata.py <character> <world>')
CHARACTER, WORLD = sys.argv[1], sys.argv[2]
OUT = os.path.expandvars(r'%LOCALAPPDATA%\Temp\SmoothUIRender\map')
os.makedirs(OUT, exist_ok=True)
os.chdir(OUT)
base = os.path.expandvars(r'%USERPROFILE%\AppData\LocalLow\IronGate\Valheim')

class R:
    def __init__(s, d): s.d, s.i = d, 0
    def take(s, n): v = s.d[s.i:s.i+n]; s.i += n; return v
    def i32(s): return struct.unpack('<i', s.take(4))[0]
    def i64(s): return struct.unpack('<q', s.take(8))[0]
    def f32(s): return struct.unpack('<f', s.take(4))[0]
    def bool(s): return s.take(1) != b'\0'
    def vec(s): return (s.f32(), s.f32(), s.f32())
    def str(s):
        n = sh = 0
        while True:
            b = s.take(1)[0]; n |= (b & 127) << sh; sh += 7
            if b < 128: break
        return s.take(n).decode('utf-8', 'replace')
    def arr(s): return s.take(s.i32())

fwl = sorted(glob.glob(base + rf'\worlds_local\{WORLD}.fwl*') + glob.glob(base + rf'\worlds_local\{WORLD}*\*.fwl*'))[0]
d = open(fwl, 'rb').read()
w = R(d[4:]); ver = w.i32(); name = w.str(); seedname = w.str(); seed = w.i32(); uid = w.i64()
meta = struct.unpack('<ii', open(base + rf'\worlds_local\{WORLD}\cacheMinimapMeta', 'rb').read())
print('world', name, ver, 'seed matches cache', seed == meta[0], 'uid', uid)

d = open(base + rf'\characters_local\{CHARACTER}.fch', 'rb').read()
p = R(R(d).arr()); v = p.i32()
print('player version', v)
if v >= 46 or v == 44:
    n, sets = p.i32(), p.i32()
    for _ in range(sets):
        p.take(4*n)
        for _ in range(3):
            for _ in range(p.i32()): p.str(); p.f32()
        for _ in range(p.i32()):
            for _ in range(p.i32()): p.str(); p.f32()
        for _ in range(5):
            for _ in range(p.i32()): p.str(); p.f32()
else:
    p.take(4 * p.i32())
p.bool()
worlds = {}
for _ in range(p.i32()):
    k = p.i64(); e = {}
    p.bool(); e['spawn'] = p.vec(); p.bool(); e['logout'] = p.vec(); p.bool(); e['death'] = p.vec(); e['home'] = p.vec()
    e['map'] = p.arr() if p.bool() else None
    worlds[k] = e
print('worlds in character', len(worlds), 'has this one', uid in worlds)
for k, e in worlds.items():
    print(k == uid, [round(x) for x in e['logout']], len(e['map'] or b''))
if uid in worlds:
    e = worlds[uid]
    m = R(e['map']); mv = m.i32()
    m = R(gzip.decompress(m.arr()))
    size = m.i32(); cells = size*size
    mine = m.take(cells); others = m.take(cells)
    pins = []
    for _ in range(m.i32()):
        nm = m.str(); pos = m.vec(); t = m.i32(); checked = m.bool(); owner = m.i64(); m.str()
        pins.append((pos[0], pos[2], t, int(checked), int(owner != 0)))
    fog = bytearray(b'\xff') * (cells * 4)
    fog[0::4] = bytes(0 if a else 255 for a in mine)
    fog[1::4] = bytes(0 if b else 255 for b in others)
    open('Fog.bin', 'wb').write(fog)
    json.dump({'size': size, 'logout': e['logout'], 'home': e['home'], 'spawn': e['spawn'], 'pins': pins}, open('map.json', 'w'))
    print('map', size, 'explored cells', sum(1 for a, b in zip(mine, others) if a or b), 'pins', len(pins))
for n in ('Biome', 'Height', 'Mask'):
    open(n + '.bin', 'wb').write(gzip.decompress(open(base + rf'\worlds_local\{WORLD}\cacheMinimap' + n, 'rb').read()))

# which picture each pin type and the pin itself use, as paths in the render project
idx = dict(l.rstrip('\n').split('\t') for l in open('../guids.tsv', encoding='utf-8'))
E = 'D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets'
pre = open(E + '/UI/prefabs/IngameGui/IngameGui_HUD_Minimap.prefab', encoding='utf-8').read()
def rel(g): return 'Assets/V/' + os.path.relpath(idx[g], E).replace('\\', '/')
icons = pre[pre.index('m_icons:'):pre.index('m_locationIcons:')]
pairs = [f'{t}\t{rel(g)}' for t, g in re.findall(r'm_name: (\d+)\s+m_icon: \{fileID: \d+, guid: (\w{32})', icons)]
pairs.append('pin\t' + rel(re.search(r'm_pinPrefab: \{fileID: \d+, guid: (\w{32})', pre).group(1)))
open('icons.txt', 'w').write('\n'.join(pairs))
open('pins.txt', 'w').write('\n'.join(f'{x}\t{z}\t{t}\t{c}\t{o}' for x, z, t, c, o in pins))
open('spot.txt', 'w').write(f"{e['logout'][0]}\t{e['logout'][2]}")
