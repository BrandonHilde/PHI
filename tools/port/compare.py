"""The port (Compiler/phi) against the C# compiler: does it make the same of the same files?

    python3 tools/port/compare.py [FOLDER or FILE.phi or LIST.txt ...]      each file's tree and messages
        --as macos,phios,linux,linux64,windows,windows64    the whole program each file is, on these systems
        --broken COUNT [--seed N]       instead of the files, COUNT made from them with their tokens
                                        deleted, doubled, swapped, replaced or cut off
        --time                          how long each compiler takes to read them all
        --port-only                     don't build the C# side again

With no folder, it's the repository's own .phi files. It builds both sides first, in build/port. What
differs is listed, and `diff` of the two texts is one command away (it's shown). See SelfHostPlan.md.
"""
import argparse, os, random, re, subprocess, sys, time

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
    given.add_argument("--seed", type=int, default=1)
    given.add_argument("--time", action="store_true")
    given.add_argument("--port-only", action="store_true")
    args = given.parse_args()
    build(args.port_only)
    files = files_in(args.places)
    if args.broken:
        files = broken(files, args.broken, args.seed)
    if subprocess.run([CSHARP, "builtins"], capture_output=True).stdout != subprocess.run([PORT, "builtins"], capture_output=True).stdout:
        print("the built-ins' tables differ (dump builtins, treedump builtins)")
    wrong = 0
    for system in args.systems.split(",") if args.systems else [""]:
        extra = [system] if system else []
        if args.time:
            path = os.path.join(WORK, "time.txt")
            with open(path, "w") as f:
                f.write("".join(x + "\n" for x in files))
            for name, program in (("C#", CSHARP), ("port", PORT)):
                print(name, system, subprocess.run([program, path] + extra + ["time"], capture_output=True, text=True).stdout.strip().split("\n")[-1])
            continue
        theirs, slow = run(CSHARP, files, extra, "csharp")
        ours, quick = run(PORT, files, extra, "port")
        differ = [f for f in files if theirs.get(f) != ours.get(f)]
        wrong += len(differ)
        print(f"{system or 'syntax'}: {len(files)} files, {len(files) - len(differ)} the same (C# {slow:.1f} s, port {quick:.1f} s)")
        for f in sorted(differ, key=os.path.getsize)[:10]:
            print(f"  {f}")
        if differ:
            f = min(differ, key=os.path.getsize)
            print(f"  diff <({CSHARP} {f} {system}) <({PORT} {f} {system})")
    sys.exit(1 if wrong else 0)


main()
