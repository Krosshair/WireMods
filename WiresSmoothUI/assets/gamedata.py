# writes proj/Assets/gamedata.tsv from the exported game data; run from the export's Assets folder
import os,re,glob,csv,io
loc={}
for f in glob.glob('**/localization*.csv',recursive=True)+glob.glob('**/localization*.txt',recursive=True):
    rows=list(csv.reader(io.StringIO(open(f,encoding='utf-8-sig',errors='ignore').read())))
    if not rows: continue
    en=rows[0].index('English') if 'English' in rows[0] else 1
    for r in rows[1:]:
        if len(r)>en: loc.setdefault(r[0],r[en])
L=lambda t: loc.get((t or '').lstrip('$'),t or '')
pre={os.path.basename(p)[:-7]:p for p in sorted(glob.glob('**/*.prefab',recursive=True),key=lambda p:'Items' not in p)[::-1]}
icons={}
for m in glob.glob('Editor/GameElements/Items/_icons/*.asset.meta'):
    icons[re.search(r'guid: (\w+)',open(m).read()).group(1)]=os.path.basename(m)[:-11]
byguid={re.search(r'guid: (\w+)',open(p+'.meta').read()).group(1):n for n,p in pre.items()}
def item(n):
    a=open(pre[n],encoding='utf-8').read()
    g=lambda k,d='0':(re.search(r'\n\s+'+k+r': ([-\d.]+)',a) or [0,d])[1]
    def block(k):
        m=re.search(r'\n\s+'+k+r':((?:\n\s{6,}\w+: [-\d.]+)+)',a)
        return dict(re.findall(r'(\w+): ([-\d.]+)',m.group(1))) if m else {}
    s=lambda k:(re.search(r'\n\s+'+k+r': "?(\$\w+)',a) or [0,''])[1]
    ic=re.search(r'm_icons:\s*\n\s*- \{fileID: -?\d+, guid: (\w+)',a)
    d=block('m_damages')
    f=['item',n,s('m_name'),L(s('m_name')),icons.get(ic.group(1),'') if ic else '',g('m_maxStackSize','1'),g('m_weight'),g('m_maxQuality','1'),
       L(s('m_description')).replace('\n',' ').replace('\t',' '),g('m_maxDurability'),g('m_durabilityPerLevel'),d.get('m_slash','0'),d.get('m_blunt','0'),d.get('m_pierce','0'),
       g('m_armor'),g('m_armorPerLevel'),g('m_blockPower'),g('m_attackForce'),g('m_backstabBonus'),g('m_food'),g('m_foodStamina'),g('m_foodBurnTime'),g('m_movementModifier')]
    return '\t'.join(f)
forge='SwordIron SwordBronze MaceIron MaceBronze AxeIron AxeBronze AtgeirIron AtgeirBronze Battleaxe SledgeIron BowHuntsman ArrowIron ArrowBronze ShieldBanded ShieldIronBuckler ShieldIronTower ShieldBronzeBuckler HelmetIron HelmetBronze ArmorIronChest ArmorIronLegs ArmorBronzeChest ArmorBronzeLegs PickaxeIron PickaxeBronze SpearElderbark SpearBronze IronNails BronzeNails KnifeCopper KnifeButcher Cultivator Bronze Bronze5'.split()
lines=[]; need=set('Hammer Torch Sausages BlackSoup TurnipStew MeadHealthMedium Wood Resin LeatherScraps Coins Bloodbag Entrails Amber Guck Turnip ElderBark WitheredBone SurtlingCore IronScrap Ruby CapeTrollHide BeltStrength Flint FineWood'.split())
for r in forge:
    f=glob.glob(f'**/Recipe_{r}.asset',recursive=True)
    if not f: print('no recipe',r); continue
    a=open(f[0]).read()
    it=byguid[re.search(r'm_item: \{[^}]*guid: (\w+)',a).group(1)]
    amt=re.search(r'\n  m_amount: (\d+)',a).group(1); lv=re.search(r'm_minStationLevel: (\d+)',a).group(1)
    res=[(byguid.get(g),am,pl) for g,am,pl in re.findall(r'm_resItem: \{[^}]*guid: (\w+)[^}]*\}[\s\S]*?m_amount: (\d+)[\s\S]*?m_amountPerLevel: (\d+)',a)]
    res=[x for x in res if x[0] and not x[0].startswith('Upgrader')]
    need.add(it); need.update(x[0] for x in res)
    lines.append('\t'.join(['recipe',it,amt,lv,';'.join(','.join(x) for x in res)]))
items=[item(n) for n in sorted(need) if n in pre]
print('missing',[n for n in need if n not in pre])
out=os.environ['LOCALAPPDATA']+'/Temp/SmoothUIRender/proj/Assets/gamedata.tsv'
for t in ('$se_eikthyr_start','$se_wet_start','$inventory_splitstack','$inventory_takeall','$inventory_stackall','$hud_equipping','$inventory_upgrade','$inventory_upgradebutton','$inventory_craftbutton','$piece_forge','$hud_ready'):
    lines.append('text\t'+t+'\t'+L(t))
