# PHI 1.5: PHI built by PHI

A draft, 2026-12-22. PHI's compiler and its `phi` command become PHI programs, and building needs nothing from
anyone else.

## What 1.5 promises

Each of these is a check that passes or fails:

1. **No C# in the release.** `phi` is a program written in PHI.
2. **It builds itself.** `phi build` of PHI's own source, with 1.5's `phi`, gives the same `phi`, byte for byte.
3. **Nothing else to install.** On a Windows, Linux or Mac computer with none of NASM, .NET, Python or Apple's Command
   Line Tools, the `.zip` alone builds and runs a program, and builds `phi`.
4. **Nobody has to change anything.** Every program 1.4 builds, 1.5 builds to the same bytes.

Not part of it: QEMU, which stands in for a computer when a kernel is tested; debuggers; the C libraries in `vendor/`;
and each system's own libraries (`kernel32.dll`, `libSystem`). **PHI building itself on PHI OS is 1.6** (see
[After 1.5](#after-15)).

## Where it starts

| What PHI borrows | For | Replaced by |
|---|---|---|
| NASM | all x86 code | `phiasm`: written, and the same bytes as NASM for 1,913 of 1,913 programs |
| .NET | the compiler, the command, the tests' programs | the port, below |
| Apple's clang, ld and codesign | assembling, linking and signing a Mac program | an ARM encoder and a writer of finished Mac programs |
| Python | packing a release, bindings for C libraries | `phi` commands. Only PHI's own developers need them |

| Part of the C# | Lines |
|---|---|
| reading source: lexer, parser, tree, templates | 5,024 |
| meaning: binder, symbols, built-ins, compiled libraries, editor help | 12,017 |
| the intermediate form and its optimiser | 10,942 |
| x86 code | 15,234 |
| ARM code | 5,302 |
| the command: building, disk images, `.pdb` files | 4,609 |
| testing: `phi test`, QEMU, `compare`, `profile` | 4,882 |
| fuzzers | 4,880 |
| unit tests | 6,026 |

What makes it possible: there are over 320,000 lines of PHI already, among them a browser engine of 98,000. The C#
compiler gives the same assembly each time it's run, so the port can be held to its exact output, as `phiasm` was
to NASM's. `AsmSnapshotTests` already covers 5,403 builds.

What's in the way, checked on 2026-12-22:

- **Nothing built in starts another program on Linux, Windows or a Mac** (`OS.Run` is PHI OS's only). A program can
  still do it by calling the system itself: with 1.2.1, one that reads another's output and its exit code ran on a Mac
  (`posix_spawn`) and on 64-bit Linux (`fork` and `execve`), and one for Windows (`CreateProcessA`) builds but hasn't
  been run. So it's a library to write, not something that stops the port. `phi run` and `phi test` need it.
- **Methods inside methods.** The C# has some 2,300 that use the variables of the method they're in. PHI has none.
- **Asking what kind a node is.** `if x is Player p` has to be a condition of its own in PHI. The C# tests a node's
  kind about 1,300 times, often in the middle of a condition.
- **The editor's server never stops running**, and C# collects what it leaves. The port has to give back the memory of
  each check.

## How it's done

**Port it, don't redesign it.** File by file, with the same shape and the same names, giving the same output. Go did
this in its own 1.5, and TypeScript in its move to Go. A redesign has nothing to be compared with, and it would be two
hard projects at once. Ideas for a better compiler go on a list for 1.6.

**The C# compiler is the answer book.** It's made to write out what it has after each part, and the port has to write
the same:

| After | Compared |
|---|---|
| the lexer and parser | the tree |
| the binder | names, types, storage; and every error and warning, word for word |
| the intermediate form | its text, before and after optimising |
| code | the assembly |
| the command | the finished file |

So a mistake is found in the part that made it, by the first line that differs.

**The rules while it lasts:**

1. **The same output, and no improvements.** One that's needed goes into the C# first.
2. **The language is frozen** from 1.3 until 1.5. Libraries aren't, and neither are fixes. A fix goes into the C#, and
   into the port in the same change once that part is ported.
3. **The compiler is written in the PHI of the last release**, never in something only the next one has. Otherwise
   nobody can build it from what they've got.
4. **PHI can be released at any time.** The port is in `Compiler/phi/`, beside the C#, and nothing uses it unless asked.
5. **It builds for 32 bits too**, from the first day, so that PHI OS isn't a second port.
6. **A language feature is added for the port only when the lack of it has blocked real work three times** (the
   freeze's own rule), and in the C# compiler first, with its tests and documents.

## The releases

### 1.3: no NASM, and the trial

- `phiasm` in every `.zip`, and used unless `--assembler nasm` says otherwise. It's run on real Linux and Windows first.
- Starting a program from a program, on every system, and the rest of what the command needs from a system: each .NET
  call it makes, listed, with what PHI has for it.
- **The trial: the lexer, parser and tree in PHI** (5,024 lines). It reads every `.phi` file there is and writes the
  C#'s tree. This is the cheapest way to find out what the rest will be like.
- Whatever the trial shows the language needs, added. Then the freeze.

**Go on when** the trees are the same for every file and for files broken at random, reading is no slower than the C#'s,
and what hurt is written down. If it went badly, this is the place to stop and think: 1.3 is a good release without it.

### 1.4: both compilers

- The binder; the intermediate form; x86; the command; then ARM.
- For the Mac: ARM's instructions (146 of them), and a finished program written directly, with its signature. A linker
  isn't needed: a PHI program is one piece, and C libraries are loaded when it runs.
- The release's `phi` is still the C# one. `PHI_COMPILER=phi` uses the port, and `both` compares them and makes a
  difference an error, as `--assembler both` does.

**Go on when** all of these hold:

- the 5,403 snapshot builds, the code library, PHI OS, its browser and PHI Media have the same assembly from both;
- the same errors for every `.errors` test and for sources broken at random;
- it takes no more time or memory than the C# on the same work (today: 1.7 s and 109 MB for `phiasm`; 4.1 s and 260 MB to
  read and check PHI Media, on the M1 Mac; both to be measured again when the freeze starts);
- [the three builds](#building-itself) agree.

### 1.5: the port is PHI

- `phi test`, the fuzzers and the editor's server ported. What the unit tests check that nothing else does becomes tests
  for `phi test`.
- `phi` is the PHI one. The C# is tagged, stays in the repository, and is compared with until 1.6.
- A release candidate, used for all real work (PHI OS, the libraries, PHI Media) before it's called 1.5.

**Release when** the four promises pass on three real computers, one of each system, that have had nothing installed.

## Building itself

A compiler that builds itself can hide its own mistakes, so it's built more than one way:

1. The C# `phi` builds PHI's source: **A**. A builds it again: **B**. B builds it again: **C**. All three are the same file.
2. **A with the optimiser off** (`PHI_OPT_OFF`) is slower and has other code in it, and has to build the same B. If it
   doesn't, the optimiser has broken the compiler.
3. **Each system builds all three systems' `phi`**, and they agree whichever built them.

These run for every change to the compiler once the port is whole.

**Starting from nothing.** Each release is built by the one before. The last C# `phi` is kept, with its source, as the
first link: anyone can start there and build forward. Each release's notes say which `phi` built it and what its files'
SHA-256s are.

## What could go wrong

| | What's done about it |
|---|---|
| **The C# changes faster than the port follows.** There were four releases in a month | the freeze, and rule 2. It's the likeliest way for this to fail |
| **PHI turns out awkward for a compiler** | the trial says so after 5,000 lines, not 60,000 |
| **Something is wrong in both compilers, or in the one that built the other** | the programs' own tests still run, on every system, as well as the comparison |
| **A bad release can't build its own fix** | the last C# `phi` and the last release's both build it |
| **It's slower, or it fills memory** | measured at each gate, on the largest programs, and not at the end |
| **Windows' Defender takes it for something harmful.** It has before | the release candidate runs on the real PC, for days |
| **The Mac's part takes too long** | it's what's given up first: `phi` would be PHI's own, and use clang on a Mac as it does now |

If time runs short, what goes is the Mac's assembler and then the fuzzers. The gates stay.

## After 1.5

- **1.6: PHI OS builds PHI.** It needs long file names (it has 8.3), room for a larger program (16 MB with its variables
  today), and a good deal of memory.
- What waited for the freeze: checked overflow, and the list of improvements to the compiler.
- The C# compiler leaves the tests.
