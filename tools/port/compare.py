"""The port (Compiler/phi) against the C# compiler: does it make the same of the same files?

    python3 tools/port/compare.py [FOLDER or FILE.phi or LIST.txt ...]      each file's tree and messages
        --as macos,phios,linux,linux64,windows,windows64    the whole program each file is, on these systems
        --broken COUNT [--seed N]       instead of the files, COUNT made from them with their tokens
                                        deleted, doubled, swapped, replaced or cut off
        --mixed COUNT [--seed N]        the same, but with a name, type or number changed for another here
                                        and there: programs that read well and mean something else
        --bent COUNT [--seed N]         programs that bind (on the first system) with one thing in them changed for
                                        its like, or odd statements of their own names put in
        --declared COUNT [--seed N]     programs of random structs, enums, interfaces, other names, outside
                                        functions and system calls, right and wrong
        --sums COUNT [--seed N]         programs of constants and sizes that are random expressions over every type
        --bound STAGE                   what the binder makes of the programs too, up to a stage (with --as):
                                        structs, names or all (tools/port/dump/Bound.cs)
        --time                          how long each compiler takes to read them all
        --port-only                     don't build the C# side again

With no folder, it's the repository's own .phi files. It builds both sides first, in build/port. What
differs is listed, and `diff` of the two texts is one command away (it's shown). See SelfHostPlan.md.
"""
import argparse, collections, os, random, re, shutil, subprocess, sys, time
import makecode

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
WORK = os.path.join(ROOT, "build", "port")
CSHARP = os.path.join(ROOT, "tools", "port", "dump", "bin", "Release", "net10.0", "dump")
PORT = os.path.join(WORK, "treedump")
PHI = os.path.join(ROOT, "Compiler", "Phi.Cli", "bin", "Release", "net10.0", "phi")
SYSTEM = {"darwin": "macos", "linux": "linux64", "win32": "windows64"}[sys.platform]
PARTS = max(2, min(6, (os.cpu_count() or 4) - 2))
os.environ["PHI_SOURCE"] = ROOT
os.environ["PHI_VENDOR"] = os.path.join(ROOT, "vendor")


def build(port_only):
    if not port_only:
        for project in ("Compiler/Phi.Cli", "tools/port/dump"):
            done = subprocess.run(["dotnet", "build", os.path.join(ROOT, project), "-c", "Release", "-v", "q", "--nologo"], capture_output=True, text=True)
            if done.returncode:
                sys.exit("\n".join(sorted({l for l in done.stdout.split("\n") if "error" in l})[:20]))
    os.makedirs(WORK, exist_ok=True)
    done = subprocess.run([PHI, "build", os.path.join(ROOT, "Compiler/phi/treedump.phi"), "--target", SYSTEM, "-o", WORK], capture_output=True, text=True)
    if done.returncode:
        sys.exit("\n".join(l for l in (done.stdout + done.stderr).split("\n") if "error" in l)[:6000])


def files_in(places):
    found = []
    for place in places:
        if place.endswith(".phi"):
            found.append(os.path.abspath(place))
        elif os.path.isfile(place):
            found += [l for l in open(place).read().split("\n") if l]
        else:
            for folder, inside, names in os.walk(place):
                inside[:] = [d for d in inside if d not in ("build", "bin", "obj", ".git")]
                found += [os.path.abspath(os.path.join(folder, n)) for n in names if n.endswith(".phi")]
    return sorted(set(found))


TOKEN = re.compile(rb"#[^\n]*|'(?:\\.|[^'\\\n])*'|[A-Za-z_][A-Za-z_0-9]*|[0-9][0-9A-Fa-fxX_.]*|;;|\+\+|--|\*\*|//|%%|\^\^|<<|>>|[<>=!]=|\s+|.", re.S)
WORDS = (b"if elif else while each in when is not and or has as ref new free call return end takes atomic unsafe locked throw throws log debug ask exit "
         b"volatile const int str ptr vec method u8 var lock struct phi enum interface sys use empty true false addr sizeof foreign into exists above below "
         b"atmost atleast break continue isr out outw inw void room writes len self x y Name Other.Thing 0 1 0x1F 3.5 99999999999999999999 'a' 'text' '").split(b" ")
