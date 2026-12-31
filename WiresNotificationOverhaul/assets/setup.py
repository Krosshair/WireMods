# Builds a scratch Unity project with the game's font, the icons the clip shows and its English strings.
# Stage.cs, Pad.cs and the sprite paddings are shared with Smooth UI's render.
import csv, glob, io, os, re, shutil

E = 'D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets'
HERE = os.path.dirname(os.path.abspath(__file__))
SHARED = os.path.join(HERE, '../../WiresSmoothUI/assets')
R = os.path.expandvars(r'%LOCALAPPDATA%\Temp\NotificationRender')
P = R + '/proj'
os.makedirs(P + '/Assets/Editor', exist_ok=True)

# every asset's guid in the export, listed once
TSV = R + '/guids.tsv'
if not os.path.exists(TSV):
    with open(TSV, 'w', encoding='utf-8') as out:
        for r, _, fs in os.walk(E):
            for f in fs:
                if f.endswith('.meta'):
                    g = re.search(r'guid: (\w{32})', open(os.path.join(r, f), encoding='utf-8', errors='ignore').read())
                    if g:
                        out.write(g.group(1) + '\t' + os.path.join(r, f[:-5]) + '\n')
idx = {}
for line in open(TSV, encoding='utf-8'):
    g, f = line.rstrip('\n').split('\t')
    idx[g] = f.replace('\\', '/')

ITEMS = 'mushroom coal copper copperore wood resin roundlog QueensJam meat_cooked bronze SwordBronze axe_bronze MaceBronze AtgeirBronze SpearBronze pickaxe_bronze shield_bronzebuckler HelmetBronze ArmorBronzeChest ArmorBronzeLegs cultivator_bronze bronzenails stone TrophyGreydwarf greydwarf_eye potion_health_minor'
todo = [f'{E}/Editor/GameElements/Items/_icons/{n}.asset' for n in ITEMS.split()]
todo += [f'{E}/Editor/GameElements/Pieces/icons/{n}.asset' for n in ('wood_wall', 'wood_door', 'wood_floor')]
todo += [E + '/Editor/GameElements/Skills/icons/skill_woodcutting.asset', E + '/Editor/GameElements/StatusEffects/icons/resting.asset', E + '/Editor/GameElements/Skills/icons/skill_block.asset']
# the message font as the game has it: its own spacing, bold weight and line heights
FONT = '/Resources/fonts & materials/valheim_fonts/Valheim-AveriaSerifLibre.asset'
todo.append(E + FONT)
todo += [E + '/Plugins/UnityEngine.UI.dll', E + '/Plugins/Unity.TextMeshPro.dll']
todo += [E + '/Resources/' + n for n in ('TMP Settings.asset', 'LineBreaking Following Characters.txt', 'LineBreaking Leading Characters.txt')]
seen = set()
while todo:
    f = todo.pop()
    ext = os.path.splitext(f)[1].lower()
    if f in seen or ext in ('.cs', '.shader'):
        continue
    if not os.path.exists(f):
        print('missing', f)
        continue
    seen.add(f)
    to = P + '/Assets/V/' + os.path.relpath(f, E)
    os.makedirs(os.path.dirname(to), exist_ok=True)
    shutil.copy(f, to)
    shutil.copy(f + '.meta', to + '.meta')
    if ext in ('.asset', '.mat'):
        text = open(f, encoding='utf-8', errors='ignore').read()
        todo += [idx[g] for g in set(re.findall(r'guid: (\w{32})', text)) if g in idx]

loc = {}
for f in glob.glob(E + '/**/localization*', recursive=True):
    if not f.endswith(('.csv', '.txt')):
        continue
    t = list(csv.reader(io.StringIO(open(f, encoding='utf-8-sig', errors='ignore').read())))
    en = t[0].index('English') if t and 'English' in t[0] else 1
    for r in t[1:]:
        if len(r) > en and r[0].split('_')[0] in ('item', 'inventory', 'msg', 'se', 'skill', 'piece'):
            loc.setdefault('$' + r[0], r[en].replace('\n', ' ').replace('\t', ' '))
open(P + '/Assets/loc.tsv', 'w', encoding='utf-8').write('\n'.join(k + '\t' + v for k, v in loc.items()))

os.makedirs(P + '/Packages', exist_ok=True)
modules = ('animation', 'assetbundle', 'imageconversion', 'ui', 'uielements', 'physics2d', 'particlesystem', 'audio', 'imgui', 'jsonserialize')
open(P + '/Packages/manifest.json', 'w').write('{"dependencies":{%s}}' % ','.join(f'"com.unity.modules.{m}":"1.0.0"' for m in modules))
shutil.copytree(SHARED + '/ProjectSettings', P + '/ProjectSettings', dirs_exist_ok=True)
shutil.copytree(SHARED + '/unity/Resources', P + '/Assets/Resources', dirs_exist_ok=True)
for n in ('Editor/Stage.cs', 'Pad.cs', 'paddings.txt'):
    shutil.copy(f'{SHARED}/unity/{n}', f'{P}/Assets/{n}')
os.makedirs(P + '/Assets/Fonts', exist_ok=True)
for f, name in (('Averia_Sans_Libre/AveriaSansLibre-Regular.ttf', 'Valheim-AveriaSansLibre.ttf'),
                ('Averia_Serif_Libre/AveriaSerifLibre-Regular.ttf', 'Valheim-AveriaSerifLibre.ttf'),
                ('Norse/Norsebold.otf', 'Valheim-Norsebold.otf')):
    shutil.copy(E + '/Resources/fonts/' + f.lower().split('/')[0] + '/' + f.split('/')[1], P + '/Assets/Fonts/' + name)
print(len(seen), 'assets,', len(loc), 'strings')
