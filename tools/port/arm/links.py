# links.py [LIST.txt | FILE.o ...]: PHI's Mac linker (build/port/maclink) against Apple's, file for file: programs made of one
# object file each (those named, or in the list), and the made-up ones in links/. Each is linked by both; what can't be the
# same is put aside: the UUID, the hash of the page it's on, and which version an outside library but libSystem is.
# links.py --bad N [SEED]: N damaged object files, which may be refused or linked, but nothing else.
import subprocess,struct,os,sys,re,random,collections,concurrent.futures as cf
R=os.path.abspath(os.path.join(os.path.dirname(__file__),'../../..'))+'/'; W=R+'build/port/arm/links/'; os.makedirs(W,exist_ok=True)
HERE=os.path.join(os.path.dirname(os.path.abspath(__file__)),'links/'); LINK=R+'build/port/maclink/maclink'
F=['-framework','AppKit','-lobjc','-framework','AudioToolbox','-framework','CoreGraphics','-framework','CoreText','-framework','CoreFoundation','-framework','QuartzCore','-framework','Metal']
VERSION=['-arch','arm64','-mmacosx-version-min=11.0']
def cmds(h):
    p=32; o=[]
    for _ in range(struct.unpack_from('<I',h,16)[0]):
        c,z=struct.unpack_from('<II',h,p); o.append((c&0x7fffffff,z,p)); p+=z
    return o
def norm(h):
    h=bytearray(h); sig=None
    for c,z,p in cmds(h):
        if c==0x1b: h[p+8:p+24]=bytes(16)
        if c==0x1d: sig=struct.unpack_from('<I',h,p+8)[0]
        if c==0xc and b'libSystem' not in h[p:p+z]: h[p+16:p+24]=bytes(8)
    if sig:
        q=sig+20+struct.unpack_from('>I',h,sig+20+16)[0]; h[q:q+32]=bytes(32)      # (the first page's hash: the UUID is in it)
    return bytes(h)
def where(h,a,d):
    n={0x19:'seg',0x22:'dyldinfo',2:'symtab',0xb:'dysym',0xe:'dyld',0x1b:'uuid',0x32:'build',0x2a:'src',0x28:'main',0xc:'dylib',0x1c:'rpath',0x26:'starts',0x29:'dic',0x1d:'sig'}
    C=cmds(h)
    for c,z,p in C:
        if p<=d<p+z: return 'command %s +%d %s'%(n.get(c,hex(c)),d-p,h[p+8:p+24].strip(b'\0') if c==0x19 else '')
    out=''
    for c,z,p in C:
        if c==0x19:
            for i in range(struct.unpack_from('<I',h,p+64)[0]):
                q=p+72+80*i; ad,s,o=struct.unpack_from('<QQI',h,q+32)
                if o and o<=d<o+s: return 'section %s +%x'%(h[q:q+16].strip(b'\0').decode(),d-o)
        L=[]
        if c==0x22: L=list(zip(('rebase','bind','weak','lazy','export'),[struct.unpack_from('<II',h,p+8+8*i) for i in range(5)]))
        if c==2: a_,b_,c_,d_=struct.unpack_from('<IIII',h,p+8); L=[('names',(a_,b_*16)),('text',(c_,d_))]
        if c==0xb: a_,b_=struct.unpack_from('<II',h,p+56); L=[('indirect',(a_,b_*4))]
        if c in(0x26,0x29,0x1d): L=[(n[c],struct.unpack_from('<II',h,p+8))]
        for k,(o,s) in L:
            if o<=d<o+s: return '%s +%d'%(k,d-o)
    return 'between'
def libraries(h,program):
    libs=[]; rp=[]
    for c,z,p in cmds(h):
        if c==0xc: libs.append(h[p+24:p+z].split(b'\0')[0].decode())
        if c==0x1c: rp.append(h[p+12:p+z].split(b'\0')[0].decode())
    short={os.path.basename(l).split('.')[0]:i+1 for i,l in enumerate(libs)}
    o=subprocess.run(['nm','-m','-u',program],capture_output=True,text=True).stdout
    names=[(m[1],m[2].split('.')[0]) for m in re.finditer(r'external (\S+) \(from ([^)]*)\)',o)]
    return ['-lib='+l for l in libs[:-1]]+['-rpath='+r for r in rp]+['-from=%s=%d'%(n,short[l]) for n,l in names if l!='libSystem']
