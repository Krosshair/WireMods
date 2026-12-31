# Builds a scratch Unity project holding Valheim's own UI prefabs and everything they draw with.
import os, re, shutil, sys

E = 'D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets'
P = os.path.expandvars(r'%LOCALAPPDATA%\Temp\SmoothUIRender\proj')
HERE = os.path.dirname(os.path.abspath(__file__))
os.makedirs(P, exist_ok=True)

# every asset's guid in the export, listed once
TSV = os.path.join(os.path.dirname(P), 'guids.tsv')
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

def copy(f):
    rel = os.path.relpath(f, E)
    to = os.path.join(P, 'Assets', 'V', rel)
    os.makedirs(os.path.dirname(to), exist_ok=True)
    shutil.copy(f, to)
    shutil.copy(f + '.meta', to + '.meta')

UI = E + '/UI/prefabs/IngameGui/'
todo = [UI + n for n in ('IngameGui_Inventory.prefab', 'InventoryElement.prefab', 'IngameGui_Store_Screen.prefab',
                         'IngameGui_HUD.prefab', 'HotKeyElement.prefab', 'IngameGui_HUD_Minimap.prefab', 'drag_item.prefab')]
# the cursor picture
os.makedirs(P + '/Assets', exist_ok=True)
shutil.copy(E + '/UI/textures/cursor.png', P + '/Assets/cursor.png')
# icons of the items shown in the pictures
ICONS = E + '/Editor/GameElements/Items/_icons/'
WANTED = ('SwordIron SwordBlackmetal shield_banded1 bow arrow_iron torch hammer axe_flint pickaxe_iron knife_copper '
          'HelmetIron ArmorIronChest ArmorIronLegs CapeWolf wood iron flint resin deerhide coins honey Bread Sausages '
          'mushroom mushroomyellow cloudberry blueberries carrot amber ruby TrophyDeer MeadBaseHealthMinor hoe club '
          'BeltStrength FishingBait HelmetDverger HelmetYule fishingrod thunderstone ymirremains').split()
todo += [ICONS + n + '.asset' for n in WANTED if os.path.exists(ICONS + n + '.asset')]
missing = [n for n in WANTED if not os.path.exists(ICONS + n + '.asset')]
print('missing icons', missing)
todo += [E + '/Resources/' + n for n in ('TMP Settings.asset', 'LineBreaking Following Characters.txt', 'LineBreaking Leading Characters.txt')]
todo += [E + '/Editor/GameElements/StatusEffects/icons/' + n + '.asset' for n in ('rested', 'Shelter', 'Wet')]
todo += [E + '/UI/map/minimap.mat']
seen = set()
while todo:
    f = todo.pop()
    if f in seen or not os.path.exists(f):
        continue
    seen.add(f)
    ext = os.path.splitext(f)[1].lower()
    if ext in ('.cs', '.wav', '.mp3', '.ogg', '.fbx', '.shader'):
        continue
    if ext == '.dll':
        if os.path.basename(f) in ('UnityEngine.UI.dll', 'Unity.TextMeshPro.dll'):
            copy(f)
        continue
    if '/Audio/' in f or '/Effects/' in f:
        continue
    copy(f)
    if ext in ('.prefab', '.asset', '.mat', '.controller', '.anim'):
        text = open(f, encoding='utf-8', errors='ignore').read()
        todo += [idx[g] for g in set(re.findall(r'guid: (\w{32})', text)) if g in idx]

os.makedirs(P + '/Packages', exist_ok=True)
os.makedirs(P + '/Assets/Editor', exist_ok=True)
modules = ('animation', 'assetbundle', 'imageconversion', 'ui', 'uielements', 'physics2d', 'particlesystem', 'audio', 'imgui', 'jsonserialize')
open(P + '/Packages/manifest.json', 'w').write('{"dependencies":{%s}}' % ','.join(f'"com.unity.modules.{m}":"1.0.0"' for m in modules))
# the render code kept next to this script, and the fonts the game's text is drawn with
shutil.copytree(HERE + '/unity', P + '/Assets', dirs_exist_ok=True)
shutil.copytree(HERE + '/ProjectSettings', P + '/ProjectSettings', dirs_exist_ok=True)
os.makedirs(P + '/Assets/Fonts', exist_ok=True)
for f, name in (('Averia_Sans_Libre/AveriaSansLibre-Regular.ttf', 'Valheim-AveriaSansLibre.ttf'),
                ('Averia_Serif_Libre/AveriaSerifLibre-Regular.ttf', 'Valheim-AveriaSerifLibre.ttf'),
                ('Norse/Norsebold.otf', 'Valheim-Norsebold.otf')):
    shutil.copy(E + '/Resources/fonts/' + f.lower().split('/')[0] + '/' + f.split('/')[1], P + '/Assets/Fonts/' + name)
size = sum(os.path.getsize(os.path.join(r, f)) for r, _, fs in os.walk(P + '/Assets') for f in fs)
print(len(seen), 'assets followed,', size // 1_000_000, 'MB')
