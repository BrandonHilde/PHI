# bent.py N SEED FILE…: lines of FILEs (tNc.s) changed at one or two places; which are refused, and the words of the others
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
by=collections.defaultdict(list)
for f in rest:
    for l in open(f): by[re.sub(r'\d+','',l.strip())].append(l.strip())
keys=sorted(by)
NUM=[0,1,2,3,4,7,8,12,15,16,17,24,31,32,33,48,63,64,65,90,127,128,180,255,256,257,270,504,512,1008,4095,4096,4097,8191,32760,65535,65536,0xff0000,0xffffffff,-1,-2,-8,-16,-64,-128,-256,-257,-512,-1024,-4096]
def bend(l):
    for _ in range(random.choice([1,1,1,2])):
        t=re.split(r'(\b[wxbhsdqv]\d+\b|\b(?:sp|wsp|xzr|wzr)\b|#-?(?:0x)?[0-9a-f]+|\.\d*[bhsdq]\b|\[\d+\]|\b(?:lsl|lsr|asr|ror|uxtw|sxtw|uxtx|sxtx|uxtb|sxth|msl)\b|[!,\]])',l)
        k=random.choice([i for i in range(1,len(t),2)] or [0]); x=t[k]
        if re.match(r'^[wxbhsdqv]\d+$',x):
            x=random.choice([random.choice('wxbhsdqv')+x[1:], x[0]+str(random.randrange(33)), 'sp','xzr','wzr','wsp'])
        elif x in('sp','wsp','xzr','wzr'): x=random.choice(['sp','wsp','xzr','wzr','x3','w3'])
        elif x.startswith('#'): x='#%d'%(random.choice(NUM) if random.random()<.8 else random.getrandbits(random.randrange(1,34)))
        elif x.startswith('.'): x=random.choice(['.8b','.16b','.4h','.8h','.2s','.4s','.1d','.2d','.b','.h','.s','.d','.1q',''])
        elif x.startswith('['): x='[%d]'%random.randrange(17)
        elif x in'!,]': x=random.choice([x,'',x])
        elif k: x=random.choice(['lsl','lsr','asr','ror','uxtw','sxtw','uxtx','sxtx','uxtb','sxth','msl'])
        t[k]=x; l=''.join(t)
    return l
L=[bend(random.choice(by[random.choice(keys)])) for _ in range(n)]
T=S+'bent%d'%seed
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