def one(name,objs,args=[]):
    # (the two have the same name, as it's in the signature)
    a,b=W+'apple/'+name,W+'phi/'+name
    r=subprocess.run(['clang']+VERSION+objs+['-o',a]+args,capture_output=True,text=True)
    if r.returncode and not args: r=subprocess.run(['clang']+VERSION+objs+['-o',a]+F,capture_output=True,text=True)
    if r.returncode: return name,"doesn't link alone"
    x=open(a,'rb').read()
    r=subprocess.run([LINK,b]+libraries(x,a)+objs,capture_output=True,text=True)
    if r.returncode or r.stdout or r.stderr: return name,'phi: '+(r.stdout+r.stderr)[:160]
    x,y=norm(x),norm(open(b,'rb').read())
    if x==y: return name,'same'
    d=next((i for i,(p,q) in enumerate(zip(x,y)) if p!=q),min(len(x),len(y)))
    return name,'%x of %d/%d in %s'%(d,len(x),len(y),where(x,0,d))
def bad(i,src):
    r=random.Random(i); k=i%len(src); d=bytearray(src[k]); head=struct.unpack_from('<I',d,20)[0]+32; how=r.randrange(4)
    if how==0: d=d[:r.randrange(len(d))]
    elif how==1:
        for _ in range(r.randint(1,3)): d[r.randrange(head)]=r.choice((0,1,255,127,128,r.randrange(256)))
    elif how==2: struct.pack_into('<I',d,r.randrange(0,head-4)&~3,r.choice((0,1,0xffffffff,0x7fffffff,0x80000000,len(d),len(d)-1,r.randrange(1<<32))))
    else:
        for _ in range(r.randint(1,6)): d[r.randrange(max(head,len(d)*2//3),len(d))]=r.randrange(256)
    f=W+'bad/%d'%i; open(f+'.o','wb').write(d)
    try: p=subprocess.run([LINK,f,f+'.o']+([W+'t2.o'] if k==0 else [W+'t1.o'] if k==1 else []),capture_output=True,timeout=20)
    except subprocess.TimeoutExpired: return 'HANG %d'%i
    t=(p.stdout+p.stderr).decode('utf8','replace')
    if p.returncode<0 or 'PHI:' in t: return 'CRASH %d %s'%(i,t[:120])
    for x in (f,f+'.o'):
        if os.path.exists(x): os.remove(x)
    return 'refused' if t else 'linked'
if __name__=='__main__':
    for d in ('apple','phi','bad'): os.makedirs(W+d,exist_ok=True)
    for f in sorted(os.listdir(HERE)): subprocess.run(['clang']+VERSION+['-c',HERE+f,'-o',W+f[:-2]+'.o'],check=True)
    with cf.ThreadPoolExecutor(6) as ex:
        if sys.argv[1:2]==['--bad']:
            src=[open(W+f,'rb').read() for f in ('t1.o','t2.o','t4.o')]; a=int(sys.argv[3]) if len(sys.argv)>3 else 0
            print(collections.Counter(ex.map(lambda i:bad(i,src),range(a,a+int(sys.argv[2]))))); sys.exit()
        files=[]
        for a in sys.argv[1:]: files+=open(a).read().split() if a.endswith('.txt') else [a]
        jobs=[(os.path.basename(f)[:-2],[f]) for f in files]
        t=lambda *n:[W+'t%d.o'%i for i in n]
        jobs+=[('T1',t(1,2)),('T2',t(2,1)),('T3',t(3)),('T4',t(4)),('Z1',t(3),['-lz','-lsqlite3','-Wl,-rpath,@executable_path','-Wl,-rpath,@executable_path/../Frameworks']),('Z2',t(1,2),['-framework','WebKit','-lcurl'])]
        done=list(ex.map(lambda j:one(*j),jobs))
    print(collections.Counter(r if r in('same',"doesn't link alone") else 'other' for _,r in done))
    for x in done:
        if x[1] not in('same',"doesn't link alone"): print(*x)
