# every value of each used item's m_shared, and the game's English strings, for the tooltips
import os,re,csv,io,glob
A='D:/WireMods/ValheimSOURCE/ValheimProject/ExportedProject/Assets'
W=os.environ['LOCALAPPDATA'].replace('\\','/')+'/Temp/SmoothUIRender/proj/Assets'
rows=[l.split('\t') for l in open(W+'/gamedata.tsv',encoding='utf-8').read().split('\n')]
items=[r[1] for r in rows if r[0]=='item']
recipes={r[1] for r in rows if r[0]=='recipe'}
pre={}; rec=set()
for r,_,fs in os.walk(A):
    for f in fs:
        n,e=os.path.splitext(f)
        if e=='.prefab' and n in items and 'm_itemData:' in open(os.path.join(r,f),encoding='utf-8',errors='ignore').read(): pre[n]=os.path.join(r,f)
        if e=='.asset' and n.startswith('Recipe_'):
            t=open(os.path.join(r,f),encoding='utf-8',errors='ignore').read()
            m=re.search(r'm_item: \{[^}]*guid: (\w+)',t)
            if m: rec.add((m.group(1),re.search(r'm_minStationLevel: (\d+)',t).group(1),re.search(r'm_enabled: (\d)\s*\n\s*m_item|m_enabled: (\d)',t) is not None))
out=[]
for n in items:
    if n not in pre: print('no prefab',n); continue
    a=open(pre[n],encoding='utf-8').read(); guid=re.search(r'guid: (\w+)',open(pre[n]+'.meta').read()).group(1)
    s=a[a.find('  m_itemData:'):]; s=s[s.find('m_shared:'):]
    if not re.search(r'\n +m_name:',s): print('unreadable',n,pre[n],a.count('m_itemData:'),a[:200]); continue
    ind=len(re.search(r'\n( +)m_name:',s).group(1))
    for k,v in re.findall(r'\n {%d}(m_\w+): ?(.*)'%ind,s): out.append(f'{n}\t{k}\t{v.strip()}')
    for block,pre_ in (('m_damages','dmg'),('m_damagesPerLevel','per')):
        m=re.search(r'\n\s+'+block+r':((?:\n\s{%d,}m_\w+: [-\d.]+)+)'%(ind+2),s)
        if m:
            for k,v in re.findall(r'm_(\w+): ([-\d.]+)',m.group(1)): out.append(f'{n}\t{pre_}.{k}\t{v}')
    for k in ('m_attackStamina','m_drawStaminaDrain','m_attackEitr','m_attackHealth'):
        m=re.search(r'\n\s+m_attack:\n(?:.*\n)*?\s+'+k+r': ([-\d.]+)',s)
        out.append(f'{n}\tattack.{k}\t{m.group(1) if m else 0}')
    lv=[l for g,l,_ in rec if g==guid]
    if lv: out.append(f'{n}\trecipe.level\t{lv[0]}')
open(W+'/fields.tsv','w',encoding='utf-8').write('\n'.join(out))
loc=[]
for f in glob.glob(A+'/**/localization*',recursive=True):
    if not f.endswith(('.csv','.txt')): continue
    t=list(csv.reader(io.StringIO(open(f,encoding='utf-8-sig',errors='ignore').read())))
    en=t[0].index('English') if t and 'English' in t[0] else 1
    for r in t[1:]:
        if len(r)>en and r[0].split('_')[0] in ('item','inventory','hud','msg','se','skill','piece','settings'): loc.append('$'+r[0]+'\t'+r[en].replace('\n','\\n').replace('\t',' '))
open(W+'/loc.tsv','w',encoding='utf-8').write('\n'.join(loc))
print(len(out),'fields',len(loc),'strings')
for n in ('SwordIron','BlackSoup','Cultivator','MaceIron','TurnipStew','Sausages','ArrowIron','Bloodbag','CapeTrollHide','Resin','Torch'):
    d=dict(l.split('\t')[1:] for l in out if l.startswith(n+'\t'))
    print(n,{k:d.get(k) for k in ('m_itemType','m_teleportable','m_value','m_maxStackSize','m_consumeStatusEffect','m_setStatusEffect','m_food','m_foodRegen','m_foodBurnTime','m_movementModifier','recipe.level')})
