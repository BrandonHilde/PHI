# PHI 1.5: PHI built by PHI

Begun 2026-12-22. PHI's compiler and its `phi` command become PHI programs, and building needs nothing from
anyone else.

**The order (the user's, 2026-12-22):** first every capability the port will need is added, with no change to the
syntax; then the features are frozen; then the compiler is written in PHI, compared with the C# all the way. It's
one release, 1.5, with the work on one branch (`phi-1.5`). The projects stay on 1.2.x until then, and are built with
both compilers as checks.

| Stage | |
|---|---|
| [1. The capabilities](#1-the-capabilities) | done, 2026-12-22 |
| [2. The freeze](#2-the-freeze) | since 2026-12-22 |
| [3. The port](#3-the-port) | done, 2026-12-23: it builds itself on macOS and Linux, and on a real Windows computer since 2026-12-27 |

## What 1.5 promises

Each of these is a check that passes or fails:

1. **No C# in the release.** `phi` is a program written in PHI.
2. **It builds itself.** `phi build` of PHI's own source, with 1.5's `phi`, gives the same `phi`, byte for byte.
3. **Nothing else to install.** On a Windows, Linux or Mac computer with none of NASM, .NET, Python or Apple's Command
   Line Tools, the `.zip` alone builds and runs a program, and builds `phi`.
4. **Nobody has to change anything.** Every program builds from the same source as with 1.2, and the PHI compiler gives
   it the same bytes as the C# one.

Not part of it: QEMU, which stands in for a computer when a kernel is tested; debuggers; the C libraries in `vendor/`;
and each system's own libraries (`kernel32.dll`, `libSystem`). **PHI building itself on PHI OS is 1.6** (see
[After 1.5](#after-15)).

## Where it starts

| What PHI borrows | For | Replaced by |
|---|---|---|
| NASM | all x86 code | `phiasm`: written, and the same bytes as NASM for 1,913 of 1,913 programs |
| .NET | the compiler, the command, the tests' programs | the port, below |
| Apple's clang, ld and codesign | assembling, linking and signing a Mac program | an ARM encoder and a writer of finished Mac programs (done: step **f**) |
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

What the port has to be written around, as neither is worth new syntax:

- **Methods inside methods.** The C# has some 2,300 that use the variables of the method they're in. PHI has none: they
  become methods of a struct that holds those variables.
- **Asking what kind a node is.** `if x is Player p` is a condition of its own in PHI. The C# tests a node's kind about
  1,300 times, often in the middle of a condition.
- **The editor's server never stops running**, and C# collects what it leaves. Each check can be a program of its own
  (`user.programs`), which gives everything back as it ends.

## 1. The capabilities

No syntax was changed for any of them. Every .NET call the compiler and the command make was listed, and this is what PHI
had nothing for. "Checked" says against what.

| | What | Checked |
|---|---|---|
| ✔ | **A `ref` to an interface** holds an object of any struct that has it, so a tree of many kinds of node can be linked; `is` and `when` on one; the same on a Mac, where a `when` on an interface wasn't possible | tests on every system |
| ✔ | **Starting programs:** `OS.Run`, `OS.Spawn`, `OS.Wait`, `OS.Kill`, and `user.programs` | itself, as other programs |
| ✔ | **Arguments one by one, the environment, folders:** `user.environment` | |
| ✔ | **Files, folders and paths:** `user.files`, `user.paths` | paths against .NET's: 1,892 cases on a Mac, 3,905 on Windows |
| ✔ | **Standard input and output as bytes, colours:** `user.console` | |
| ✔ | **Numbers as text and back, exactly:** `data.numbers` | .NET's, 163,379 cases with the next |
| ✔ | **128-bit whole numbers** (the binder's ranges use them): `data.wide` | .NET's |
| ✔ | **Text:** `data.buffer` (a `StringBuilder`), `user.strings` | |
| ✔ | **Stable sorting, sets:** `data.sort`, `data.set` | |
| ✔ | **JSON** for the editor's server: `data.json` | Python's, 4,040 documents |
| ✔ | **Maps and sets keyed by an object** (some 200 of the C#'s are): `Hash.Of` takes a `ref` | tests on every system; 2 million keys took under half .NET's time |
| ✔ | **Letters of every script**, as names can have them: `user.letters` | .NET's, for every character there is |
| ✔ | **Local time**, for the files in a disk image: `user.dates`, `data.zones` | Python's, 599 zones at 505 moments each |
| ✔ | **zlib and MD5**, for screenshots and `.pdb` files: `data.zlib`, `crypto.md5` | zlib's and hashlib's |
| ✔ | **The library inside `phi`:** as text in a module that's generated. All 1.6 MB of it builds in 3 s | read back whole |

PHI had the rest already: maps, threads, sockets, TLS with a server's side, SHA-256, a clock. The C#'s 80 or so regular
expressions are written out by hand as they're ported.

**The rehearsal** (2026-12-22): the C#'s lexer written in PHI with these, to find what was still missing. It gives the C#'s
tokens, places, values and messages for all 3,367 different `.phi` files on this Mac (4,425,196 tokens) and for 6,000 broken
at random, and is 2.2 times faster (286 ms against 634). A tree of 2.2 million nodes linked by refs to an interface is made
as fast as .NET makes one; walking it is about 3 times slower, as each step asks whether the node is still there, which
`unsafe` turns off. It found the need for `ref` keys, letters and local time. Two things for the port to know: an error's message
is a `Buffer` (it can have a zero in it), and a file that isn't UTF-8 is mended as .NET does before it's read.

**Bugs of 1.2.1's found on the way, and fixed:**

- for a struct with an interface, a `ref` never noticed that its object had been freed, and `free` of a `ptr<T>` or through
  a `ref` stopped the program;
- a digit of another script in a number (`٣`) stopped the compiler with an exception; a character past FFFF was two errors;
- the editor showed false errors for some modules in a git worktree or a submodule.

**For the release notes:** compiled libraries are version 1.5, so each is built again.

**Checked before the freeze (2026-12-22):**

- [x] a rehearsal: a piece of the compiler written with these, and thrown away, to find what's still missing
- [x] macOS: the whole suite, 269 of 269, on what was frozen; and the unit tests
- [x] Windows, in a virtual machine: the whole suite at both widths, with no failure that's PHI's own. It found one bug, a
      started program's settings, which is fixed
- [x] `phiasm` on Linux and Windows, 64 and 32 bits: the same as on a Mac for 160 sources in each of its three formats
- [x] PHI OS and Linux: the whole suite, before `ref` keys, `user.letters` and `user.dates` were added; what's new is tested on
      them, and the unit tests' snapshots say that no other program's code changed

**Left for real computers, before the release** (the user, 2026-12-22: "We can test on an actual linux and windows machine
later", "Just focus on macos first"):

- [x] the whole suite on a real Linux computer, and on PHI OS there: 2026-12-23 at f670996, on Fedora 42 (Core Ultra 9 185H),
      by the PHI `phi`: 270 of 270 for 64 bits, 265 of 265 for 32, 458 of 458 for PHI OS (one, `kernel32_threads`, at the
      second try: its speed check was too tight, with any compiler). 14,773 runs of 15 programs with threads: none wrong.
      The compiler for all five systems, made there by the 64-bit `phi` and by the 32-bit one, is the Mac's byte for byte.
      `compare.py`: 1,141 files on four systems, none differ. The ten libraries, and PHI OS's own tests and start.
      Building the compiler for 64-bit Linux: 9.7 s and 1,040 MB, where the C# takes 33.5 s (with `NASMENV=-O1`)
      That computer found that a library took more memory than with the C# `phi` (weblib 3.2 GB, the C# 2.0): the versions for
      all its systems were in memory together. Each is built by a `phi` of its own now, and it's 1.0 GB on the Mac, in the
      same time, for the same file. (On Linux the C#'s has no version for macOS, which it needs a Mac for: the PHI one has.)
- [x] windows on a Linux desktop (GNOME on Wayland), and sound that's heard: 2026-12-23, f670996. The window tests with their
      windows shown, a song, PHI Media with an MP4 and a WebM at 1080p30 (no picture skipped, 29 ms behind the sound at most),
      and PHI-IDE's four examples in QEMU. It found that a window was never told to draw itself again (fixed: a mistake
      from 1.0). Not tried: a scaled screen, and a long video
- [x] the whole suite on a real Windows computer: 2026-12-27 at e3c26ee, by the PHI `phi`: 289 of 289 for 64 bits, 286 of 286
      for 32. The compiler it builds there for Windows (both widths) and macOS is the Mac's byte for byte. It showed
      two places that knew only `/` between folders, where Windows has `\`, and reading on from them found three more: a program's
      errors named their file with its folder, and `phi check` and the editor gave false errors. All fixed
- [x] real Linux again, after the review's fixes: 2026-12-29 at e3c26ee: 287 of 287 for 64 bits, 281 of 281 for 32, and 422 of
      423 on PHI OS. The one was the test `mouse`, whose script could move the mouse too early (fixed). Every `phi` built there is
      the Mac's
- [x] **Windows Defender took `web_program` (32 bits) for malware** and wouldn't start it: a guess by machine learning
      (`Trojan:Win32/Wacatac`, `Program:Win32/Cayunamer`, each `!ml`), of 1.2.1's build of it too. With 1.5.0 on the real
      Windows PC it doesn't (2026-12-31, its signatures of that day), and names nothing else of PHI's
- [x] the release's zips, each on its own computer: 2026-12-31, packed at e6bafe2. Everything passes, and each builds all
      three `phi`s, the same files ([the notes](docs/releases/1.5.0.md#how-it-was-checked))

## 2. The freeze

**Frozen on 2026-12-22.** From then until 1.5, nothing is added to the language or its library, and the C# compiler changes only to fix a bug. If the
port can't go on without something, that's said, and the user decides.

## 3. The port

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
2. **The features are frozen** ([stage 2](#2-the-freeze)). A fix goes into the C#, and into the port in the same change once
   that part is ported.
3. **The compiler is written in the PHI of the freeze**, which the last C# `phi` builds. That `phi` is kept for good, so
   anyone can build it from what they've got.
4. **PHI can be released at any time.** The port is in `Compiler/phi/`, beside the C#, and nothing uses it unless asked.
5. **It builds for 32 bits too**, from the first day, so that PHI OS isn't a second port.

### The steps, each with its gate

A step is finished when its gate passes. Nothing is released between them.

| | Ported | Its gate |
|---|---|---|
| **a** | the lexer, the parser and the tree (5,024 lines) | the C#'s tree for every `.phi` file there is, and for files broken at random; no slower than the C# |
| **b** | the binder | the same names, types and storage, and every error and warning word for word |
| **c** | the intermediate form, then ARM | the same assembly for every macOS program: the snapshot builds, the tests, the code library's and PHI Media |
| **d** | the command, for macOS: building | the same finished programs. `PHI_COMPILER=phi` uses the port, and `both` compares, as `--assembler both` does. **From here PHI builds itself on a Mac** |
| **e** | x86; the other systems' building, disk images and `.pdb` files | the same assembly for the 5,403 snapshot builds, PHI OS and its browser, and the same finished files |
| **f** | ARM's instructions (146 of them) and a finished Mac program written directly, with its signature | the same, on a Mac, without Apple's tools |
| **g** | `phi test`, the editor's server, the fuzzers | the same results for the whole suite. What only the unit tests check becomes tests for `phi test` |
| **h** | nothing more: [it builds itself](#building-itself) | the three builds agree, on every system |

macOS comes first (the user, 2026-12-22), so ARM comes before x86: what's ported can be used and measured on the Mac it's
written on from step **d**.

After **a** it's plain what the rest will be like. If it went badly, that's the place to stop and think.

**Where it stands**

| | Passed | What was compared | Time |
|---|---|---|---|
| **a** | 2026-12-22 | the tree and messages of 12,578 files and of 32,000 broken ones; 6,537 whole programs for macOS, the tests and samples for PHI OS, Linux and Windows too, and 24,000 broken programs: all the same | 1.17 s for 6,714 files, 1.5 times faster than the C#; 1.09 s for 694 whole programs, 1.5 times faster |
| **b** | 2026-12-23 | what every name, call and expression in a program is, where everything is kept, and each error and warning word for word: 936 programs for each of the six systems, 1,709 more of the other projects, and made at random 31,000 that bind with something in them changed, 9,000 of expressions, 3,000 of declarations and 6,000 broken ones: all the same | 3.8 s for 938 programs, 2.5 times faster than the C#. For the port's own source, the largest, 0.34 s and 92 MB; the C#'s 1.94 s and 173 MB |
| **c** | 2026-12-23 | each method's intermediate form after each step over it (23,700 methods), and then the whole assembly, byte for byte: 303 of 303 macOS programs, 960 of 974 of PHI's own files and 1,560 of 1,709 of the other projects' (the rest use compiled libraries), 300 of 300 programs made at random, and 76 of 76 with `--debug` | the port's own source, 2.1 million lines of assembly: 6.1 s and 711 MB, 4.6 times faster than the C# (28.0 s and 1,320 MB) |
| **d** | 2026-12-23 | the finished programs: the macOS suite with every program built by both, 261 of 269 the same and passing (the 8 others use compiled libraries); `phi check` of 936 files and 2,758 broken ones, `phi fmt` of files as they are and with their layout spoiled, and 150 command lines with all they write, make and exit with. **It builds itself:** three builds, one from the next, are the same file, and so is one made by a `phi` with the optimiser off | building itself: 19.9 s and 754 MB, of which 13.5 s is clang's; the C# takes 38.3 s and 793 MB |
| **e** | 2026-12-23 | the assembly of every test and sample for all five x86 systems, then the finished files, assembled by the port itself against the C#'s with NASM: 718 of 718 for each system, disk images and all (what can't be the same is put aside: the time a file was made, on its disk). With `--debug`, the Windows programs and their `.pdb` files, 718 of 718. PHI OS whole, with its browser and 11 other programs, the same. Compiled libraries for all seven kinds of system, the tests' and the code library's | PHI OS, 1.2 million lines of assembly: 4.3 s; the C# with NASM takes 24 min 48 s. Each system's 718 builds: 11 to 22 s of work, where the C#'s are 267 to 575 s |
| **f** | 2026-12-23 | the assembler: 1.6 million instructions made at random, each spelled four ways, and 203 whole object files, byte for byte clang's. The linker: 182 programs byte for byte what Apple's makes, then the macOS suite with every program assembled and linked by both, 269 of 269 (what can't be the same is put aside: the UUID, and the version of a system library, which Apple's takes from its SDK), and 28 programs with C libraries (raylib, SDL3, SQLite, Lua, Vulkan and others). Apps signed as `codesign` signs them, byte for byte. 10,000 damaged object files: an error or a program, never a crash. The suite passes with no tool of Apple's to be found | building itself: 7.0 s, where the same `phi` with clang takes 22.8 s and the C# 44.7 s; weblib 5.4 s, 8 times faster than the C#; hello, 5 ms |
| **g** | 2026-12-23 | the suites run by the port's own `phi test`: macOS 271 of 271, PHI OS, in QEMU, and in Linux by the Linux `phi`s, 270 of 270 for 64 bits and 265 of 265 for 32; what it says of failures, listings, `--bench`, input scripts and screenshots, against the C#'s. The editor's server: 13,000 questions answered the same. The fuzzers: the same programs from the same seeds, on Linux and macOS, and what they say line for line. What only the unit tests checked is a test of any `phi` now: 547 programs and their messages, 99 and the assembly made of them, 23 layouts, 57 conversations with an editor, and the disks (`tests/phi_itself_program.phi`) | the macOS suite 62 s; the editor's server 132 MB where the C#'s has 1,585 MB; the fuzzers 7 to 50 times faster than the C#'s |
| **h** | so far on macOS and Linux | PHI's compiler, built by itself on the Mac three times over, is one file, and so is the one made by a `phi` with the optimiser off. The 64-bit Linux `phi`, in Linux, makes the compiler for all five systems byte for byte as the Mac does; the 32-bit one for the four x86 ones (for macOS it needs more memory than the 939 MB a 32-bit program gets in the emulator there). **Windows waits for a real computer** | the compiler (121,000 lines) on the M1 Mac: for macOS 10.4 s and 1.39 GB, 64-bit Linux 7.7 s and 1.07 GB, 32-bit Linux 3.9 s and 0.72 GB; the C# takes 75.6 s for macOS |

**Compiled libraries (`.philib`), of step e, for macOS: 2026-12-23.** The port uses them and builds them (`phi build x.phi --library
--target macos`). The same byte for byte: the tests' 10 libraries, and the code library's 10 (weblib's 21.8 MB in 17.4 s, 2.6
times faster than the C#; medialib's 10.3 MB in 10.0 s, 3 times). The same assembly: 107 of the code library's tests and 41
files of PHI Media, PHI OS and the test projects, each with the libraries compiled beside it. The macOS suite with every
program and library built by both: 269 of 269. Wrong, old and stale libraries, and 240 damaged at random, are answered in the same words.

**What a Mac program is made with (step f).** `phi` does it all itself: `Compiler/phi/assemble/` (ARM's instructions and the object
file), `mac/link.phi` (the program) and `mac/sign.phi` (its signature, and an app's). Apple's clang is used when it's asked for
(`--assembler clang`), for `--debug` (lldb, which that is for, comes with it), and when a program has what PHI's can't do: an
instruction it doesn't know in an `arm.` block, thread variables, or a C library that isn't a `.dylib`. `--assembler both`
compares them. How the assembler and the linker were compared: `tools/port/arm/README.md`.

**To build it and use it** (on a Mac, in the repository's folder):

```
phi run Compiler/phi/embed.phi --target macos                          # the library, written into Compiler/phi/inside.phi
phi build Compiler/phi/phi.phi --target macos -o build/port/self       # the phi command, build/port/self/phi
PHI_COMPILER=both PHI_SELF=build/port/self/phi phi test --target macos # the C# phi, with every program built by both and compared
```

On Linux and Windows it's the same with `--target linux64` or `windows64`, and with `NASMENV=-O1` set for the C# `phi`: NASM
takes more than ten minutes over a program of this size without it, and 10 s with it. The `phi` that's made needs no NASM.
(NASM before 3 writes some prefixes in the other order, `F3 66` for `rep movsw`: PHI's assembler does as NASM 3.02.)

`PHI_COMPILER` is `cs` (as it is without it), `phi` (the port builds) or `both`. The port is found by `PHI_SELF`, or as
`phi-self` beside `phi`.

`python3 tools/port/compare.py` compares the two (`--as macos,phios` for whole programs, `--bound all` for what
the binder makes of them, `--bound ir:built` for each method's intermediate form (`ir:` and a step over it), `--bound asm` for
a macOS program's assembly, `--code 300` for
programs made at random that bind, `--broken 8000 --seed 5` for broken files, `--bent` for programs with something in them changed,
`--time`). `tools/port/gen.py` makes both sides' dumpers from one table of the nodes' fields, `genir.py` those of the form.

**Mistakes in the C# that the port has found**, all of them in 1.2.1 as well, each fixed on this branch with a test:

- `phi` ended with a .NET exception at a use of a struct that takes types and has an error of syntax, at `ask who.name;`
  with `who` a `ref`, and at a constant that divides the least `int` by -1;
- `while each x in r.list` with `r` a `ref`, and one over what a method declared later gives, were refused;
- a `while each` or a name with a `ref` in it could take the wrong one of two variables of one name;
- a `ref` given to a `ptr` parameter pointed at the `ref` itself, with only a warning;
- text in an error message had its letters past ASCII garbled;
- a field reached through another class's `ref` (`Holder.said.count`, `said` a `ref`) was the `ref`'s own `count`, not its
  object's: what was stored there was lost without a word, and any other field was an unknown name;
- `phi` ended with a stack overflow or a .NET exception at structs that hold themselves by rows (`A grid[2][2];` in `A`),
  by each other in an array, or beside an array that grows: each is an error now;
- an error in a struct, after a field whose struct is another file's, named that other file;
- `phi check` of a program that its own module uses back said there were no errors, whatever was wrong in the module;
- `if walk.inner.held is Square s` through more than one `ref`, and `to is walk.child` with `child` a `ref`, were refused;
- `while each n in shelves:i.nodes`, with `shelves` an array of `ref`s and `nodes` too, was refused;
- `while each n in Later.list`, with `Later` a class declared after it (or in a module that uses this one back), was refused;
- `phi fmt` of a file with both ends of line in it moved the lines of an asm block, and left others where they were; and it
  went through a folder in the disk's order, not by name;
- beside an error of syntax, a mistake in what a struct that takes types was given was said once for each line of the struct,
  and not where it was used;
- a compiled library's interface left out an outside function's own name (`= 'symbol'`) and its `...`, so a program that
  called it from another file didn't link, or passed the rest wrongly;
- `phi` ended with a .NET exception at a damaged library with a size below zero in it;
- a zero byte in a file that isn't text went into the error message as itself;
- an object that a call gave and nothing kept (`call list.Make: 6;`) wasn't freed in an x86 program's own body, and nowhere
  for a call through an interface or a method value;
- a Mac program couldn't call a method that gives an object or a `ref` through an interface or a method value, as the
  others can;
- a fault inside one of phi's own routines in a Mac program named a line of another file;
- a character of a text in a list (`names:1:2`, `names` a `str names[]` or a parameter) stopped the program as out of range,
  wherever it was; of one in a struct's list, x86 didn't check it at all, and a Mac program couldn't have it;
- two structs compared in a 64-bit program, in a method the plain generator writes: the second one's address lost its upper
  half, so one on the stack stopped the program;
- `if (x & MASK) is 0` of an `i64` in 32-bit code, a pointer compared with an address of 2 GB or more or moved that far, and
  a pointer moved by a number and made a number on the left of another sum in 64-bit code, stopped `phi` with a .NET exception;
- `(-1) as ptr<u8>` in 64-bit x86 code was 4294967295 in a method the plain generator writes, and all of an address's bits in
  one the intermediate form takes; and `when` on a `ptr<u8>` was refused there;
- a call of an empty interface's method in an x86 program was 'memory that is not there', not the error that using an empty
  object is; a fault in `str s: number / 4;` said line 1; and a source line with `«` in it, in a method with variables in
  registers, stopped `phi`;
- the lines of a compiled library that are at one address could change places, so that an error there said a wrong one;
- a check of a module took a program that stopped before the module was looked at, or one for another system, as saying that
  the module is right; and of two files' mistakes at the same place one was said;
- a program with two of the library's modules for one system that call the same function of it (`LibC.ioctl`) was refused;
- an input script's `expect` was done before its line was, so that a reboot after it could cut the line short; and a program
  on PHI OS's disk had its kernel's modules in its listing by their whole path when `phi` was run from another folder;
- `phi lsp` gave a folder named `ü%41` the address of one named `üA`, said a closed file's error once for each open program
  that has it, and ended badly at a `Content-Length` that's no number;
- `phi profile` of a 64-bit Linux program, and where a stopped program's threads were, could be another place: the library's
  variables were taken for code;
- a kept disk (`--keep-disk`) with a folder that's inside itself, as a kernel under development can leave one, ended `phi`
  with a stack overflow;
- a kept disk whose partition table and boot sector contradict each other could end in .NET's own error;
- every program on a kept FAT32 disk was written again at each build, and said to be, whether it had changed or not;
- `phi load` of a kernel's own program (`server.rootfs/world.phi`) put what it built inside the kernel's folder, and the kernel
  couldn't be built any more;
- `phi fuzz` took a program that prints what it must and then ends badly as right; `phi serve --https` didn't work on a Mac;
- a Mac app (`--app`) of a program with a vendor library had it only beside the app, not in it, and didn't start;
- a `u32` of 2,147,483,648 or more was written out as a negative number in x86 code that the plain generator writes, when it was
  stored in a `str` with nothing joined to it (a declaration, an assignment, a call's result) or given to a `str` parameter. In
  every release from 1.0, and in the port, which had copied it: a card game written in PHI found it.

At each gate, time and memory are no more than the C#'s on the same work. Measured on the M1 Mac, 2026-12-23:

| | C# | PHI |
|---|---|---|
| checking `phiasm` | 2.3 s, 114 MB | 0.17 s, 40 MB |
| checking PHI Media with its six libraries | 4.4 s, 273 MB | 0.79 s, 221 MB |
| building PHI Media for 64-bit Linux | 24.7 s, 532 MB (with `NASMENV=-O1`; NASM's memory not counted) | 3.5 s, 569 MB |

**Then the release:** `phiasm` and the PHI `phi` in every `.zip`, used for all real work (PHI OS, the libraries, PHI Media)
before it's called 1.5. `docs/getting-started.md` still says to install NASM, as the C# `phi` needs it: that's changed with
the release. The C# is tagged, stays in the repository, and is compared with until 1.6. **It's released when**
the four promises pass on three real computers, one of each system, that have had nothing installed.

**Left as it is, for 1.6:**

- the least `i64` divided by -1 is itself when it's worked out while building, and stops the program when it runs;
- a method of a Mac program can have more variables than the stack holds (over 8 MB): the others say so when it's built, and
  it ends as "memory that is not there";
- `if x is Struct name` in a method leaves the whole method to the plain generator on x86.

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
| **The C# changes faster than the port follows.** There were four releases in a month | the freeze. It's the likeliest way for this to fail |
| **PHI turns out awkward for a compiler** | the rehearsal, and then step **a**, say so after 5,000 lines, not 60,000 |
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