MARKS = [b";", b";;", b":", b".", b"(", b")", b"[", b"]", b"{", b"}", b"<", b">", b">>", b"<<", b"+", b"-", b" -", b"++", b"--", b"=", b"==", b"\n", b" ",
         b"\n\n\t", b"?", b"@", b'"', b"[end]", b"<int>", b"<Item has Ordered>", b"...", b"\xc3\xa9", b"\x00"]


def broken(files, count, seed):
    r = random.Random(seed)
    files = [f for f in files if 200 < os.path.getsize(f) < 30000]
    folder = os.path.join(WORK, f"broken{seed}")
    os.makedirs(folder, exist_ok=True)
    made = []
    for i in range(count):
        t = TOKEN.findall(open(r.choice(files), "rb").read())
        if len(t) > 1500:
            a = r.randrange(len(t) - 1200)
            t = t[:60] + t[a:a + 1200]
        for _ in range(r.choice([1, 1, 1, 2, 3, 6, 20])):
            if not t:
                break
            k, way = r.randrange(len(t)), r.randrange(9)
            if way == 0: del t[k]
            elif way == 1: t.insert(k, t[k])
            elif way == 2:
                j = r.randrange(len(t))
                t[k], t[j] = t[j], t[k]
            elif way == 3: t[k] = r.choice(WORDS)
            elif way == 4: t[k] = r.choice(MARKS)
            elif way == 5: t.insert(k, b" " + r.choice(WORDS) + b" ")
            elif way == 6: t.insert(k, r.choice(MARKS))
            elif way == 7: del t[k:k + r.randrange(1, 12)]
            elif r.random() < .2: del t[k:]
        path = os.path.join(folder, f"{i}.phi")
        with open(path, "wb") as f:
            f.write(b"".join(t))
        made.append(path)
    return made


NAME = re.compile(rb"[A-Za-z_]")
TYPES = b"int u8 u16 u32 i8 i16 i64 u64 bln chr str f64 f32 lock ptr<u8> ptr<int> vec<int> isz usz lng".split(b" ")
KEPT = set(b"phi struct enum interface sys use asm x64 arm end if elif else while when is call return break continue".split(b" "))


def mirror(folder, copy):
    """A folder's .phi files as links in a real folder of ours, and its folders the same: a link to a
    folder would let what's written in the copy land in the repository."""
    if os.path.isdir(copy):
        return
    os.makedirs(copy)
    for name in os.listdir(folder):
        path = os.path.join(folder, name)
        if name.endswith(".phi") and os.path.isfile(path):
            os.symlink(path, os.path.join(copy, name))
        elif os.path.isdir(path) and not os.path.islink(path) and name not in ("build", "bin", "obj", ".git"):
            mirror(path, os.path.join(copy, name))


def mixed(files, count, seed):
    r = random.Random(seed)
    work = os.path.join(WORK, f"mixed{seed}")
    if os.path.isdir(work):
        shutil.rmtree(work)     # (one of an earlier run; links in it are taken away, not what they're to)
    files = [f for f in files if 200 < os.path.getsize(f) < 30000]
    made = []
    for i in range(count):
        source = r.choice(files)
        t = TOKEN.findall(open(source, "rb").read())
        names = [k for k, x in enumerate(t) if NAME.match(x) and x not in KEPT]
        numbers = [k for k, x in enumerate(t) if x[:1].isdigit()]
        for _ in range(r.choice([1, 1, 1, 2, 3, 5])):
            way = r.randrange(8)
            if way < 3 and names: t[r.choice(names)] = t[r.choice(names)]
            elif way < 5 and names:
                k = r.choice(names)
                t[k] = r.choice(TYPES)
            elif way == 5 and numbers: t[r.choice(numbers)] = r.choice([b"0", b"1", b"-1", b"300", b"70000", b"20000000", b"3000000000", b"'a'", b"1.5", b"true"])
            elif way == 6 and names:
                k = r.choice(names)
                t[k] = r.choice([b"new ", b"ref ", b"volatile ", b"unsafe "]) + t[k]
            elif way == 7:      # a line gone, or twice
                lines = b"".join(t).split(b"\n")
                k = r.randrange(len(lines))
                lines[k:k + 1] = r.choice([[], [lines[k], lines[k]]])
                t = TOKEN.findall(b"\n".join(lines))
                names = [k for k, x in enumerate(t) if NAME.match(x) and x not in KEPT]
                numbers = [k for k, x in enumerate(t) if x[:1].isdigit()]
        # (beside the file it was made from, in a copy of its folder, so what it uses is found)
        inside = os.path.relpath(os.path.dirname(source), ROOT)
        folder = os.path.join(work, inside if not inside.startswith("..") else "elsewhere" + os.path.dirname(source))
        mirror(os.path.dirname(source), folder)
        path = os.path.join(folder, f"mixed_{i}.phi")
        with open(path, "wb") as f:
            f.write(b"".join(t))
        made.append(path)
    return made


