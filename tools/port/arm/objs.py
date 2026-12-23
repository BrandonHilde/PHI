# objs.py LIST|FILE…: each .s assembled by clang and by PHI's; the objects compared byte for byte
import sys,subprocess,os,concurrent.futures as cf,collections,time
R=os.path.abspath(__file__).rsplit('/tools/',1)[0]+'/'; S=R+'build/port/arm/'
fs=[]
for a in sys.argv[1:]: fs+=[l.strip() for l in open(a)] if a.endswith('.txt') else [a]
W=S+'objs/'; os.makedirs(W,exist_ok=True)
def one(i):
    f=fs[i]; f=f if f.startswith('/') else R+f; o=W+'%d.o'%i; c=W+'%d.s'%i
    if os.path.islink(c) or os.path.exists(c): os.remove(c)
    os.symlink(os.path.realpath(f),c)
    k=o+'.stamp'
    r=subprocess.run(['clang','-arch','arm64','-mmacosx-version-min=11.0','-c',c,'-o',o],capture_output=True,text=True) if os.environ.get('NEW') or not os.path.exists(o) else None
    e=r.stderr if r and r.returncode else ''
    try: os.remove(c+'.phi.o')
    except FileNotFoundError: pass
    p=subprocess.run([R+'build/port/armasm/armasm',c],capture_output=True,text=True)
    if not os.path.exists(c+'.phi.o'): return f,('phi: '+(p.stdout+p.stderr)[:300]) if not e else 'both refuse: '+e[:150]+' | '+p.stdout[:150]
    if e: return f,'only clang refuses: '+e[:200]
    a,b=open(o,'rb').read(),open(c+'.phi.o','rb').read()
    if a==b: return f,'same'
    d=next((k for k,(x,y) in enumerate(zip(a,b)) if x!=y),min(len(a),len(b)))
    return f,'differ at %d of %d/%d'%(d,len(a),len(b))
with cf.ThreadPoolExecutor(6) as ex: rs=list(ex.map(one,range(len(fs))))
c=collections.Counter(r.split(' ')[0] for _,r in rs); print(dict(c))
for i,(f,r) in enumerate(rs):
    if r!='same': print(i,f,r)
