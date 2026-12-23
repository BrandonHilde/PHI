# rows.py N SEED: lines made from every row of the table; which are refused, and the words of the others
import sys,random,re,subprocess,collections,os,struct
R=__import__('os').path.abspath(__file__).rsplit('/tools/',1)[0]; S=R+'/build/port/arm/'; __import__('os').makedirs(S,exist_ok=True)
sys.argv,rest=sys.argv[:3],sys.argv[3:]; n,seed=int(sys.argv[1]),int(sys.argv[2]); random.seed(seed)
def run(*a): return subprocess.run(a,capture_output=True,text=True)
def words(o):
    h=open(o,'rb').read(); p=32
    for _ in range(struct.unpack_from('<I',h,16)[0]):
        c,z=struct.unpack_from('<II',h,p)
        if c==0x19:
            q=p+72; size=struct.unpack_from('<Q',h,q+40)[0]; off=struct.unpack_from('<I',h,q+48)[0]; return struct.unpack_from('<%dI'%(size//4),h,off)
        p+=z
rows=re.findall(r"^\t\t'(.*)'",open(R+'/Compiler/phi/assemble/table.phi').read(),re.M)
sysn=re.findall(r'([a-z0-9_]+)=',open(R+'/Compiler/phi/assemble/system.phi').read())
A=['.8b','.16b','.4h','.8h','.2s','.4s','.1d','.2d']; r=random.choice
def reg(p): return p+str(random.randrange(31))
def num(): return r(['#%d'%r([0,1,2,3,4,7,8,12,15,16,17,24,31,32,33,48,63,64,65,90,180,255,256,270,4095,4096,65535,65536]),'#%d'%random.getrandbits(random.randrange(1,34)),'#-%d'%random.randrange(1,300)])
def cand(w,at,sh):
    q=lambda:'v%d'%random.randrange(32)
    if w=='w': return r([reg('w'),'wzr'])
    if w=='x': return r([reg('x'),'xzr'])
    if w=='ws': return r([reg('w'),'wsp'])
    if w=='xs': return r([reg('x'),'sp'])
    if w in('r','rs','rr'):
        k=sh.setdefault('r',r('wx')); return r([reg(k),reg(k),reg(k),('wzr' if k=='w' else 'xzr') if w!='rs' else ('wsp' if k=='w' else 'sp')])
    if w in('b','h','s','d','q'): return reg(w)
    if w in('f','g'): return reg(sh.setdefault('f',r('hsd')))
    if w.startswith('z'):
        k=sh.setdefault('z',r('bhsd')); return reg(k if w in('z','zhs','znar','zsnar','ze','zs','zf','zone','zd') else {'b':'h','h':'s','s':'d','d':'d'}[k]) if w!='zero' else r(['#0','#0.0'])
    if w.startswith('.'): return q()+w
    if w in('all','int','byt','bh','hs','fp','fpc','word','wh','each','fpf','same','twin'): return q()+sh.setdefault('v',r(A))
    if w in('nar','narrow','fnar'): return q()+sh.setdefault('n',r(A[:6]))
    if w in('wide','wides','widehs','fwide'): return q()+{'.8b':'.8h','.16b':'.8h','.4h':'.4s','.8h':'.4s','.2s':'.2d','.4s':'.2d'}[sh.setdefault('n',r(A[:6]))]
    if w in('long','longs'): return q()+sh.setdefault('v',r(A))
    if w=='across': return q()+r(A)
    if w in('el','elh','els','cel','from','fromword','lane','other','high','half','four'): return 'v%d'%random.randrange(32)+r(['.b','.h','.s','.d'] if w!='four' else ['.4b'])+'[%d]'%random.randrange(r([2,4,8,16]))
    if w=='general': return reg(r('wx'))
    if w in('table','vectors','lanes','spread'):
        n=int(at) if w!='table' and at else random.randrange(1,5); v=random.randrange(32); t=r(A) if w!='lanes' else r(['.b','.h','.s','.d'])
        if w=='table': t='.16b'
        return '{ '+', '.join('v%d%s'%((v+i)%32,t) for i in range(n))+' }'+('[%d]'%random.randrange(r([2,4,8,16])) if w=='lanes' else '')
    if w in('cond','ncond'): return r('eq ne hs lo mi pl vs vc hi ls ge lt gt le al nv cs cc'.split())
    if w.startswith('lab') or w=='adr': return '#%d'%(4*random.randrange(-3000,3000))
    if w=='adrp': return '#%d'%(4096*random.randrange(-3000,3000))
    if w in('shift','shiftr','hw'): return r(['lsl','lsr','asr','ror'] if w!='hw' else ['lsl'])+' #%d'%r([0,1,2,12,16,31,32,48,63])
    if w=='more': return reg(r('wx'))
    if w=='extend': return r(['uxtb','uxth','uxtw','uxtx','sxtb','sxth','sxtw','sxtx','lsl'])+r(['',' #%d'%random.randrange(6)])
    if w in('fimm','vfimm'): return r(['#1.0','#0.5','#-2.0','#31.0','#0.125','#3.0','#7','#0.1','#1.9375'])
    if w=='vmove': return r(['lsl #0','lsl #8','lsl #16','lsl #24','msl #8','msl #16'])
    if w=='mask': return r(['#0xff00ff00ff00ff00','#0','#0xffffffffffffffff','#0xff','#0x1'])
    if w=='turn': return '#%d'%r([0,90,180,270,45])
    if w=='turned': return '#%d'%r([0,90,180,270])
    if w=='target': return r(['c','j','jc','x'])
    if w=='barrier': return r('sy st ld ish ishst ishld nsh nshst nshld osh oshst oshld'.split()+['#%d'%random.randrange(17)])
    if w=='flags': return r('spsel daifset daifclr pan uao dit ssbs tco'.split())
    if w=='system': return r(sysn)
    if w=='operation': return r([n.split('_',1)[1] for n in sysn if n.split('_')[0]==['dc','ic','at','tlbi','cfp','cpp','dvp'][int(at)] and '_' in n] or ['x'])
    if w=='cn': return 'c%d'%random.randrange(17)
    if w=='prefetch': return r(['pldl1keep','pstl3strm','plil2keep','#%d'%random.randrange(33)])
    if w=='range': return r(['pldkeep','pststrm','#%d'%random.randrange(65)])
    b=r([reg('x'),'sp'])
    if w in('mem','whole'): return r(['[%s]'%b,'[%s, #%d]'%(b,r([0,1,2,4,8,16,255,256,-1,-256,-257,4095,8190,32760,65520])),'[%s, #%d]!'%(b,r([0,8,16,-16,255,256])),'[%s], #%d'%(b,r([0,8,-16,255,256])),'[%s, %s]'%(b,reg('x')),'[%s, %s, lsl #%d]'%(b,reg('x'),random.randrange(5)),'[%s, %s, %s%s]'%(b,reg(r('wx')),r(['uxtw','sxtw','sxtx','uxtx']),r(['',' #%d'%random.randrange(5)]))])
    if w in('pair','pairn'): return r(['[%s]'%b]+[f%(b,r([0,4,8,16,-16,252,256,504,512,-512,-520,1008,1024,-1024])) for f in('[%s, #%d]','[%s, #%d]!','[%s], #%d')])
    if w=='base': return r(['[%s]'%b,'[%s]'%b,'[%s, #0]'%b,'[%s, #8]'%b])
    if w=='un': return '[%s, #%d]'%(b,random.randrange(-260,260))
    if w=='checked': return r(['[%s, #%d]','[%s, #%d]!'])%(b,8*random.randrange(-520,520))
    if w=='vmem': return r(['[%s]'%b,'[%s], %s'%(b,reg('x')),'[%s], #%d'%(b,r([1,2,3,4,6,8,12,16,24,32,48,64]))])
    if w=='wnext' or w=='xnext': return 'NEXT'
    if w=='vnone': return None
    return num()
L=[]; un=set()
for rw in rows:
    ns,ops,code=(rw.split(' : ') if rw.count(' : ')==2 else [rw.split(':')[0].strip(),'',rw.split(':')[2]])
    names=[]
    for x in ns.split():
        x=x.split('*')[0]; names+=[x.replace('~',y) for y in('','a','l','al')] if '~' in x else [x]
    for x in names:
        for _ in range(max(1,n//2400)):
            sh={}; out=[]
            for o in ops.split():
                m=re.match(r'^([a-z.0-9]+?)(?:@(\d+))?(\?)?$',o); 
                if m[3] and random.random()<.4: break
                c=cand(m[1] if not re.match(r'^u\d+$',m[1]) else 'n',m[2],sh)
                if c=='NEXT':
                    k=re.match(r'([wx])(\d+)',out[-1]); c=k[1]+str(int(k[2])+1) if k else 'x1'
                if c is not None: out.append(c)
            L.append(x+(' '+', '.join(out) if out else ''))
n=len(L)
T=S+'rows%d'%seed
open(T+'.s','w').write('\n'.join(L)+'\n')
r=run('clang','-arch','arm64','-c','-ferror-limit=0',T+'.s','-o',T+'.o')
bad={int(m) for m in re.findall(r'\.s:(\d+):\d+: error',r.stderr)}
ok=[l for i,l in enumerate(L,1) if i not in bad]; open(T+'k.s','w').write('\n'.join(ok)+'\n')
r=run('clang','-arch','arm64','-c','-ferror-limit=0',T+'k.s','-o',T+'k.o')
if r.returncode: print(r.stderr[:500])
want=iter(words(T+'k.o'))
run(R+'/build/port/armasm/armasm','--words',T+'.s'); got=open(T+'.s.words').read().split('\n')
over,under,other=[collections.defaultdict(list) for _ in range(3)]
for i,l in enumerate(L,1):
    g=got[i-1]; e='error' in g; k=l.split()[0] if l.split() else ''
    if i in bad:
        if not e: over[k].append((l,g))
    else:
        w='%08X'%next(want)
        if e: under[k].append((l,w))
        elif g.upper()!=w: other[k].append((l,w,g))
print(n,'lines, clang refuses',len(bad),'| phi takes what clang refuses',sum(map(len,over.values())),'| refuses what clang takes',sum(map(len,under.values())),'| other words',sum(map(len,other.values())))
sh=int(os.environ.get('SHOW','25'))
for n_,d in (('OVER',over),('UNDER',under),('OTHER',other)):
    for k,v in sorted(d.items(),key=lambda x:-len(x[1]))[:sh]: print(n_,len(v),v[0])