WHOLE = re.compile(rb"#[^\n]*|'(?:\\.|[^'\\\n])*'|[A-Za-z_][A-Za-z_0-9]*(?:\.[A-Za-z_][A-Za-z_0-9]*)*|[0-9][0-9A-Fa-fxX_.]*|;;|\+\+|--|\*\*|//|%%|\^\^|<<|>>|[<>]=|\s+|.", re.S)
SIGNS = [b"+", b"-", b"*", b"/", b"%", b"&", b"|", b"^", b"<<", b">>", b"<", b">", b"<=", b">=", b"is", b"and", b"or"]
SETS = [b"is", b"++", b"--", b"**", b"//", b"%%", b"^^"]
LITERALS = [b"0", b"1", b"-1", b"7", b"300", b"70000", b"3000000000", b"5000000000", b"1.5", b"'a'", b"'text'", b"''", b"true", b"empty"]
# (statements made of the file's own names: A, B and C are any of them, T a type, V a literal, N a new name)
ODD = [x.encode() for x in ("A takes B;|free A;|A is B as ref;|A is empty;|A++ B C;|A++ V;|A++;|A--;|A is B C;|A is V V;|A is (B C);|log A B;|log (A V);|return A;|return;|return V;|A.len is 1;|A.len-- 1;|"
       "A:0 is B;|A:B is C;|A:0++ B;|A is B;|A is B;|A is B;|A-- B;|A** B;|A^^ 3;|A^^ B;|A// B;|A%% V;|call A: B;|call A: B C;|call A;|call A is B: C;|call A is B;|call A: B as ref;|call A: B as ref C as ref;|"
       "ask A;|throw A;|throw 'no ' A;|exit A;|break;|continue;|out A B;|int N: A;|str N: A;|str N: A B;|str N: (A B);|T N: A;|T N: A B;|T N[3]: A;|T N[];\nN++ A B;|new T N;|new T N: A;|new T N: A B;|ref T N: A;|"
       "ref T N: A as ref;|ref T N: new T;|ref T N;\nN is A;\nfree N;|T N[atmost 4];\nN++ A;|int N[2][2];\nN:0:1 is A;|const T N: A;|vec<f32> N: A;|vec<int> N: 1 2 3 4;\nN is N + A;|lock N;\nlocked N\n\tA is B;\n;;|"
       "atomic A++ 1;|atomic A is B;|atomic A is B when C;|if A\n\tlog B;\n;;|if A is B N\n\tlog N;\n;;|if A has B\n\tlog C;\n;;|if A has N when N > B\n\tlog N;\n;;|if A exists\n\tlog B;\n;;|"
       "if call A: B throws N\n\tlog N;\n;;|if call A throws N\n\tlog N;\n;;\nelse\n\tlog B;\n;;|if call A is B: C throws N\n\tlog N;\n;;|while each N in A\n\tlog N;\n;;|while each N in A\n\tN is B;\n;;|"
       "while each N in A as int\n\tlog N;\n;;|while int N: 0; N < A; N++;\n\tlog B:N;\n;;|while int N: 0; N < A.len; N++;\n\tlog A:N;\n;;|while u32 N: B; N <= A; N++ 2;\n\tC is N;\n;;|"
       "when A\n\tis B C\n\t\tlog 'one';\n\t;;\n\tis V\n\t\tlog 'two';\n\t;;\n;;|when A\n\tis V\n\t\tlog 'one';\n\t;;\n\tis V\n\t\tlog 'two';\n\t;;\n\telse\n\t\tlog B;\n\t;;\n;;|"
       "when A\n\tis T N\n\t\tlog N;\n\t;;\n\telse\n\t;;\n;;|unsafe\n\tA is B;\n;;|ptr<u8> N: A;|ptr<u8> N: addr A;\nreturn N;|A is addr B;|A is B.len;|A is B as T;|A is (B: C);|A is B + C;|A is B * V;").split("|")]