open(out,'w',encoding='utf-8').write('\n'.join(items+lines))
for l in lines[-11:]: print(l)
for n in 'SwordIron HelmetIron BlackSoup TurnipStew Sausages'.split(): print(item(n).split('\t')[1:])

# achievements and skills, and every sprite the panels need, copied in by guid
import shutil, sys
E=os.getcwd().replace('\\','/'); W=os.environ['LOCALAPPDATA']+'/Temp/SmoothUIRender'
idx=dict(l.split('\t')[:2] for l in open(W+'/guids.tsv',encoding='utf-8').read().split('\n') if '\t' in l)
idx={k:v.replace('\\','/') for k,v in idx.items()}
def copy(f):
    to=W+'/proj/Assets/V/'+os.path.relpath(f,E).replace('\\','/')
    os.makedirs(os.path.dirname(to),exist_ok=True); shutil.copy(f,to); shutil.copy(f+'.meta',to+'.meta')
def grab(guid):
    f=idx[guid]; copy(f)
    for g in re.findall(r'guid: (\w{32})',open(f,encoding='utf-8',errors='ignore').read()):
        if g in idx and idx[g].lower().endswith(('.png','.tga','.asset')) and g!=guid: copy(idx[g])
    return os.path.relpath(f,E).replace('\\','/')
unlocked=set(open(sys.argv[1]).read().split()) if len(sys.argv)>1 else set()
extra=[]
for f in glob.glob('Scripts/gui/Achievements/AchievementItems/*.asset'):
    a=open(f,encoding='utf-8').read(); v=lambda k:re.search(r'\n  '+k+r': (.*)',a).group(1)
    sp={k:grab(re.search(k+r': \{[^}]*guid: (\w+)',a).group(1)) for k in ('m_icon','m_iconLocked')}
    i=v('m_id')
    extra.append('\t'.join(['ach',i,os.path.basename(sp['m_iconLocked'])[:2],sp['m_icon'],sp['m_iconLocked'],L(v('m_name')),L(v('m_description')),v('m_isSecret'),'1' if i in unlocked else '0']))
extra.append('text\t$inventory_achievement_secret\t'+L('$inventory_achievement_secret'))
extra.append('text\t$inventory_achievement_secret_description\t'+L('$inventory_achievement_secret_description'))
a=open('Characters/Player/Player.prefab',encoding='utf-8').read()
kinds={1:'swords',2:'knives',3:'clubs',4:'polearms',5:'spears',6:'blocking',7:'axes',8:'bows',11:'unarmed',12:'pickaxes',13:'woodcutting',100:'jump',101:'sneak',102:'run',103:'swim',104:'fishing',105:'cooking',106:'farming',107:'crafting',108:'dodge'}
for num,guid,desc in re.findall(r'- m_skill: (\d+)\s+m_icon: \{[^}]*guid: (\w+)[^}]*\}\s+m_description: (\$\w+)',a):
    k=kinds.get(int(num))
    if k: extra.append('\t'.join(['skill',k,L('$skill_'+k),grab(guid),L(desc)]))
extra.append('text\tforgeicon\t'+grab(re.search(r'guid: (\w+)',open('Editor/GameElements/Pieces/icons/forge.asset.meta').read()).group(1)))
open(out,'a',encoding='utf-8').write('\n'+'\n'.join(x.replace('\n',' ') for x in extra))
print('ach',sum(x.startswith('ach') for x in extra),'unlocked',sum(x.startswith('ach') and x.endswith('\t1') for x in extra),'skills',sum(x.startswith('skill') for x in extra))
print([x.split('\t')[1] for x in extra if x.startswith('skill')])
print(unlocked-{x.split('\t')[1] for x in extra})
for x in items: grab_name=x.split('\t')[4]; grab(re.search(r'guid: (\w+)',open('Editor/GameElements/Items/_icons/'+grab_name+'.asset.meta').read()).group(1)) if grab_name else None
# achievements in the game's own list order
order=[]
for f in glob.glob('Scripts/gui/Achievements/**/*.asset',recursive=True):
    a=open(f,encoding='utf-8').read()
    if '\n  m_achievements:' in a:
        for g in re.findall(r'guid: (\w{32})',a.split('\n  m_achievements:')[1]):
            n=os.path.basename(idx.get(g,''))[:-6]; order.append(n)
L2=open(out,encoding='utf-8').read().split('\n')
ach=sorted([l for l in L2 if l.startswith('ach\t')],key=lambda l:order.index(l.split('\t')[1]) if l.split('\t')[1] in order else 999)
open(out,'w',encoding='utf-8').write('\n'.join([l for l in L2 if not l.startswith('ach\t')]+ach))
print('ordered',len(order),[l.split('\t')[1] for l in ach[:6]])
