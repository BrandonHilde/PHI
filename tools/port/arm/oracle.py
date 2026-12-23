# oracle.py [N] [SEED]: N random instructions (words Apple's disassembler gives a text for), each assembled by clang and by PHI's
import os,sys,random,subprocess,re,collections
R=__import__('os').path.abspath(__file__).rsplit('/tools/',1)[0]; S=R+'/build/port/arm/'; __import__('os').makedirs(S,exist_ok=True)
n=int(sys.argv[1]) if len(sys.argv)>1 else 100000; seed=int(sys.argv[2]) if len(sys.argv)>2 else 1
flags=sys.argv[3:]
D='/Library/Developer/CommandLineTools/usr/bin/llvm-objdump'
def run(*a): return subprocess.run(a,capture_output=True,text=True)
def words(o):
    h=open(o,'rb').read(); import struct
    off,size=0,0; p=32; nc=struct.unpack_from('<I',h,16)[0]
    for _ in range(nc):
        c,z=struct.unpack_from('<II',h,p)
        if c==0x19:
            q=p+72; size=struct.unpack_from('<Q',h,q+40)[0]; off=struct.unpack_from('<I',h,q+48)[0]; break
        p+=z
    return struct.unpack_from('<%dI'%(size//4),h,off)
random.seed(seed); T=S+'t%d%s'%(seed,''.join(flags))
# (words near the parts of the map that are used: random top bits, and plain ones all over)
ws=[random.getrandbits(32) for _ in range(n)]
import glob
seen=[int(l,16) for f in glob.glob(S+'seen*.txt') for l in open(f)]
for i in range(1,n,3) if seen else []:
    w=random.choice(seen)
    for _ in range(random.choice([1,2,3,5,8])): w^=1<<random.randrange(32)
    ws[i]=w
for i in range(2,n,3) if seen else []:
    w=random.choice(seen); ws[i]=(w&~0x3FF)|random.getrandbits(10) if i&1 else (w&~0x1F03FF)|(random.getrandbits(5)<<16)|random.getrandbits(10)
for i in range(0,n,3): ws[i]=(ws[i]&~0xFFFF)|random.choice([0,0x400,0x800,0xC00,0x7C00,0xFC00,0x1000,0x2800])|(ws[i]&0x3FF)
open(T+'.s','w').write('.long '+'\n.long '.join('0x%08x'%w for w in ws)+'\n')
run('clang','-arch','arm64','-c',T+'.s','-o',T+'.o')
o=[D,'-d','--no-show-raw-insn','--no-print-imm-hex'] if 'dec' in flags else [D,'-d','--no-show-raw-insn']
if 'gen' in flags: o+=['-mllvm','-aarch64-neon-syntax=generic']
if 'raw' in flags: o+=['-M','no-aliases']
r=run(*o,T+'.o'); out=[l.strip().replace(': ','\t',1).replace('\t\t','\t') for l in r.stdout.split('\n')]
out=[re.sub(r'^([0-9a-f]+):?\s+',r'\1\t',l) for l in out if re.match(r'^[0-9a-f]+:?\s',l)]
lines=[]
for l in out:
    p=l.split('\t',1)
    if len(p)<2 or '.long' in p[1] or 'udf' in p[1] or '<unknown>' in p[1]: continue
    t=re.sub(r'\s*<.*>$','',p[1].split(';')[0]).strip(); m=re.match(r'^(b|bl|b\.\w+|cbn?z|tbn?z|adrp?|ldr|ldrsw|prfm)\b(.*?)(0x[0-9a-f]+|-?\d+)?$',t)
    a=int(p[0],16)
    lines.append((a,t))
# (a branch's text has where it goes, not how far)
fix=[]
for a,t in lines:
    if re.match(r'^(b|bl|b\.\w+|bc\.\w+|cbn?z|tbn?z|adr|ldr|ldrsw|prfm)\s',t) and re.search(r'(^|[\s,])(0x[0-9a-f]+)$',t) and '[' not in t and '#0x' not in t.split()[-1]:
        v=int(t.rsplit('0x',1)[1],16); d=v-a
        if v>=1<<63: d=v-(1<<64)-a
        t=t.rsplit('0x',1)[0]+'#%d'%d
    elif t.startswith('adrp'):
        w=ws[a//4]; imm=((w>>5&0x7ffff)<<2|(w>>29&3)); imm-= (1<<21) if imm>>20 else 0
        t='adrp x%d, #%d'%(w&31,imm*4096) if w&31<31 else 'nop'
    fix.append(t)
def clang(ls):
    open(T+'c.s','w').write('\n'.join(ls)+'\n'); return run('clang','-arch','arm64','-c',T+'c.s','-o',T+'c.o')
ls=fix; dropped=collections.Counter()
for _ in range(4):
    r=clang(ls)
    bad={int(m) for m in re.findall(r'c\.s:(\d+):\d+: error',r.stderr)}
    if not bad: break
    for b in bad: dropped[ls[b-1].split()[0]]+=1
    ls=[l for i,l in enumerate(ls,1) if i not in bad]
r=run('clang','-arch','arm64','-c','-ferror-limit=0',T+'c.s','-o',T+'c.o')
if r.returncode:
    bad={int(m) for m in re.findall(r'c\.s:(\d+):\d+: error',r.stderr)}
    ls=[l for i,l in enumerate(ls,1) if i not in bad]; r=clang(ls)
want=words(T+'c.o')
keep={}
for l,w in zip(ls,want):
    k=re.sub(r'\d+','',l); keep.setdefault(k,[]) ; len(keep[k])<3 and keep[k].append(w)
if 'keep' in flags: open(S+'seen%d.txt'%seed,'w').write(''.join('%08x\n'%w for v in keep.values() for w in v))
run(R+'/build/port/armasm/armasm','--words',T+'c.s'); got=open(T+'c.s.words').read().split('\n')[:-1]
print(len(ls),'instructions, clang',len(want),'phi',len(got), 'clang takes no',dict(dropped.most_common(12)))
bad=collections.defaultdict(list)
for l,w,g in zip(ls,want,got):
    if g!='%08x'%w and g.lower()!='%08x'%w: bad[l.split()[0]].append((l,'%08x'%w,g))
print(sum(map(len,bad.values())),'different, of',len(bad),'names;',len({l.split()[0] for l in ls}),'names tried')
for k,v in sorted(bad.items(),key=lambda x:-len(x[1]))[:int(os.environ.get('SHOW','40'))]: print(len(v),'|',v[0][0],'|',v[0][1],'|',v[0][2][:110])