def bent(files, count, seed, system):
    """Programs that bind, each with a name, type, number, sign or line changed for one of its like, or with
    odd statements of its own names put in: most still read well, so it's the binder that's asked about them."""
    r = random.Random(seed)
    files = [f for f in files if 200 < os.path.getsize(f) < 30000]
    whole, _ = run(CSHARP, files, [system, "bound"], "csharp")
    files = [f for f in files if whole.get(f, "").startswith("0")]
    work = os.path.join(WORK, f"bent{seed}")
    if os.path.isdir(work):
        shutil.rmtree(work)     # (one of an earlier run; links in it are taken away, not what they're to)
    reserved = set(re.findall(rb'"(\w+)"', re.search(rb"ReservedWords[^;]*;", open(os.path.join(ROOT, "Compiler/Phi.Compiler/Syntax/Parser.cs"), "rb").read()).group(0)))
    made = []
    for i in range(count):
        source = r.choice(files)
        t = WHOLE.findall(open(source, "rb").read())
        names = [k for k, x in enumerate(t) if NAME.match(x) and x not in reserved and x not in KEPT]
        types = [k for k, x in enumerate(t) if x in TYPES]
        numbers = [k for k, x in enumerate(t) if x[:1].isdigit() or x[:1] == b"'"]
        signs = [k for k, x in enumerate(t) if x in SIGNS and t[k - 1:k] == [b" "]]
        used = [t[k] for k in names] or [b"x"]
        structs = [t[k + 2] for k in range(len(t) - 2) if t[k] == b"new" and t[k + 2] not in reserved] + re.findall(rb"struct\.(\w+)", b"".join(t)) or [b"int"]
        for step in range(r.choice([1, 1, 1, 2, 3])):
            way = r.randrange(10)
            if way < 3 and names: t[r.choice(names)] = r.choice(used)
            elif way == 3 and types: t[r.choice(types)] = r.choice(TYPES)
            elif way == 4 and numbers: t[r.choice(numbers)] = r.choice(LITERALS)
            elif way == 5 and signs:
                k = r.choice(signs)
                t[k] = r.choice(SIGNS)
            else:       # an odd statement after a line that ends one
                ends = [k for k, x in enumerate(t) if x == b";" and t[k + 1:k + 2] and t[k + 1].startswith(b"\n\t")]
                if not ends:
                    continue
                k = r.choice(ends)
                fresh = b"odd%d" % step
                line = re.sub(rb"\b[ABCTVN]\b", lambda m: fresh if m.group(0) == b"N" else r.choice(LITERALS) if m.group(0) == b"V"
                              else r.choice(structs + TYPES if r.random() < .6 else structs) if m.group(0) == b"T" else r.choice(used), r.choice(ODD))
                t[k] = b";\n\t\t" + line.replace(b"\n", b"\n\t\t")
        inside = os.path.relpath(os.path.dirname(source), ROOT)
        folder = os.path.join(work, inside if not inside.startswith("..") else "elsewhere" + os.path.dirname(source))
        mirror(os.path.dirname(source), folder)
        path = os.path.join(folder, f"bent_{i}.phi")
        with open(path, "wb") as f:
            f.write(b"".join(t))
        made.append(path)
    return made


def declared(count, seed):
    r = random.Random(seed)
    folder = os.path.join(WORK, f"declared{seed}")
    os.makedirs(folder, exist_ok=True)
    made = []
    pick = r.choice
    for i in range(count):
        names = r.sample(["Alpha", "Beta", "Gamma", "Delta", "Echo", "Omega", "Unit", "Item"], r.randrange(2, 7))
        faces = r.sample(["Shape", "Named", "Drawn"], r.randrange(0, 3))
        enums = r.sample(["Mode", "Level"], r.randrange(0, 3))
        others = r.sample(["Other", "Also", "Alpha"], r.randrange(0, 3))
        boxes = ["Box"] if r.random() < .5 else []

        def type_(deep=0):
            k = r.random()
            if k < .35: return pick(["int", "u8", "u16", "u32", "i8", "i16", "i64", "u64", "bln", "f16", "f32", "f64", "byt", "i32", "isz", "usz", "lng", "ulng"])
            if k < .42: return pick(["chr", "str", "lock", "str"])
            if k < .72: return pick(names)
            if k < .76 and faces: return pick(faces)
            if k < .80 and enums: return pick(enums)
            if k < .83 and others: return pick(others)
            if deep > 2: return "int"
            if k < .90: return "ptr<" + type_(deep + 1) + ">"
            if k < .92: return "vec<" + type_(deep + 1) + ">"
            if k < .95 and boxes: return "Box" + pick(["<" + type_(deep + 1) + ">", "<" + type_(deep + 1) + ">", ""])
            if k < .98: return "method<" + " ".join(type_(deep + 1) + pick(["", "", " into"]) for _ in range(r.randrange(0, 3))) + pick(["", ": " + type_(deep + 1)]) + ">"
            return pick(["ref " + pick(names), "Nothing", "ref int"])

        def size(): return pick(["1", "2", "3", "5", "8", "atmost 4", "0", "-1", "17", "4096", "20000000", "2000000", "count"] if r.random() < .3 else ["2", "3", "7"])

        def field(k):
            name = pick(["a", "b", "c", "d", "e", "x", "y", "z", "next", "list"]) if r.random() < .3 else f"f{k}"
            form = r.choices(["", f"[{size()}]", "[]", f"[{size()}][{size()}]", f": [{size()}]", f"[{size()}]: [{size()}]", "[]: [8]", f"[{size()}][{size()}][2]"], [50, 12, 12, 5, 9, 4, 1, 2])[0]
            return "\t" + pick(["", "", "", "", "new ", "volatile " if r.random() < .2 else ""]) + type_() + " " + name + form + ";\n"

        parts = []
        for s in names + ([names[0]] if r.random() < .06 else []):
            has = " has " + " ".join(pick(faces + names[:1] + ["Unknown"] * (r.random() < .1)) for _ in range(r.randrange(1, 3))) if faces and r.random() < .3 else ""
            parts.append(f"struct.{s}{has}{' foreign' if r.random() < .25 else ''}\n{{\n" + "".join(field(k) for k in range(r.randrange(0, 6))) + "}\n")
        for f in faces:
            parts.append(f"interface.{f}\n{{\n" + "".join(f"\t[{pick(['Area', 'Name', 'Draw', 'Go'])}: " + " ".join(f"{type_()} p{k}{pick(['', '', '', ': 1', chr(58) + ' ' + chr(39) * 2])};" for k in range(r.randrange(0, 3))) + f" : {type_()}]\n"
                                                            for _ in range(r.randrange(0, 4))) + "}\n")
        for e in enums:
            parts.append(f"enum.{e}\n{{\n" + "".join(f"\t{pick(['A', 'B', 'C', 'D', 'E'])}{pick(['', '', ': ' + pick(['3', '-1', '1 + 2', '1 << 4', '9 / 0', 'A', '5000000000'])])}\n" for _ in range(r.randrange(0, 5))) + "}\n")
        for o in others:
            parts.append(f"struct.{o} is {pick(names + faces + enums + others + ['Missing'])};\n")
        for b in boxes:
            parts.append("struct.Box<Item>\n{\n\tItem held;\n\t" + pick(["Item more[];", "new Item more[];", "ptr<Item> at_;", "Item two[2];", "Item grid[2][2];", "int n;"]) + "\n}\n")
        if r.random() < .3:
            parts.append(f"use {pick([chr(39) + 'libone.dylib' + chr(39), chr(39) + 'one.dll' + chr(39) + ' ' + chr(39) + 'one.dylib' + chr(39) + ' ' + chr(39) + 'one.so' + chr(39), chr(39) + 'one' + chr(39)])} as One;\n")
            for k in range(r.randrange(1, 4)):
                parts.append(f"One.{pick(['Go', 'Stop', 'Turn'])}: " + " ".join(f"{type_()} p{q}" for q in range(r.randrange(0, 4))) + f"{pick(['', ': ' + type_()])};\n")
        r.shuffle(parts)
        path = os.path.join(folder, f"{i}.phi")
        with open(path, "w") as f:
            f.write("".join(parts) + f"phi.T{pick([':Program', ':Program', ':Program', ':Program', ':Kernel', ':MacOS', ':Linux', ':Windows', ':PhiOS', ':Library', ''])}\n{{\n\tlog 'hi';\n}}\n")
        made.append(path)
    return made


def sums(count, seed):
    r = random.Random(seed)
    folder = os.path.join(WORK, f"sums{seed}")
    os.makedirs(folder, exist_ok=True)
    pick = r.choice
    whole = ["int", "u8", "u16", "u32", "i8", "i16", "i64", "u64", "chr", "bln"]
    types = whole + ["f16", "f32", "f64", "ptr<u8>", "ptr<int>", "ptr<Spot>", "method<: int>", "method<int>", "Mode", "Level", "str", "Spot"]
    # (v_int is a variable of each type, V_int a constant of each that can be one)
    variables = ["int v_int: 0;", "u8 v_u8: 0;", "u16 v_u16: 0;", "u32 v_u32: 0;", "i8 v_i8: 0;", "i16 v_i16: 0;", "i64 v_i64: 0;", "u64 v_u64: 0;", "chr v_chr: 'a';",
                 "bln v_bln: true;", "f32 v_f32: 0.0;", "f64 v_f64: 0.0;", "ptr<u8> v_pu8: 0;", "ptr<int> v_pint: 0;", "ptr<Spot> v_pspot: 0;", "method<: int> v_m: 0;",
                 "Mode v_mode: Mode.ON;", "Level v_level: Level.LOW;", "str v_str: 'text';", "str v_room: [20];", "Spot v_spot;", "new Spot v_own;", "int v_array[4];",
                 "int v_many[];", "u8 v_bytes[8];", "str v_texts: 'a' 'b';", "ref Spot v_ref;", "int v_grid[2][3];"]
    constants = ["const int V_INT: -7;", "const u32 V_U32: 3000000000;", "const i64 V_I64: 5000000000;", "const u64 V_U64: 18446744073709551615;", "const u8 V_U8: 200;", "const f64 V_F64: 1.5;",
                 "const f32 V_F32: 0.1;", "const Mode V_MODE: Mode.OFF;", "const int V_LEAST: -2147483648;"]
    names = [re.search(r"\b[vV]_\w+", x).group(0) for x in variables + constants]

    def number(): return pick(["0", "1", "2", "3", "7", "10", "31", "32", "33", "63", "64", "100", "127", "128", "255", "256", "65535", "65536", "0x7FFFFFFF", "0x80000000", "0xFFFFFFFF",
                               "4294967296", "0x7FFFFFFFFFFFFFFF", "0x8000000000000000", "18446744073709551615", "1.5", "0.0", "2.0", "1000000.25", "'a'", "'é'", "'text'", "''", "'\\x80'",
                               "true", "false", "empty", "Mode.ON", "Mode.OFF", "Level.HIGH", "Colors.Red"])

    def value(deep):
        k = r.random()
        if deep <= 0 or k < .15: return number() if r.random() < .5 else pick(names)
        if k < .70:
            # (more often of a kind that goes together than not)
            op = pick(["+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>", "is", "is not", "<", ">", "<=", ">=", "and", "or", "+", "-", "*"])
            return f"({value(deep - 1)} {op} {value(deep - 1)})"
        if k < .78: return f"({pick(['-', '~', 'not '])}{value(deep - 1)})"
        if k < .88: return f"({value(deep - 1)} as {pick(types)})"
        if k < .92: return f"(sizeof {pick(types + names)})"
        if k < .95: return f"({value(deep - 1)} exists)"
        return f"{pick(names)}.{pick(['len', 'max', 'x', 'y', 'nothing'])}" if r.random() < .3 else pick(names)

    made = []
    for i in range(count):
        lines = []
        for k in range(r.randrange(1, 7)):
            e = value(r.randrange(0, 4))
            if e.startswith("(") and r.random() < .5: e = e[1:-1]
            lines.append(f"\tconst {pick(types)} N{k}: {e};" if r.random() < .75 else f"\tint a{k}[{e}];")
        path = os.path.join(folder, f"{i}.phi")
        with open(path, "w") as f:
            f.write("struct.Spot\n{\n\tint x;\n\tint y;\n}\nenum.Mode\n{\n\tON\n\tOFF\n}\nenum.Level\n{\n\tLOW: 3\n\tHIGH\n}\n"
                    f"phi.T:{'Program' if i % 8 else pick(['Kernel', 'Bootloader'])}\n{{\n" + "".join(f"\t{x}\n" for x in variables + constants) + "\n".join(lines) + "\n}\n")
        made.append(path)
    return made


def run(program, files, extra, name):
    """Each file's hash, worked out in several parts at once; and how long that took."""
    files = random.Random(1).sample(files, len(files))
    started, parts = time.time(), []
    for p in range(PARTS):
        path = os.path.join(WORK, f"{name}{p}.txt")
        with open(path, "w") as f:
            f.write("".join(x + "\n" for x in files[p::PARTS]))
        if files[p::PARTS]:
            parts.append((path, subprocess.Popen([program, path] + extra, stdout=open(path + ".out", "wb"), stderr=open(path + ".err", "wb"))))
    hashes = {}
    for path, part in parts:
        if part.wait():
            print(f"  {name} ended with {part.returncode}: {open(path + '.err', 'rb').read(600).decode(errors='replace')}")
        for line in open(path + ".out", encoding="utf-8", errors="replace"):
            if line.count(" ") >= 2:
                hash_, _, file = line.rstrip("\n").split(" ", 2)
                hashes[file] = hash_ if not hash_.startswith("crash") else line
    return hashes, time.time() - started


def main():
    given = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    given.add_argument("places", nargs="*", default=[ROOT])
    given.add_argument("--as", dest="systems", default="")
    given.add_argument("--broken", type=int, default=0)
    given.add_argument("--mixed", type=int, default=0)
    given.add_argument("--bent", type=int, default=0)
    given.add_argument("--declared", type=int, default=0)
    given.add_argument("--sums", type=int, default=0)
    given.add_argument("--code", type=int, default=0)
    given.add_argument("--bound", default="")
    given.add_argument("--seed", type=int, default=1)
    given.add_argument("--time", action="store_true")
    given.add_argument("--port-only", action="store_true")
    args = given.parse_args()
    build(args.port_only)
    files = files_in(args.places)
    if args.broken:
        files = broken(files, args.broken, args.seed)
    if args.declared:
        files = declared(args.declared, args.seed)
    if args.sums:
        files = sums(args.sums, args.seed)
    if args.code:
        files = makecode.code(os.path.join(WORK, f"code{args.seed}"), args.code, args.seed, PORT)
    if args.bent:
        files = bent(files, args.bent, args.seed, args.systems.split(",")[0] or SYSTEM)
    if args.mixed:
        files = mixed(files, args.mixed, args.seed)
    if subprocess.run([CSHARP, "builtins"], capture_output=True).stdout != subprocess.run([PORT, "builtins"], capture_output=True).stdout:
        print("the built-ins' tables differ (dump builtins, treedump builtins)")
    wrong = 0
    for system in args.systems.split(",") if args.systems else [""]:
        extra = [system] + ([args.bound] if args.bound else []) if system else []
        if args.time:
            path = os.path.join(WORK, "time.txt")
            with open(path, "w") as f:
                f.write("".join(x + "\n" for x in files))
            for name, program in (("C#", CSHARP), ("port", PORT)):
                print(name, system, subprocess.run([program, path] + extra + ["time"], capture_output=True, text=True).stdout.strip().split("\n")[-1])
            continue
        theirs, slow = run(CSHARP, files, extra, "csharp")
        ours, quick = run(PORT, files, extra, "port")
        # (what the port says it can't do yet is neither the same nor different: counted by itself)
        ahead = collections.Counter(m.group(1) for f in files for m in [re.search(r"(binding_.*_isn't_written_yet)", ours.get(f) or "")] if m)
        differ = [f for f in files if theirs.get(f) != ours.get(f) and "isn't_written_yet" not in (ours.get(f) or "")]
        wrong += len(differ)
        print(f"{system or 'syntax'}: {len(files)} files, {len(files) - len(differ) - sum(ahead.values())} the same{f', {sum(ahead.values())} not yet' if ahead else ''}, {len(differ)} differ (C# {slow:.1f} s, port {quick:.1f} s)")
        for why, n in ahead.most_common(12):
            print(f"  not yet: {n} {why.replace('_', ' ')}")
        # (what uses a compiled library is known to differ until the port reads .philib files: listed last)
        differ.sort(key=lambda f: (b"library" in open(f, "rb").read() or "library" in f, os.path.getsize(f)))
        for f in differ[:10]:
            print(f"  {f}")
        if differ:
            f = differ[0]
            print(f"  diff <({CSHARP} {f} {' '.join(extra)}) <({PORT} {f} {' '.join(extra)})")
    sys.exit(1 if wrong else 0)


main()
