# PHI Roadmap: From Bootloader to Operating System

PHI's goal is to be a language with everything needed to build an operating system:
booting, drivers, memory, storage, and processes. These are built into the language and
its standard library, so writing an OS feels like writing an app.

This plan covers the **basics**: a 32-bit x86 OS that boots, handles interrupts, manages
memory, reads files from a disk, runs several programs, and has a shell. It is all written
in PHI and runs in QEMU.

---

## The language is frozen (from 2026-11-14, the user's choice)

**The freeze was lifted on 2026-11-15, by the user,** with every condition below met (the speed bar, struct layout by one rule, the older containers gone and weblib's hand-made ones ported or kept on purpose). New syntax is open again; what was written down for after it is in "For after the freeze".

**The pre-release plan.** Before 0.1.0 is released and until PHI is solid and fast enough
to stand beside the languages it competes with, nothing new is added to the core language.
The work is to find out whether the language as it is holds up, and to make what's there
better: testing it to its limits, and making the code it writes faster. The libraries
aren't frozen.

**Frozen:** new keywords, new operators, new kinds of statement, new kinds of type.

**Not frozen:**
- anything that's wrong, and what the compiler says when a program is;
- a feature working somewhere it's refused today, with nothing new to write (`if text has
  c when ...`, which looks through arrays only; `while each` over text written in place,
  which 64-bit code can't index);
- the code the compiler writes: an intermediate form, optimising, the backends;
- the standard library and the code libraries (`List.SortBy`, putting characters into a
  `str` and taking them out, and whatever else they need that the language already says).

**Settled before it began, so nothing is half in:**
- `dec` and `fin` were type names kept for exact decimal numbers. PHI's numbers are its
  whole ones to `i64` and its floating ones to `f64` (the user: "i remember deciding on
  i64 and f64 instead"), so they're gone, and are names like any other. Test
  `dec_fin_names`.
- A call's new object is stored before it's used (`new Point p: (Make: 4);`, not `(Make:
  4).x`): every object has a name, and where it lives and is freed can be read. A call's
  pointer and its text are used where they are (`(Home).x`, `(Name).len`), as before.
- No power operator, no closures, no type for a value that may not be there, and a call
  of a method that takes types always names them: each decided, with why, where it's
  described below.

**For after the freeze** (written down as they come up, not acted on; one that blocks real
work three times is a finding to bring to the user):
- a program stating its stack's size: done 2026-11-15, as C# and Rust do it, with nothing
  new to write (below, "Stack sizes");
- vector types (`f32x4` and the like, from `PerformanceStrategy.md`): to discuss;
- not wanted, the user's choice on 2026-11-15, since PHI, PHI-OS and the code libraries
  were all written without needing them: a method value whose method takes an array; a
  call's new object used where it is (`(Make: 4).x`, against every object having a name);
  a method's types worked out from what it's given (`Lists.Largest: scores`, against a
  call naming its types). Brought back only if real code keeps running into them.

**What ends it:** the user being convinced the language is solid and fast enough. What
would show that, to be made exact as the work goes: the older `Map`, `memory.list` and
`KeyedMap` gone, and every hand-made container in weblib either moved to the containers
that take types or kept on purpose, with why written beside it, its tests passing and
nothing above having blocked it (reworded 2026-11-15, the user's choice: a library with
its own arenas, slabs and collector has containers shaped for them, as a browser's do; the
generic ones are managed, freed with their owner, and fit where PHI owns the memory); the benchmarks in `bench/` taking no
longer than C#'s together, and none more than 1.3 times its own (the user's choice of bar,
2026-11-14, when they were 1.53 times C#'s; the plan for getting there, an optimiser of
PHI's own, is in `PerformanceStrategy.md`, kept beside this repository: **met 2026-11-15**,
0.98 times C#'s together and `lists` the most at 1.26, in `bench/RESULTS.md`). The tests
on Windows and on a Mac were part of it until 2026-11-15, when the user took them out of
the freeze ("lift the feature freeze as soon as we can... I will handle that later"): they
still come before 0.1.0 is tagged, not before the freeze ends. Also before it ends, by the
user's choice that day: struct layout by one rule (below, "Atomics and struct layout").

---

## Ground rules

- **QEMU is the only target for now.** We only support the hardware QEMU emulates by
  default (i440FX machine, PS/2 keyboard and mouse, VGA, PIT timer, IDE disk, COM1 serial),
  plus an RTL8139 network card and an AC'97 sound card.
  Real hardware, UEFI and USB come later.
- **x86 first.** ARM and 64-bit are later work (see [Later](#later)).
- **Every phase ends with a demo that boots in QEMU** and an automated test that checks it.
- **Existing programs keep working.** `hello.phi`, `code.phi` and `arcade.phi` become
  regression tests. If a change breaks Pong, the change isn't done.

---

## Where we are today

| Area | Status |
|---|---|
| Translator | Hand-written character-by-character parser (`Translator.cs`) → `PhiClass` model → assembly pasted from string templates (`ASMx86_16BIT.cs`, `TranslateToX86.cs`) |
| CPU mode | 16-bit real mode only |
| Boot | Boot sector (`Bootloader`) loads a fixed **6 sectors** (hard-coded) and jumps to sector two |
| Built-ins | `log`, `ask`, wait for key, keyboard and timer interrupts, PS/2 mouse, VGA mode 13h pixels and rectangles |
| Language | Classes with a base (`phi.Name:Base`), typed variables (`str int bln byt dec var`), `call`, `call x is Y`, loops, `if`, math expressions, `asm.` blocks |
| Build | `ConvertFile` prompts for a file → `phi.ASM` → `buildSingleASM.bat` (nasm + qemu) |
| Tests | None |

**The main limitation:** `log`, `ask` and the disk read all call BIOS interrupts
(`int 0x10`, `int 0x13`, `int 0x16`). BIOS calls only work in 16-bit real mode, which
also limits us to about 1 MB of memory and has no memory protection. A real OS has to
run in 32-bit protected mode, and every built-in has to be rewritten to talk to the
hardware directly. Most of this plan follows from that.

---

## Overview of phases

| # | Phase | Demo at the end |
|---|---|---|
| 0 | Foundations: tooling, tests, serial debugging | `phi run hello.phi` boots, and a test checks the output automatically |
| 1 | Compiler rebuild: lexer → AST → code generator | All current samples produce working output from the new compiler |
| 2 | Systems-language features | A PHI-only VGA text driver, with no `asm.` blocks |
| 3 | Boot into 32-bit protected mode | "Hello from 32-bit PHI" printed by a PHI kernel |
| 4 | Interrupts and core drivers | Typing on screen, a ticking clock, a mouse cursor, panic screens |
| 5 | Memory management | `new`/`free` work, paging is on, and a page fault shows a clean error |
| 6 | Storage and file system | `cat readme.txt` reads a file from the disk image |
| 7 | Processes and multitasking | Two programs run at once; a crash in one doesn't take down the kernel |
| 8 | Shell and userland | An interactive shell that runs programs from disk |

Phases 0 and 1 are the most important. Everything after them is much easier with a real
compiler and an automated test loop.

---

## Phase 0: Foundations

Goal: one command to build and run, and a way to test automatically.

1. **Repo hygiene.** Add a `.gitignore` for `bin/`, `obj/` and `.vs/`, and remove those
   from git (`git rm -r --cached`). Remove the unused root `package.json`.
2. **A real CLI.** Turn `ConvertFile` into a `phi` command:
   - `phi build file.phi -o os.img` compiles, runs nasm, and builds the disk image
   - `phi run file.phi` builds and then starts QEMU
   - `phi test` runs the test suite

   The CLI calls `nasm` and `qemu-system-i386` itself, which replaces the `.bat` files.
3. **Disk image instead of a floppy.** Boot with `-drive file=os.img,format=raw` (an IDE
   hard disk). Phase 6 needs this anyway.
4. **Serial debug output.** Add a built-in `debug 'text';` that writes to COM1 (port
   `0x3F8`). Run QEMU with `-serial stdio`. This is the most useful debugging tool in OS
   development: the screen can be broken and you still see output.
5. **Automated QEMU tests.**
   - Add QEMU's `isa-debug-exit` device (`-device isa-debug-exit,iobase=0xf4,iosize=0x04`),
     so PHI code can end the VM with a pass/fail exit code.
   - Each test is a `.phi` file plus an `.expected` file containing the serial output.
     `phi test` boots each one headless (`-display none`), with a timeout, and compares
     the output.
6. **Debugger support.** Document `phi run --debug`, which starts QEMU with `-s -S` so
   you can attach `gdb` and step through the generated assembly. Also document
   `-d int,cpu_reset` for tracking down triple faults.

**Done when:** `phi test` boots `hello.phi` headless, checks its serial output, and passes.

**Status: done (2026-10-06).**
- [x] `.gitignore`; `bin/`, `obj/` and `.vs/` untracked; root `package.json` removed
- [x] `phi build | run | test` CLI in `Compiler/Phi.Cli` (assembles each class separately and joins them into a raw disk image)
- [x] Boots as an IDE hard disk (`-drive ...,if=ide`) with `isa-debug-exit` and `-no-reboot`
- [x] `log` also writes to COM1, so every program's output is testable
- [x] Test runner: `tests/*.phi` + `.expected`
- [x] `phi run --debug`: QEMU waits for gdb on `:1234` and logs interrupts and resets
- [x] The `debug` (serial only) and `exit` statements were added in Phase 1, with the new parser
- Fixed along the way: `while` loops were missing a `ret` and fell through into the data after them.

---

## Phase 1: Compiler rebuild

Goal: replace the character-by-character parser with a standard compiler pipeline that
can grow. Do this **before** adding more features, because every feature after this
point would otherwise have to be written twice.

```
source.phi → Lexer → tokens → Parser → AST → Checker → Code generator → .asm
```

1. **Lexer.** Converts source into tokens (`Identifier`, `Number`, `String`, `Colon`,
   `Semicolon`, `LBrace`, keywords like `log`, `call`, `if`, `while`, ...). Each token
   records its line and column, so errors can say `hello.phi:12:5: expected ';'`.
2. **Parser → AST.** A recursive-descent parser that produces syntax-tree nodes:
   `ClassDecl`, `VarDecl`, `MethodDecl`, `CallStmt`, `IfStmt`, `WhileStmt`, `AsmBlock`,
   `BinaryExpr`, and so on. Use precedence climbing for math expressions; this replaces
   the current `GetEnclosingDepth` approach.
3. **Checker.** Resolves names and types, and reports undefined variables, type
   mismatches and calls to unknown built-ins.
4. **Code generator.** Walks the AST and emits assembly. Keep the backend behind an
   interface so we can have more than one:
   - `X86_16Backend`: the existing real-mode output (used for boot stage 1 and the old demos)
   - `X86_32Backend`: the main target from Phase 3 onward
5. **Built-in library as PHI and `.asm` files.** Move the routines out of C# string
   lists (`ASMx86_16BIT.cs`) into real files under `lib/`. Include a file only when the
   program uses it, which the "Fixed Includes" work already started.
6. **Compiler unit tests.** Use xUnit tests for the lexer, parser and checker, plus
   "golden file" tests that compare generated `.asm` against a known-good copy.

**Done when:** `hello.phi`, `code.phi` and `arcade.phi` compile with the new pipeline and
pass their QEMU tests, and the old `Translator.cs` is deleted.

**Status: done (2026-10-06).** The language as implemented is documented in
[docs/language.md](docs/language.md).
- [x] Lexer, parser (with error recovery), binder and x86-16 code generator in `Compiler/Phi.Compiler`;
  errors have file, line and column
- [x] Accepts the current syntax: classes, all variable forms and arrays, `log`/`ask`/`call`,
  `if`/`elif`/`else`, both `while` forms, `is`/`++`/`--`/`**`/`//`/`%%`, methods with defaults and
  `[end: value]`, events, `asm.` blocks with `{var}`
- [x] `if` and `while` compile to jumps (the old ones recursed once per loop iteration), math runs
  at run time, strings compare and copy, numbers convert to text, `x.len`
- [x] New statements from Phase 0: `debug` (serial only) and `exit` (QEMU `isa-debug-exit`)
- [x] Library moved to `lib/x86_16/*.asm`, embedded in the compiler; each file says what it provides
  and requires, and only what a program uses is included
- [x] The build assembles the kernel first and passes its size to the boot sector, which loads it with
  an LBA disk read (replaces the hard-coded 6 sectors)
- [x] 55 xUnit tests (lexer, parser, binder, errors, samples) and 23 QEMU tests, including scripted
  keyboard and mouse input (`NAME.input`) and expected compile errors (`NAME.errors`)
- [x] Old translator and `ConvertFile` deleted; samples moved to `samples/`, `arcade.phi` ported to
  the `Bootloader`/`OS` names
- Differs from the plan:
  - There is one generator class, not a backend interface. The interface will be easier to get right
    once the 32-bit backend (Phase 3) exists to compare against.
  - Behavior tests in QEMU instead of golden `.asm` files. Golden files break on every harmless change
    to the output; checking what the program does catches the bugs that matter.
  - `code.phi` is a syntax showcase with no `Bootloader` class, so the test only checks that it parses.
  - Pong (`arcade.phi`) was checked by hand (screenshots with scripted keys); it has no automated test.
- Bugs fixed in the ported library: the mouse misread movements over 127 pixels (9-bit values),
  drawing wrote past the 64 KB segment limit (it only worked because QEMU doesn't enforce it), and
  interrupt handlers didn't save registers.

---

## Phase 2: Systems-language features

Goal: give PHI what it needs to write drivers and kernel code **in PHI**, not only in
`asm.` blocks. Syntax below is a proposal in the style of `TheoryTwo.md`; adjust freely.

| Feature | Why an OS needs it | Possible syntax |
|---|---|---|
| Functions with parameters and return values | Everything | `[Add: int a, int b] ... [end: a + b]` |
| Fixed-size integer types | Hardware registers have exact sizes | `u8 u16 u32 i32` (existing `byt`/`int` become aliases) |
| Constants | Port numbers, magic values | `const u16 COM1: 0x3F8;` |
| Pointers and addresses | Video memory, page tables, buffers | `ptr<u16> vga: 0xB8000;` then `vga[i] = c;` |
| Structs | Page entries, file headers, task records | `struct Task { u32 esp; u32 id; }` |
| Arrays and indexing | Buffers, tables | `u8 buf[512];` |
| Port I/O intrinsics | Talking to devices | `out COM1, b;` / `u8 s: in 0x64;` |
| Interrupt handler functions | Keyboard, timer, faults | `[isr KeyboardHandler] ... [end]` (saves registers, sends EOI, uses `iret`) |
| Volatile memory access | Device memory must not be cached in registers | `volatile ptr<u8> ...` |
| Bitwise operators | Flags, masks | `& \| ^ ~ << >>` |
| Multiple files and imports | A kernel is many files | `use drivers.keyboard;` |
| Sections and placement | Put code and data at the right address | `@section boot`, `@org 0x7C00` |

Keep `asm.` blocks for anything PHI can't express yet. For the planned "optional memory
safety", start simple: bounds-checked arrays by default, with an `unsafe` block for raw
pointer work. Unsafe code is what most drivers need, so design it in now instead of
adding it later.

**Done when:** a VGA text-mode driver (`print`, `clear`, scrolling) is written entirely
in PHI and passes a test.

**Status: done (2026-10-06).** See [docs/language.md](docs/language.md) for the details.
- [x] Sized integers `u8 u16 u32 i8 i16 i32` (`int` = `i32`, `byt` = `u8`); math is unsigned when
  either side is `u32` or a pointer; literals above `int` range are `u32`
- [x] `const`, usable in array sizes, other constants and `asm.` blocks
- [x] Pointers: `ptr<T>`, indexing (`vga:i`), `addr x`, `addr Method`; reach anything below 1 MB
  through `fs`; a `str` passes as a `ptr<u8>`
- [x] Structs: `struct.Name { ... }`, packed, nested, with field arrays and self-pointers;
  `t.field`, `tasks:i.field`, `p:0.field`
- [x] Bitwise `& | ^ ~` and shifts `<< >>` (`<<`/`>>` no longer mean `<=`/`>=`); bitwise binds
  tighter than comparisons; chained comparisons are an error
- [x] Ports: `out`/`outw`/`outd` statements, `in`/`inw`/`ind` expressions
- [x] Interrupt handlers: `[isr Name]` plus `OS.SetInterruptHandler`, `OS.EndOfInterrupt`,
  `OS.UnmaskIrq`/`MaskIrq`, `OS.EnableInterrupts`/`DisableInterrupts`
- [x] Bounds checks on array and `str` indexes (run time, or build time for constant indexes);
  `unsafe ... ;;` turns them off
- [x] `use path.to.file;` with a standard library in `lib/phi/` (embedded in the compiler)
- [x] `lib/phi/drivers/vga_text.phi`: a VGA text driver in PHI with no `asm.` (print, numbers,
  colors, scrolling, hardware cursor), checked by reading video memory back in `tests/vga_text.phi`
- Differs from the plan:
  - `volatile` isn't needed: generated code never keeps values in registers between statements.
    It will come back when the code generator starts optimizing.
  - `@section` / `@org` placement moved to Phase 3, where the 32-bit kernel and its memory
    layout are designed.
  - Pointer arithmetic is in bytes (`p++ 2` moves two bytes), not elements as in C. It's simpler
    to reason about for hardware work; revisit if it proves error-prone.

---

## Phase 3: Boot into 32-bit protected mode

Goal: a two-stage boot that ends in a PHI kernel running in 32-bit mode.

**Stage 1: boot sector (16-bit, 512 bytes, at `0x7C00`).**
- Set up segments and the stack.
- Load the stage 2 loader and the kernel from disk (`int 0x13`, LBA extensions). The
  compiler **calculates the sector count** instead of the hard-coded 6.

**Stage 2: loader (still 16-bit, while BIOS is still available).**
- Get the memory map with `int 0x15, eax=0xE820` and save it for the kernel. This is the
  last chance to use the BIOS.
- Optionally set the video mode.
- Enable the A20 line.
- Load a GDT (flat code and data segments) and switch to protected mode (`cr0.PE = 1`).
- Far jump to the 32-bit kernel entry point and pass a `BootInfo` struct (memory map,
  boot drive, video info).

**Kernel entry (32-bit PHI).** Set up the stack and call the PHI `phi.Kernel:OS` main
method.

In PHI, `Bootloader` stays a built-in base class. Most users never write a bootloader:
they write `phi.MyOS:Kernel` and the compiler adds the standard stage 1 and stage 2. The
memory layout (load addresses, stack location) is documented in `docs/memory-map.md`.

**Done when:** QEMU shows "Hello from 32-bit PHI" written straight to VGA memory at
`0xB8000`, and the serial test passes.

**Status: done (2026-10-06).** See [docs/memory-map.md](docs/memory-map.md).
- [x] `phi.Name:Kernel` classes compile to a 32-bit protected-mode kernel at `0x10000`
  (up to 512 KB); `bits 32` code generation shares one generator with 16-bit mode
- [x] Standard stage 1 (boot sector) and stage 2 (loader) in `lib/boot/`: the kernel is loaded in
  32 KB reads, the E820 memory map and cursor go to BootInfo at `0x9000`, then fast A20, a flat GDT,
  protected mode, `esp = 0x9F000`, `ebx` = BootInfo
- [x] The build calculates the sector counts for every stage
- [x] 32-bit library `lib/x86_32/`: `log` writes to VGA memory (continuing below the BIOS text,
  scrolling, hardware cursor) and COM1; strings, numbers and bounds errors work as in 16-bit
- [x] `use boot.info;` gives typed access to BootInfo and the memory map
- [x] `phi.Name:Library` classes join whichever kind of program uses them; the VGA driver is one
- [x] Tests made only of `:Library` classes run twice, as a 16-bit program and as a 32-bit kernel:
  15 tests check both code generators against the same expected output
- [x] `samples/kernel.phi`: a 32-bit kernel that prints the memory map with the VGA driver
- Differs from the plan:
  - Users don't write a stage 1 for 32-bit kernels; a program is either a 16-bit program with its
    own boot sector or a 32-bit kernel with PHI's loader. Custom loaders can come later.
  - The kernel is loaded below 1 MB (`0x10000`) instead of at 1 MB, so the real-mode loader can
    place it directly; 512 KB is plenty until paging (Phase 5) can move things around.
  - The BIOS built-ins (keyboard, mouse, timer, drawing) aren't available in 32-bit kernels yet;
    their protected-mode versions are Phase 4.

---

## Phase 4: Interrupts and core drivers

Goal: the kernel reacts to hardware and handles CPU errors instead of rebooting.

1. **IDT.** Set up the Interrupt Descriptor Table with 256 entries.
2. **CPU exceptions (0–31).** Show a panic screen with the exception name, error code,
   `EIP` and registers, and also send it to serial. Without this, every bug is a silent
   triple fault.
3. **PIC.** Remap the 8259 PIC to interrupts 32–47 so hardware interrupts don't collide
   with CPU exceptions, and add EOI handling.
4. **Drivers.** Port the existing 16-bit work to 32-bit, now written in PHI:
   - **PIT timer:** a tick counter, `Timer.Sleep(ms)`, and uptime
   - **PS/2 keyboard:** scancode → key translation, a key buffer, `Keyboard.GetKey()`,
     `IsKeyDown` (replaces BIOS `int 0x16`)
   - **PS/2 mouse:** reuse the current driver's logic (`OS_SetupMouse`, packet parsing)
   - **VGA text console:** from Phase 2, plus a cursor
   - **Serial:** from Phase 0, now interrupt-driven
   - **CMOS RTC:** date and time
5. **Rewrite the built-ins.** `log` and `ask` now use the console and keyboard drivers
   instead of the BIOS, so PHI programs don't change.

**Done when:** you can type text and see it on screen, a clock ticks in the corner, and
a test that divides by zero shows a panic screen instead of rebooting.

**Status: done (2026-10-06).** Demo: `phi run samples/terminal.phi`.
- [x] IDT with 256 gates, built at startup in every 32-bit kernel (`lib/x86_32/interrupts.asm`)
- [x] Panic screen for exceptions 0-31: name, number, error code, `eip`, `cr2` for page faults,
  all registers; red screen and COM1
- [x] PIC remapped to vectors 32-47, all IRQs masked until a driver unmasks one; the shared IRQ
  handler sends end-of-interrupt
- [x] `OS.SetIrqHandler` (an ordinary method per IRQ), `OS.SetInterruptHandler` (an `[isr]` gate,
  also for software interrupts), mask/unmask, enable/disable
- [x] Drivers for 32-bit kernels behind the same built-ins as 16-bit programs, so programs don't
  change: PIT timer at 1000 Hz (`[OS.TimerEvent]` still 60 Hz; new `OS.GetTicks`, `OS.Sleep`),
  PS/2 keyboard with Shift and a key buffer (`OS.ReadKey`, `OS.KeyAvailable`), PS/2 mouse
- [x] `ask` and `Bootloader.WaitForKeyPress` work in kernels through the keyboard driver; the console
  handles backspace
- [x] CMOS clock driver written in PHI: `lib/phi/drivers/rtc.phi` (works in both kinds of program)
- [x] The keyboard, timer, mouse, `ask` and clock tests run in both modes; new tests for both panic
  paths (divide error, general protection fault with its error code), `[isr]` software interrupts,
  IRQ handlers, and `Sleep`/`GetTicks`
- Differs from the plan:
  - The timer, keyboard and mouse drivers are assembly, not PHI: they keep the built-in names
    16-bit programs already use, and `ask` needs them from library code. The clock driver shows
    a driver can be written in PHI.
  - Serial output still polls rather than using interrupts: nothing needs buffered serial yet.
  - Graphics (`DrawRectangle`) isn't available in kernels: setting the video mode needs the BIOS.
    It comes with the framebuffer work in [Later](#later).

---

## Phase 5: Memory management

Goal: the kernel knows what memory it has and can allocate it safely.

1. **Physical memory manager.** Read the E820 map from `BootInfo` and track free 4 KB
   frames with a bitmap. Provide `Memory.AllocFrame()` and `Memory.FreeFrame()`.
2. **Paging.** Identity-map the kernel, turn on paging (`cr3`, `cr0.PG`), and handle page
   faults (exception 14) with a clear message that includes the address from `cr2`.
3. **Kernel heap.** A simple allocator (first-fit free list, or a bump allocator first)
   with `Memory.Alloc(size)` and `Memory.Free(p)`.
4. **Language support.** `new`/`free` (or `alloc`), and dynamic strings and lists built
   on the heap. The "prep for memory allocation" work connects here.
5. **Optional safety.** In safe code, check array bounds and null pointers, and report
   them through the panic screen.

**Done when:** a test allocates and frees thousands of objects without leaking frames,
and a deliberate bad pointer shows a page-fault message.

**Status: done (2026-10-06).** All of it is written in PHI, in `lib/phi/memory/`.
- [x] `memory.frames`: bitmap frame allocator from the E820 map (`Alloc`, `AllocContiguous`, `Free`),
  with everything below 1 MB reserved
- [x] `memory.paging`: identity paging (4 KB pages for the first 4 MB, 4 MB pages for the rest),
  page 0 unmapped as a null guard, nothing mapped past RAM; only switching it on is an `asm.` block
- [x] `memory.heap`: first-fit heap with splitting, merging of free neighbors, zeroed allocations,
  and detection of bad or double frees
- [x] `new T`, `new T[n]` and `free p;` in the language; a kernel that uses them gets the memory
  library automatically
- [x] `memory.list`: a growable list on the heap, with checked indexes
- [x] Null pointers and addresses past RAM are page faults on the panic screen, with the address
- [x] Tests: frames (1000 allocations, contiguous runs, nothing leaked), heap (5000 objects, merging,
  zeroing, out-of-memory), paging (on, high memory works), null and bad pointers, lists
- Differs from the plan:
  - Null-pointer safety comes from the unmapped page 0 rather than a check before every pointer
    use: it costs nothing and catches the same mistakes (plus any small offset from null).
  - Dynamic strings aren't done; `memory.list` covers growable data for now. Strings that grow
    want proper value semantics, which is a bigger language change.

---

## Phase 6: Storage and file system

Goal: read and write files on the QEMU disk.

1. **ATA PIO driver.** Read and write sectors on the primary IDE disk (ports
   `0x1F0`–`0x1F7`). QEMU supports this by default. Polling is fine; interrupts can come
   later.
2. **Block device layer.** A small interface (`ReadBlock`, `WriteBlock`), so file systems
   don't depend on ATA directly.
3. **File system.** Pick one:
   - **Recommended: FAT16.** It's documented, and you can inspect images from Windows or
     with `mtools`, which helps a lot with debugging.
   - Alternatively, a custom **PHIFS** (a flat directory plus a list of contiguous
     blocks). It's easier to write but has no outside tools.
4. **VFS.** `File.Open`, `Read`, `Write`, `Close`, and `Dir.List`, with mount points so
   more file systems can be added later.
5. **Image builder.** `phi build` makes the disk image: boot sector, then loader and
   kernel, then a file system partition containing everything under `rootfs/`.

**Done when:** the kernel lists the root directory and prints `readme.txt` from the disk
image at boot.

**Status: done (2026-10-06).** Demo: `phi run samples/terminal.phi` (`ls`, `cat docs/phi.txt`).
- [x] `drivers.ata`: IDE PIO driver in PHI, 28-bit LBA, read and write (with cache flush), works
  in both kinds of program
- [x] `drivers.disk`: block layer that finds the FAT partition in the partition table; sector numbers
  are relative to it and checked against its size
- [x] `fs.fat16` in PHI: mount, read files (any size, partial reads), list folders, create and replace
  files, delete, free-space count; paths with folders and 8.3 names; the FAT is kept in memory and
  both copies are written back
- [x] `phi build` adds a 16 MB FAT16 partition at sector 2048 to every 32-bit image, filled from
  `NAME.rootfs/` or `rootfs/`; names that aren't 8.3 are build errors
- [x] `log` prints a `ptr<u8>` as text
- [x] Tests: raw sectors in both modes, the file system end to end (read, nested folders, three-cluster
  files, write, replace, delete, space reclaimed), and C# tests that read the built partition back
- Differs from the plan:
  - No VFS layer or mount points yet: with one file system, a `Fat` class with paths is simpler.
    A VFS is worth adding when there is a second file system (or devices as files).
  - No long file names, and folders don't grow when they fill up.
  - FAT16 was the recommended option, so there's no PHIFS.

---

## Phase 7: Processes and multitasking

Goal: several programs run at once and are isolated from each other.

1. **Kernel threads.** A task struct (registers, stack, state), a context switch written
   in `asm.` or as a PHI intrinsic, and a round-robin scheduler driven by the PIT timer.
2. **User mode (ring 3).** Add user code and data segments to the GDT, set up a TSS for
   kernel stack switching, and give each process its own page directory.
3. **System calls.** Use `int 0x80` with a syscall number in `eax`. Start with `exit`,
   `write`, `read`, `open`, `close`, `sleep`, `getpid`, `spawn`, and `wait`.
4. **Program loading.** Start with flat binaries at a fixed address, then move to ELF32.
   The compiler gets a `phi build --program` mode that produces a user program instead
   of a kernel.
5. **Language support.** User programs are PHI classes with a different base, for
   example `phi.Hello:Program`. Built-ins like `log` and `ask` compile to syscalls
   instead of driver calls, so the same code runs in kernel or user space.
6. **Synchronization.** Disabling interrupts for short critical sections, then simple
   locks and blocking wait queues (for keyboard input and `sleep`).

**Done when:** two user programs print interleaved output, and a program that writes to
a bad address is killed while the kernel keeps running.

**Status: done (2026-10-06).** Demo: `phi run samples/terminal.phi`, then `run hello.bin`.
- [x] `phi.Name:Program` classes compile to flat ring-3 binaries at `0x40000000`, against a user
  library (`lib/x86_32_user/`) where output, input, timing and exit are system calls; it shares the
  pure routines with the kernel library (`inherit:`)
- [x] `.phi` files in a kernel's rootfs are compiled into `NAME.BIN` on its disk
- [x] Tasks (`lib/x86_32/tasks.asm`): GDT with user segments, TSS, per-task kernel stacks and page
  directories, round-robin scheduler on the timer, sleeping, waiting for keys and for children
- [x] System calls on `int 0x80`: exit, write, debug, read key, sleep, ticks, getpid, yield, key
  available, wait; numbers from 16 go to a PHI handler (`spawn` is one)
- [x] `proc.process` in PHI: load a program from FAT16 into its own address space, start it, wait,
  free its memory afterwards; spawning from programs, with the path checked against the caller's memory
- [x] A program that faults is stopped with a message and exit code -1; the kernel keeps going
- [x] Output from a `log` statement reaches the screen whole, so programs' lines don't mix
- [x] Tests: two programs at once (timed to prove they overlapped), exit codes, a crashing program,
  a program that spawns and waits for another, all memory returned
- Differs from the plan:
  - No kernel threads: method variables have fixed addresses, so two threads running the same
    method would overwrite each other's. The kernel instead runs one thing at a time and is not
    preempted; programs (each with private memory) are. Kernel threads need variables on a stack,
    which is a compiler change for later. (Methods have since got stack frames.)
  - No ELF: flat binaries are all the compiler produces, and they load as is.
  - No locks or wait queues as language features: with a non-preemptible kernel, disabling
    interrupts (the default inside system calls) is the critical section. Waiting for keys, time
    and children is built into the scheduler.

---

## Phase 8: Shell and userland

Goal: a usable little OS.

1. **Shell** (a PHI user program): a prompt, line editing, and running programs from disk.
2. **Core commands:** `ls`, `cat`, `echo`, `clear`, `mem`, `ps`, `kill`, `uptime`, `reboot`.
3. **User standard library:** strings, formatting, file I/O, and memory, all built on syscalls.
4. **Ported demos:** rebuild Pong (`arcade.phi`) as a user program that runs from the shell.

**Done when:** you boot into the shell, run `ls`, start Pong, quit it, and are back at
the prompt.

**Status: done (2026-10-06).** Demo: `phi run samples/os.phi`.
- [x] The shell (`samples/os.rootfs/shell.phi`) is a user program: prompt, backspace, runs `NAME.BIN`
  with the rest of the line as its command line, `&` for background programs, `help`, `exit`;
  `samples/os.phi` boots into it and restarts it if it exits
- [x] Commands as separate programs: `ls`, `cat`, `echo`, `clear`, `mem`, `ps`, `kill`, `uptime`,
  `reboot` (plus `hello` and `count`)
- [x] System calls 16-30 in `proc.process`: spawn with a command line, file read/write/delete/list/size,
  process state/name/kill, memory, clear screen, put a screen cell, key state, reboot; every pointer
  is checked against the calling program's memory
- [x] `user.text`: string helpers for command lines (words, numbers, joining, comparing)
- [x] Pong rebuilt as a user program (`pong.phi`), in text mode
- [x] `addr` gives a typed pointer (`addr buffer` of a `u8` array is a `ptr<u8>`)
- [x] Test: the whole session above, automated (`tests/kernel32_shell.phi`), plus `user.text` in both modes
- Differs from the plan:
  - Pong is text mode (80x25 cells). Graphics mode needs the BIOS, and drawing would need video
    memory mapped into the program; both belong with the framebuffer work in [Later](#later).
  - The "user standard library" had text and the system calls, but no heap for programs at
    first; `memory.program_heap` (with the `OS.Grow` system call) added one later.

## Where things stand

All eight phases are done. A PHI program can be a 16-bit boot sector, a 32-bit kernel, or a
user program; `samples/os.phi` brings the pieces together.

Since then, building a graphical OS in PHI showed where the language got in the way, and
these were added:

- [x] Negative values in lists (`int a: 1 -1;` is two values), arrays where pointers are
  expected, and `sizeof`
- [x] Calls as values (`if (IsReady: port)`), `break`, `continue` and `return`
- [x] Variables on the stack for methods: recursion, and methods that are safe to call from
  interrupt handlers
- [x] Graphics in 32-bit kernels: `drivers.vbe` (Bochs VBE, any resolution, a back buffer, a
  mouse pointer), `gfx.draw`, `gfx.font`, and `drivers.input` (keyboard and mouse on their
  interrupts, with extended keys and modifiers); `samples/sketch.phi`
- [x] `pixel` and `screenshot` in test input scripts, so graphics can be tested
- [x] Methods as values: `method<int int: int>` variables, fields and arrays, called like methods
- [x] Methods on structs, called on a struct value (`call w.Draw;`), with its fields by name
- [x] Casts (`x as ptr<T>`), and a warning when one kind of pointer silently becomes another
- [x] FAT16: folder entries as data (`Fat.Entries`), `MakeFolder`, `DeleteFolder`, `Rename`
  (and moving), and dates and times on what's written
- [x] Docs: [PHI for C programmers](docs/phi-for-c-programmers.md)
- [x] [Objects](#managed-objects): `new T name`, `at`, `takes`, `empty`, copying and comparing
  with `is`, freed by PHI; the heap is safe to use from interrupt handlers
- [x] From the assessment of PhiOS (a graphical OS written in PHI): `phi test` says when a run
  timed out or QEMU stopped by itself; a method's pointer result keeps its type (a `ptr<u8>`
  prints as text); `str` building (`s is 'Ln ' n ', Col ' c;`, `s++ ...`); a mouse event queue
  and the scroll wheel in `drivers.input`; a clip stack, alpha blending, ellipses and fitted
  or scaled text in `gfx.draw`
- [x] The rest of that assessment: `[end: p + n]` keeps the pointer's type; `(f)` calls a
  method variable or field that takes no arguments; a warning when a name binds to a
  variable of another file's class; one-line guards (`if x return y;`); `\xNN` escapes;
  `Draw.BlendRect` in assembly (about 4x faster); [Common patterns](docs/patterns.md)
- [x] Reserved words stay reserved everywhere: `at` is now a keyword in every position (the
  library's `at` variables became `pos`), keyword-as-name errors suggest other names, and
  [language.md](docs/language.md#reserved-words) lists every reserved word
- [x] From the second PhiOS assessment: fields and methods through a pointer (`p.x` for
  `p:0.x`, `ptrs:i.x`, `call p.Add;`); an error when a pointer would keep a method's `str`
  result (a temporary, so it dangled); a keyword used as a name is reported only where it's
  declared; `Draw.TextN` for part of a buffer
- [x] From the third PhiOS assessment: `.max` (the most a value can hold; `.len` is how many
  are in it, `sizeof` its bytes), `.len` of an array field through an element, a warning
  when a `str`'s `.len` is passed as a size, and a one-line `if` that assigns reported at
  that line; `phi test --contains FILE`; `Draw.PushTarget`/`PopTarget`, double clicks
  (`Input.event_clicks`), pointer shapes (`Screen.SetPointer`), time zones in `drivers.rtc`
- [x] Arrays filled as they go: `T name[atmost N]`, with `name++ value;`, a `.len` that counts
  what was added, and indexes checked against it
- [x] A heap for user programs (`memory.program_heap`, growing through `OS.Grow`), so `new`
  and objects work there too
- [x] Strings that grow: a `str` without a size grows on the heap up to 65,535 characters
  (in 32-bit kernels and programs); `str s: [N];` is still a fixed buffer of at most N
- [x] GUI apps as user programs: `gui.app` (a window for a program, drawn with `gfx.draw`,
  events in a queue), `gui.surfaces` (the kernel's side, through system calls 64 to 67 and
  `Process.more_calls`), `gui.desktop` (windows with title bars and close boxes, focus,
  dragging), and `samples/desktop.phi`
- [x] Enums (`enum.Tool { PENCIL  BRUSH }`, a type of their own) and `when x` / `is a b` /
  `else`, on numbers, enums and text
- [x] Widgets (`gui.widgets`: buttons, check boxes, text fields, lists with scroll bars)
  and resizable windows
- [x] `str` results from methods grow (they were cut at 255 characters), and `chr`: a byte
  written as its character (`text++ key as chr;`); a `str`'s characters are `chr`
- [x] `while each x in list`, over any array
- [x] Arrays that grow with no most: `int scores[];`, objects too
- [x] Struct fields that are arrays without a size (`int scores[];`, `new Shape shapes[];`):
  the struct owns them (copied, compared and freed with it), and whole arrays copy into
  them; `str names[];` too, each text growing. Test: `text_array_fields`
- [x] Gaps filled (2026-10-30): methods called through a method value or an interface return
  a `str` or a new object (`method<int: str>`, `method<: Point>`); `list++ (Make: 1);` takes a
  call's new object straight into an array of objects (and a plain struct array copies an
  object's values); `x^^ n` (power, 32-bit whole numbers); interface methods take arrays
  (`[Score: int points[];]`); a whole array copies into a `str rows[]` parameter; `has`
  (the user's choice, 2026-10-31): `list has x` and `text has 'abc'`. Tests:
  `interface_array_params`, `has`, `has_errors`.
- [x] Text in parentheses (the user's idea, 2026-10-31): `('Hello ' name)` is one text built
  from the values, anywhere a value goes (`str greetings: ('hello ' name) 'index 1';`,
  `names++ ('item ' i);`, `call Show: ('Score: ' score);`). A `str` declared with several
  values that aren't all literals is now an error that says to use them. Tests:
  `text_in_parens`, `text_in_parens_errors`. Tests: `method_values_results`,
  `append_new_objects`, `power` Tests: `growing_array_fields`, `growing_array_fields_errors`
- [x] Array parameters of any length: `[Sum: int numbers[];]`, with `.len` and `.max`
- [x] Whole arrays copied (`b is a;`) and compared (`a is b`), objects and text included
- [x] Arrays of objects: `new T list[N]` and `new T list[atmost N]`, and struct fields like
  them; elements are copied, handed over, emptied and compared like any object
- [x] The elements of a `str` array grow too (each starts in a buffer of its own and moves
  to the heap when it needs more)
- [x] `i64`, `u64` and floating point numbers in method values and `when`, and `%` on
  floating point numbers
- [x] Floating point numbers: `f64`, `f32` and `f16` on the x87 FPU (each task keeps its own
  registers), literals like `2.5` and `6.02e23`, printing, and `Float.Sqrt` and friends
- [x] 64-bit integers: `i64` and `u64` (variables, fields, arrays, parameters, results,
  printing and text), with multiply, divide and conversion to text in `int64.asm`
- [x] From the fourth PhiOS assessment: a program asking `OS.IsKeyDown` no longer takes the
  keyboard from `drivers.input` (and under `gui.desktop` only the front window sees held
  keys, through `Process.key_down`); folders for programs (`OS.ListFolder`, `MakeFolder`,
  `Rename`, `DeleteFolder`, with `FileInfo` in `fs.fileinfo` for both sides); window
  requests (`App.SetTitle`, `App.OpenWindow`, `App.Focused`); a lone `f64` or `u64` assigned
  to a `str`; arrays passed to the built-ins' buffers; `SetView` stays inside a `PushClip`;
  F-key constants in `Events`; input scripts send long mouse moves in steps, and wait for a
  script still running once the output is right; an error in shared code reported once
- [x] From the fifth PhiOS assessment: a `str` array passed where text goes is an error, and a
  `str` declaration of several values that aren't all literals warns (it's an array, not
  text being built); `p + n` stays text where text is printed or built; `OS.Arguments` is a
  `ptr<u8>`; `[end: 'literal']` in a method whose returns are text pointers is a `ptr<u8>`
  method; `list++ value;` copies into an array of plain structs; hints for an `asm.` block
  inside a class and for a string that ends with a line break written into it; `OS.Idle`
  (a kernel's main loop rests until something happens); `App.SetResizable`; `reboot` in
  input scripts (restart on the same disk)
- [x] From PhiOS's MATURITY.md and a read of its kernel (2026-11-04): a `u32` going to an `int`
  parameter is an error, unless it's a constant that fits or known to (`x & 0xFF`, `x >> 1`,
  `x / 2`, `x % 100`), which caught a real hole in PhiOS's clipboard call, and in the library
  only places that check first, so those say `as int`; a `ptr<chr>` is text as a `ptr<u8>` is,
  and a moved one is too wherever it goes into a `str` (`s is p + 1` and `s is addr t:1` wrote
  the address, `s++ p + 1` the text); an early `return` of a float or a 64-bit number works;
  `'can''t'` is an error; `Process.CopyBytesFromUser` and `CopyBytesToUser`; `phi check` and
  `phi lsp` find a module's uses from the folder above it when it isn't in a repository, or
  when nothing uses it yet. Not done from that list: `const f64` (done 2026-11-14, below),
  and `FatImage.cs` stamping files in local time where the kernel uses UTC
- [x] A number that would come out as a different number is an error when it runs
  (2026-11-04), `ErrorKind.CONVERT`, that `if call ... throws` can catch: a negative number
  going to a `u32`, or a `u32` of 2 billion or more going to an `int`, as a parameter, a
  variable, a field, an element, a result or a new array's size. `as` keeps the same bits and
  checks nothing, and a constant that can't fit is an error when it's built. This replaced
  compile errors on arguments alone (the `u32` to `int` one above, and one the other way,
  briefly): those pushed people to write `as`, after which a `-1` went through silently, and a
  variable got round them. Of the 243 places it checks, 54 hold raw bits or differences meant
  to wrap and say `as` (bytes put together, a syscall's -1, an IP address), and methods that
  ended in a `u32` but returned -1 became `int` methods (`Tcp.Write`). A missed one only fails
  when its top bit is set, so a bad value in a place the tests don't reach shows up later, and
  `numbers_top_bit_program` and `kernel32_numbers_top_bit` send such values through the library's
  calls: that found `Draw.GetPixel`, `Net.Address`, `Tcp.Address` and `Block.Sectors` giving raw
  bits as an `int`, which stopped a caller putting them in a `u32` (192.168.x.x, say), and they
  give a `u32` now. Not
  covered: arithmetic (`x-- 4` wraps), a value from an `OS.` call's own conversion, and 64-bit
  numbers, which already need `as`. No conversion rule sees a subtraction below 0 either, so
  `Mem.Copy`, `Move`, `Fill` and `Fill32` also stop with `ErrorKind.COUNT` on a count of 2
  billion or more, checked at the call so that the error names its line (on 64-bit programs
  too, so a bigger copy there is several calls); not through a method value. Also fixed: the
  `Wav.Parse` calls in `audio/sound.phi` and `samples/os.rootfs/play.phi`, which passed on a
  failed read's -1. `OS.FileSize` on a file of 2 GB or more, which an `int` can't hold, is an
  error on Linux and Windows (it kept the low half, so 5 GB said 1 GB; test
  `big_file_sizes_program`). There's no way yet to ask a file's real size past that, and
  `OS.ReadFileAt`'s offset stops at 2 GB too.
  Tests `numbers_checked`, `kernel32_numbers_checked`, `u32_args_errors`, `mem_counts`,
  `kernel32_mem_counts`.
- [x] Names in a class's own code are scoped by block, as they are in a method
  (2026-11-01): a name declared again in a separate block there is a variable of its own.
  This replaced three special cases for class code (`is Player p`, `while each` over the
  same kind of array, and `throws err`), which only let a name be shared when both
  declarations matched; two loops still share their counter, by the rule methods use.
  Tests `block_scope`, `block_scope_errors`.

- [x] **File streaming, in PHI (2026-11-04).** Reading a big file a piece at a time, with a
  file kept open and positions past 4 GB, the same calls on every system (`user.stream` in a
  program, `fs.stream` in a kernel):

  ```phi
  use user.stream;
  int s: (Stream.Open: 'world.pak');          # -1 if it can't be opened
  int got: (Stream.Read: s addr buffer 65536); # the bytes, 0 at the end, -1 if it failed
  call Stream.Seek: s 5368709120;             # false past the end; u64 positions
  u64 where: (Stream.Position: s);
  u64 size: (Stream.Size: s);
  call Stream.Close: s;
  ```

  1. **A `sys.` call carries a whole `u64`** in 64-bit code, and declaring one on a 32-bit
     system is an error (it was cut to 32 bits, with nothing said). Test `sys_calls_program`.
     Also: `phi check` crashed on one system's module that nothing uses yet.
  2. **Linux and Windows, 32 and 64 bits.** `Stream` over `open`, `read`, `lseek` / `_llseek`,
     `CreateFileW`, `ReadFile` and `SetFilePointer`, all in PHI. A stream is a slot, as a
     socket is: a number that isn't one is refused. Test `stream_program` reads marks written
     either side of 2 GB and 4 GB and at 5 GB in sparse files, so a seek is seen to land.
  3. **PHI OS: a kernel's and a program's.** `Fat` has a saved place in a file (`FatPlace`), so
     reading on doesn't look the path up or walk the chain again, and gives up its lock
     between clusters. A program's streams are its own, closed when it ends, answered without
     the kernel lock (`fs.stream_calls`). Freeing clusters counts in `Fat.frees`, and a place
     that sees a new count looks the file up again, so a file rewritten while it's open reads
     as it is now, and a deleted one gives -1, not what's in its clusters since. FAT16 still
     stops at 2 GB. Test `kernel32_stream`.
  4. **Reading ahead on a thread** (`fs.readahead`), so a game takes what's ready without
     waiting for the disk, in a program or a kernel. Tests `readahead_program`,
     `kernel32_readahead`.

  Not in this: writing through a stream, overlapped I/O or `io_uring` (threads first), a file
  system past FAT16, and `OS.FileSize` and `OS.ReadFileAt`, which still stop at 2 GB (a program
  wanting more uses a stream). Not measured: how fast any of it is under a real game's load.
- [x] **Streams on URLs, and web requests in any program (2026-11-05).** Before this, only a kernel
  could fetch a URL (`Http.Get`, HTTP/1.0, into one buffer), and a program couldn't even turn a name
  into an address. Now:
  1. `Dns` in programs on every system, with `OS.NetNameServer` (kernel, `/etc/resolv.conf`,
     `GetNetworkParams`) and the hosts file; `DnsMessage` is shared with the kernel's. Tests
     `dns_program`, `net_dns`.
  2. `net.web`: HTTP/1.1 and HTTPS, on `Tcp`, `Secure` and `Dns`, so the same code in a program and
     a kernel. Chunks, redirects, `POST` and headers, status codes. Answers are read as they come.
  3. `net.webstream`: `Stream.Open` on a URL, `Seek` by a range request, and so `fs.readahead` on
     one. It's a hook, so a program that reads only files doesn't carry TLS and its roots.
     Which roots to trust is the project's to decide, not PHI's (the user's choice, 2026-11-05):
     PHI keeps `X509.Trust` and the few in `crypto.roots`, and won't ship a full list like
     Mozilla's. PhiOS's browser brings its own (`WEB/ROOTS.BIN`).
  4. Tests `web_program` (four hosts, a server on a thread, http and https) and `net_web` (PHI OS, a
     kernel and a program, against .NET's TLS through `WebServer`, which now has ranges, chunks and
     redirects). None of this has met a real internet server yet: the tests have no internet.
  Found on the way: `Tls13.Received` left `s.room` as it was, so what arrived could overflow a
  session's buffer (`tls_memory`), a heap overflow the other end could cause. `crypto.*` keeps its
  state in shared variables, so `Secure` holds a lock around it and TLS is safe from several threads,
  one at a time; a kernel or program that calls `Tls13` directly from several threads isn't. `when` on
  text and `f is 0` on a method value didn't work in 64-bit programs (`when_text_program`).
  Not yet: HTTP/2, IPv6, uploading a piece at a time, cookies, keeping a connection open between
  requests, and `Http`, which could now be a thin layer on `net.web`.
- [x] From PhiOS's MATURITY.md again (2026-11-05), the core list:
  - `FlushMouse` keeps what the events it forgets did: a release forgotten left the button held,
    so the next click was lost (test `kernel32_mouse_flush`).
  - `phi build` passes on warnings from a rootfs's programs, each once. They were dropped, so
    a kernel built clean while `phi check` found 28 in its programs.
  - `chr` is a result type: `[end: 'N']` and `[end: name:0]` give a character, if each `return`
    is a character too (test `chr`). `[end: c]` was a number, so `log (F)` printed `113`, and
    `[end: 'N']` a `str`, so `chr c: (Letter);` failed. With any other return it's as before,
    since `return -1;` beside `[end: name:i]` needs -1 to stay -1. A one-character `[end: '-']`
    beside a return of a `ptr<u8>` is a `ptr<u8>` method now, as a longer one was. A `chr` going
    to a pointer is an error without `as`, as it would only be found when it's used.
  - A string with a character beyond ASCII is an error, not silently wrong bytes (`'é'`
    was 233, `'日'` was `?`); comments can hold any, and `\xNN` is any byte.
  - `phi check` and `phi lsp`'s false errors in a project of several files (29 of PhiOS's 42
    files had some, and `tests/support/web_test_server.phi` did; none now): a file
    with a `:Program` or `:Kernel` class can be a module, so one with errors by itself is tried
    in what uses it; a program in a rootfs's subfolder finds its uses next to the kernel, in a
    build too; a program can have a module through another module; a project with no `.git` is
    looked for up to 3 folders up; a file that doesn't parse doesn't also say it can't find its
    uses.
  - Stale docs: Windows' file calls from several threads were already fixed in H6 (only `ask`
    from several threads is still not done), and `language.md`, the README and `crypto.roots`
    said what was true long ago.

The parts most worth doing next, roughly in order:

1. **More for windows:** a program opening more than one window, menus, and dialog boxes
   (open, save, a message), and a multi-line `TextArea`. PhiOS draws its dialogs inside the
   app's own window (`shared/dialog.phi`) and wrote Notepad's editor itself for want of
   these. Done after the sixth PhiOS assessment: selection in `TextField`, Tab between
   fields (`FocusChain`) and `GuiEvent.pressed` for right-button presses. Done 2026-11-04:
   `TextArea` in `gui.widgets` (tests `textarea`, `kernel32_text_area`): selection, the wheel,
   growing; it doesn't wrap, has no undo, and its scroll bar shows but can't be dragged yet.
   Done 2026-11-05: menus and dialogs, drawn by PHI so they're the same everywhere (the user's
   choice, over each system's own): `gui.menu`'s `MenuBar` (test `menu`), and `gui.dialogs`'
   `Message`, `Ask`, `Open` and `Save`, on `MessageBox` and `FilePicker` (tests `dialogs_program`
   and `dialogs_window_program`, on all four hosts), with `App.PutBack` for what happens while one's
   up. `OS.ListFolder` on Linux and Windows came with them, and `FileInfo`'s name is 255
   characters rather than 8.3 (test `list_folder_program`). `samples/desktop.rootfs/editor.phi` is
   all of it, run on PHI OS's desktop with real keys and clicks (`kernel32_editor`) and looked at
   in screenshots there; on Linux and Windows the dialogs have only run hidden. Not yet: a
   clipboard shared with other programs, right-click menus, and a menu's submenus; a file dialog
   lists 512 entries at most.
   Done 2026-11-05 too, which finishes this item: several windows in a program, each with a number,
   as a stream or a socket has (`Windows` in `gui.app`), and `App`'s calls staying on window 0,
   so existing programs don't change. An event says which window it's for. Underneath are three new
   calls, `OS.WindowNew`, `OS.WindowSelect` and `OS.WindowClose`, with the calls a window already had
   acting on whichever is selected. On PHI OS each is a surface of its own to the window manager;
   on Windows and Linux the variables each already had are swapped when another is selected, so
   their drawing and events code stayed as it was. Tests `windows_several_program` (all four hosts,
   hidden) and `kernel32_windows_several` (the desktop, real keys and clicks, and looked at in
   screenshots). Not yet run in visible windows on Windows or Linux. Seven windows at most, as
   well as App's, and no window owned by another, so a tool window can go behind its main one.
2. **Text everywhere: done (2026-10-29),** after the sixth and seventh PhiOS assessments. Text
   works the same in variables, struct fields, parameters and array elements:
   `str name: [24];` (also `[atmost 24]`, `chr name[24]`) in a struct; `new str bio;` for text
   that grows in a struct (which makes it managed); `str target;` parameters that are the
   caller's text; `str names[atmost 64];`, `str slots[3];`, `str lines[8]: [40];` and
   `str rows[]` parameters; a check that a pointer into a method's own text isn't handed
   back. Tests `text_fields`, `text_params`, `text_arrays`, `text_new_fields`. Since
   2026-10-30: `str names[];`, a `str` array without a most, laid out as a `str rows[]`
   parameter sees one (each element's text address, then each one's room; a new one is
   the empty text in the program's data), so it's passed to `str rows[]` parameters and
   compared like any `str` array; it grows through `phi_text_array_grow`, and shrinking
   frees the dropped texts. Comparing `str` array parameters whole works now too. Tests
   `text_growing_arrays`, `text_growing_arrays_errors`. Copying into one whole works too
   (`copy is names;`, from any `str` array), and copying a `str` array into an
   `[atmost N]` one now sets its `.len` (it kept the old count before). Method values
   with a caller's-text parameter: `method<str into: int>` (the user's choice; `into` is
   reserved now, and the library's `into` variables became `target`); tests
   `method_values_into`, `method_values_into_errors`.
3. **Interfaces**: done as `interface.Name` with `struct.X has Name` (see S7). Using them
   for PhiOS's tables of handlers is the next step there.
4. Then the [Later](#later) list. (C compatibility is on hold until everything else is done.)

---

## Managed objects

**Status: done (2026-10-20).** Steps 1–5 below; tests `objects_*`, docs in [language.md](docs/language.md#objects)
and tutorial 05. Additions made while building it: `new T name: empty;` starts with no
object; whole-struct `is` (copy and compare) also works for plain structs in 32-bit code; a
struct parameter borrows the caller's object, struct or `ptr<T>`; `free` on a `ptr<T>` to a
struct with `new` fields frees what it owns. Not done yet: step 6, and a runtime check that
`takes` through a borrowed parameter can't make an object own itself (only the
compile-time check exists).

**Goal:** a program creates structs with `new` and never frees them. Each object has exactly
one owner, and PHI frees it when the owner goes away. `ptr<T>`, the `new T` expression and
`free` stay as they are, for code that wants to manage memory itself.

### The rules

```phi
struct.Point
{
    i16 x;
    i16 y;
}

struct.Node
{
    u32 value;
    Point where;           # inline: part of the Node's own memory, no new
    new Node next;         # a separate object this Node owns; starts empty
}

new Point a: 1 2;          # allocated, fields filled in order; a owns it
new Point b;               # allocated and zeroed
a is b;                    # copies b's values into a's memory: a and b never share
new Point cell at 0xB8000; # no allocation, never freed: a view of memory you control
```

1. **`new` is needed only where memory is allocated:** a struct variable, or a field that
   holds a separate object. Number types (`u32`, `i16`, ...), inline struct fields
   (`Point where;`) and arrays of structs (`Task tasks[8];`) stay as they are, since their
   memory is part of something else.
2. **The owner gets zeroed memory.** `new Point b;` is always a real, zeroed object. A `new`
   field starts empty until it's assigned.
3. **`is` copies values, never addresses.** Two variables never point at the same memory,
   so there's nothing to count and cycles can't happen. Copying an object with `new` fields
   copies those objects too (a deep copy). An empty field copies as empty.
4. **`takes` hands memory over without copying:** `node.next takes head;` frees whatever
   `node.next` held, gives it `head`'s memory, and leaves `head` empty. There's still only
   one owner, and building a list costs one pointer move per item instead of a copy of the
   whole list.
5. **`empty`** tests a `new` variable or field: `while walk.next is not empty`. Using an empty
   object's fields stops the kernel on the panic screen (it's a null pointer underneath).
6. **`at`** declares a variable over memory that already exists (device memory, a table the
   BIOS left). It's never allocated or freed, and `is` copies values into that memory.
   `at` is a keyword only in this position, because lib code already uses it as a name.
7. **Methods borrow.** Passing a `new` variable to a method passes its address; the method
   uses it for the call but doesn't own it. A method that returns one hands it over to the
   caller (no copy).
8. **`addr` of a managed object** gives a plain `ptr<T>`, valid only while the owner is alive.
   This is how code walks a list without copying it: `ptr<Node> walk: addr head;`.
9. **`is` in a condition compares values**, to match `is` as a copy: `if a is b` is true when
   the two objects hold the same values.
   - The same address is equal straight away (possible through `at` or `addr`).
   - Otherwise the blocks are compared byte for byte. Structs have no padding, so a struct
     without `new` fields is a single memory compare.
   - A `new` field holds an address, so instead of its bytes PHI compares the objects it
     points to, by these same rules: both empty is equal, one empty isn't. Chains are
     followed with a loop, like freeing.
   - A `ptr<T>` field compares as an address.

### When PHI frees

| Owner | Freed |
|---|---|
| A method's `new` local | when the method ends: at `[end]`, at every `return`, and at `exit` |
| A `new` field | just before the struct holding it is freed |
| A class-level `new` variable | never; it lives as long as the program |
| A `new` local declared in a loop | its memory is reused each time round (zeroed and filled again); it's allocated again only if `takes` moved it out |
| The target of `takes` | its old object is freed before it takes the new one |

`free` on a managed object is a compile error. Running out of heap stops the kernel with an
"out of memory" message and the source line.

### How it's built

- **Parser:** `new T name`, then `: values`, `at expr`, or nothing, as a declaration in
  methods, class bodies and structs; `takes` as a statement; `empty` as a value. The `new T`
  expression stays for `ptr<T>`.
- **Binder:** a managed type for these variables (an address underneath, `x.field` access
  like a struct), checks for the initial values, and errors for `free`, for `is` between a
  managed object and a `ptr<T>`, and for `at` in user programs.
- **Generated code for each struct with `new` fields:** a copy routine (deep copy), a compare
  routine and a free routine. Freeing follows `next`-style chains with a loop, not recursion, so freeing a long
  list can't overflow the kernel stack.
- **Method exits:** every way out of a method frees its managed locals. Method frames already
  exist, so this is a list of slots per method.
- **Heap:** `Heap.Alloc` and `Heap.Free` turn interrupts off while they run, so an interrupt
  handler that frees an object can't catch the heap halfway through a change.

### Order

1. **`at` declarations.** No runtime support; works in 16-bit programs too.
2. **Managed locals:** `new T name`, initial values, `is` as a copy, freeing at method exits,
   reuse in loops.
3. **Methods:** borrowing parameters and handing back return values.
4. **`new` fields:** `empty`, deep copy, the free routine, and `takes`.
5. **Docs and samples:** [language.md](docs/language.md),
   [PHI for C programmers](docs/phi-for-c-programmers.md), tutorial 05 rewritten with
   managed objects, and `ptr<T>` moved to a "managing memory yourself" section.
6. **Later:** managed arrays (`new u8 buffer[512];`). (Objects in user programs came with
   their heap.)

### Tests

Every test ends by checking `Heap.used_blocks` is 0, so a leak fails it.

- a local freed at `[end]`, at an early `return`, and inside a loop that runs 10,000 times
- `is` copies (changing one object leaves the other alone), including a deep copy of a list
- `if a is b` on objects: equal values at different addresses, one field different, one
  `new` field empty, two equal lists, and a list compared with a copy of itself
- a list built with `takes`, walked with `addr`, and freed when its head goes away
- a 10,000-node list freed without overflowing the stack (100,000 is too slow to build with
  the first-fit heap, which walks every block on each allocation)
- a method returning a new object, and one borrowing a parameter
- `at` over VGA memory, in a 16-bit program and a kernel
- compile errors: `free` on a managed object, too many initial values, `takes` from a `ptr<T>`

---

## References: `ref`

**Status: built 2026-11-29 and 30, for 1.1 (the user: "i want ref added in 1.1").** It's in
[language.md](docs/language.md#references-ref) with its limits; tests `refs*`. Built as
"How it's built" below says, but for one thing: a use through a ref that's gone is the error
an empty object's use is (`ErrorKind.EMPTY`, at the line that used it), since `(r.Live)`
gives 0 for it, so no back end learned anything new. A call that's a statement takes `x as
ref`, the checking heap (samples/own_heap) answers `Heap.Count`, and `phi fuzz objects`
makes refs to its objects and knows what each must show. Not done yet: `as ref` in a
comparison or a call that's a value (a ref variable is set first), a ref to `self`, and the
form putting the heap's question in place of the call.

**Added 2026-11-30 (the user: "we can return empty or just allow [end]"):** a method whose header
says it gives back a ref may give back none, with `return empty;`, `[end: empty]`, `return;` or
`[end]` alone. The parser declares a ref of the method's own first thing in it (`ref#none`, never
set) and gives that back, which is what a method's writer did by hand before. Found on the way:
a struct's method that took an argument and gave back a ref didn't build when its result was
stored in a ref (the call was bound twice, and was given the struct it's called on twice).
And `phi fuzz objects` had one rule wrong, which a seed showed that day: an array of objects
copied into (`list is other;`, and `list is list;`) keeps each element that's there as the
object it was, where the fuzzer had every element made again. PHI's the one to follow (it's
what `list:0 is other:0;` does for each); the fuzzer and language.md say so now, `tests/
refs_arrays` holds it, and 360 programs since agree.

**First use, and what it showed (2026-11-30).** PHI OS's browser: a page's pictures are objects
its layout owns (`new BrPic pics[atmost 4096]`), and the items and runs that show one hold a
`ref BrPic`. It built and ran the first time, as a 32-bit PHI OS program and on macOS, drew
every test page as before and cost nothing that could be measured (PHI OS's FINDINGS has it).
Refs across a compiled library are tested now (`tests/library_refs`).

It also showed how little of today's code a ref can go into. PHI OS and the libraries have 8
objects between them (`new T name;`) and more than 400 `new T` into a pointer, freed by hand: the
DOM's nodes, styles, fonts, the script engine's own. Rule 4 below (a ref is never made from a
pointer) keeps refs off all of that, because a ref needs an owner PHI manages. So ref spreads
only as owners become objects. **Not decided (for the user):** leave it so, and move owners to
objects one subsystem at a time (a tab's page, a socket's TLS link); or let `as ref` take the
address `new T` gave, asking the heap at that moment whether a block starts there (an error
if not), which would let a ref refer to what's still freed by hand, and know when it is.
**Decided and built 2026-11-30 (the user: "Is there a way to pass a pointer without this
issue?", then "Ill go with your recommendations. Start on it now"):** neither. Rule 4 stays,
and an object that would have been a pointer's is made for a ref from the start: `ref Node n:
new Node;` (or `n is new Node;`), freed with `free n;` through any ref to it. A ref is still
never made from an address, so there's still no moment at which PHI has to trust one.
- `Ref<T>.Made` takes what `new T` gave and asks the heap to mark the block as freed by hand
  (`Heap.Hand`: the top bit of its count, so counts are 31 bits now). `Ref<T>.Free` answers 0
  (freed, or the ref referred to nothing), 1 (freed already), 2 (it has an owner) or 3 (a
  class's variable), and the binder writes the call and a `throw` for each of 1 to 3 at the
  line that said `free` (`RefFree`). No new word: `new` and `free` were the language's already.
- What the object owns is freed with it: `Ref<T>.Free`'s `free object` is a `FreeStmt` with
  an owner, which the IR didn't take (so `free p;` of a hand-made struct that owns objects
  didn't build for macOS at all). It does now (`ObjCallI` "free", as an object's owner does).
- Every heap answers `Hand`: the kernel's, a program's, and the checking heap's table.
- Threads aren't addressed: a `free` on one thread while another uses the object is the
  program's to prevent, and language.md says so in a sentence.
- `tests/refs_new` (kernel) and `refs_new_program` (each system), `refs_errors`, and `phi
  fuzz objects`, which makes objects for refs, frees them through any ref to one (and through
  refs to nothing), and frees what's left when a ref's block ends, so "left behind: 0" holds.
- Not done: a ref field's default in a struct (`ref Node up: new Node;` there is a parse
  error), `free` of a call's ref result (an error that says to store it first), and moving
  today's hand-made structs over (weblib's worker links, fontlib's kerning caches, PHI OS's
  socket TLS link are the first candidates).

**Used in real code (2026-11-30, the user: "use it with real code to make sure its ready"):**
three structures that were made with `new` into a pointer and freed by hand, now made for refs:
weblib's workers (`page/worker.phi`: each worker's record, its message and request queues, and the
page's link back to its record, `Page.worker`), PHI OS's browser connections (`brw/web.phi`: each
connection's TLS link, copied between kept slots with `Mem.Copy`), and PHI's own `net.web` (the
same, handed between threads under its lock). The change was mechanical: `ptr<T> x: 0` to `ref T
x`, `is 0` to `is empty`, `is not 0` to `exists`, `0 as ptr<T>` to `empty`, and no `x is 0;` after
`free x;`. What it showed:
- A ref given where a `ptr<T>` is wanted builds, and gives the object's address (0 once it's
  gone), as an object given there always did. So the TLS library's `ptr<TlsLink>` methods take a
  ref with no change to them. language.md says so, and that the method mustn't keep it.
- `addr r` was only a warning, and its suggestion (`as ptr<Link>`) would have read the ref's own
  two fields as the object: an error now that says to give `r` itself.
- Nothing else: every pattern (a list of refs in a class variable, a ref field in a struct made by
  hand, refs given back with `empty`, a ref lent to a struct parameter, `free` through a ref
  parameter) built and ran the first time, on every system, in PHI OS too.

Memory safety matters to PHI, and this is the piece managed objects left out: one object
referring to another that it doesn't own. Today that takes a `ptr<T>`, which nothing checks.

**Why.** An object has one owner, so a tree's node can't hold its parent as an object: the
link back has to be `ptr<Node> parent`, which goes on pointing at the old memory after the
parent is freed. Counted on 2026-11-29 across PHI's library, PHI-Code-Library and PHI OS
(about 215,000 lines): 18 managed objects declared, 411 `new T` into a pointer, 847 `free`
statements. Real programs manage memory by hand, and a likely reason is that managed objects
can't refer to each other. A `ref` is meant to make them usable for that.

### The rules

```phi
struct.Node
{
    int tag;
    Point where;                # stored here, part of the Node          (as today)
    new Node next;              # a separate object this Node owns       (as today)
    ref Node parent;            # a separate object something else owns  (new)
}

new Node root: 1;
new Node child: 2;

child.next is root;             # a copy                                 (as today)
child.next takes spare;         # handed over                            (as today)
child.parent is root as ref;    # a reference: nothing is copied, and the line says so

log child.parent.tag;           # used like any object
if child.parent exists          # false if it was never set, or root has been freed
    ...
;;
child.parent is empty;          # lets go of it

ref Node walk: list as ref;     # a variable: walking a list without copying it
[Find: int wanted; : ref Node]  # a method's result
```

1. **The declaration says which kind a field or variable is:** stored here, `new` (owns), or
   `ref` (refers). A `ref` never frees what it refers to.
2. **`as ref` is written wherever a reference is made,** and only a `ref` can hold one.
   `child.parent is root;` is an error that says to write `as ref`; `child.next is root as
   ref;` is an error because `next` owns its object. So plain `is` between objects always
   copies, and whether a line copies or refers is never a silent choice.
3. **A `ref` whose object has been freed can't be used.** Using it is an error with its source
   line, which `throws` can catch, and `exists` is false. Nothing has to clear it by hand.
4. **A `ref` is not a number.** No arithmetic and no `as` to or from a pointer or a number, so
   it only ever refers to a whole, live object.
5. **What a `ref` can refer to:** an object on the heap, or a class's variable (which lives as
   long as the program). A method's own variables are gone when it ends, so those can only be
   lent to the methods it calls, as today.
6. **`ptr<T>`, `addr`, `new T` and `free` stay as they are,** for device memory, raw bytes,
   method values, calling C, and code that manages memory itself (weblib's JavaScript engine
   has its own collector, and a `ref` isn't for that).

**Settled with the user, 2026-11-29,** after the DOM (weblib's `dom.phi`) was rewritten on
paper: 14 of a node's 20 pointer fields become `ref` (10), `new` (2) or `str` (2), its
`FreeDocument` and `FreeNode` go, and the tree code reads line for line as before.

7. **From one `ref` to another, plain `is`:** `node is node.parent;`. `as ref` is written only
   where a reference is made from an object (`root as ref`); both sides here are declared
   `ref` already.
8. **Two `ref`s compare as the same object or not** (`node is not root`), as pointers do;
   objects go on comparing by value.
9. **A method that keeps a reference takes a `ref` parameter** (`[Append: ref DomNode parent;
   ref DomNode node;]`): a caller gives it a `ref` as it is, and an object it owns with `as
   ref`. A plain struct parameter is lent for the call, and can't be made a `ref` inside.
10. **`unsafe` leaves the check out,** as it does an index's, for a loop that's been measured.

What stayed a pointer in that test: places that hold another layer's data without knowing
its type (`ptr<u8> style`, cast back by CSS), and an array that grows inside an object
(`classes`), which waits for managed arrays.

### How it's checked

Each block of the heap has a header already (`HeapBlock`). It gets a count that changes when
the block is freed. A `ref` holds the object's address and the count it saw; each use compares
the two. No collector, no counting of holders, and nothing changes about when objects are
freed.

### How it's built (worked out 2026-11-29)

As little new machine code as there can be: a `ref` is made of what PHI already has, by the
binder, so the three back ends (the generator, the form on x86, the form on ARM) learn one
small thing between them.

- **A `ref T` is a cell of two fields stored in place,** the address and the count
  (`ptr<T> at; u32 count;`). So storing, copying (`node is node.parent;`) and comparing
  (`node is not root`) are a struct's, which every back end has.
- **The heap answers one question,** `Heap.Count: address` → the count of the block that
  starts there, 0 if it isn't one that's handed out. A block's `used` field, 1 while handed
  out today, becomes its count: a number that goes up with every block given out, never 0.
  It's a method of the heap in PHI, so a project's own heap (`memory/program_heap.phi` beside
  it, the checking heap) answers for its own blocks.
- **`x as ref`** makes a cell: `x`'s address, and the heap's count for it. A class's variable
  stored in place has count 0, which means "always there".
- **`exists`** is the address not 0, and the count 0 or the heap's count for that address
  still the same.
- **A use** (`r.field`, `call r.Method`, `r` given where a struct or a pointer goes) is the
  address, after that same question; when the answer is no, the error. This is the one new
  thing a back end learns: a value that's worked out only if a condition holds, and stops
  with an error of a kind where the source says (`ErrorKind.REF`). `unsafe` leaves the
  question out.
- **The count can go round** after 4 billion blocks, and a freed block's old header can be
  written over by what's put there next: a `ref` to a freed object is found unless the same
  address holds the heap's mark and the very count the `ref` remembers, which takes both.
- **Cost as built first:** two words a `ref`, and a call to the heap a use. The form can put
  the question in place of the call later, and leave it out where it was just asked.

### What it costs

- A `ref` is two words where a pointer is one.
- One comparison a use, which the optimiser can leave out where it was just made (as it does
  for index checks).
- `ref` becomes a reserved word. PHI's own library doesn't use it as a name; PHI-Code-Library
  and PHI OS do on about 135 lines (mostly `ptr<u8> ref` for an `href`).
- It helps only code written with it: what manages memory by hand today stays as it is until
  it's rewritten.

### To settle before building

- Copying a struct with a `ref` field (the reference is copied, not the object) and what
  `if a is b` does with one.
- Arrays of them (`ref Node kids[8];`), and structs that take types (`List<ref Node>`).
- A `ref` to part of an object (an in-place struct field, an array's element), or only to
  whole objects at first.
- A `ref` to a block made by hand (`ptr<T> p: new T;`), which is on the heap too.
- The count has to hold when the heap joins freed blocks: where it's kept, and how wide.
- Threads: one freeing an object while another uses a `ref` to it.
- Checked arrays that can be kept (`ref u8 data[];` in a struct: someone else's bytes with
  their count), which would do for buffers what this does for objects.

### Order

1. The paper test (done, on the DOM), and the questions above answered as each is reached.
2. The heap's count, in every heap (the kernel's, a program's on each system, the checking heap).
3. Parser and binder: `ref T name`, `as ref`, the errors.
4. Code: the old generator, the intermediate form on x86 and ARM, and the check left out
   where it's known to hold.
5. Tests, and `phi fuzz objects` taught to make them (each rule broken on purpose once, to
   see the fuzzer notice).
6. Docs: language.md, the tutorial, patterns, PHI for C programmers; the VS Code extension.
7. One real piece of code moved to it, and what it cost measured.

---

## Proposed project layout

```
PHI/
├─ Plan.md
├─ docs/                  # language reference, memory map, syscall table
├─ Syntax/                # language design notes (existing)
├─ Compiler/              # capital C: on Windows `compiler/` would be the same folder
│  ├─ Phi.Compiler/       # lexer, parser, AST, checker, backends
│  ├─ Phi.Cli/            # `phi build | run | test` (replaces ConvertFile)
│  └─ Phi.Compiler.Tests/
├─ lib/                   # PHI standard library, written in PHI (+ .asm where needed)
│  ├─ boot/               # stage 1, stage 2, GDT, protected-mode switch
│  ├─ cpu/                # IDT, exceptions, PIC, ports
│  ├─ drivers/            # vga, serial, keyboard, mouse, pit, rtc, ata
│  ├─ mem/                # frames, paging, heap
│  ├─ fs/                 # vfs, fat16
│  ├─ task/               # scheduler, processes, syscalls
│  └─ user/               # userland standard library
├─ kernel/                # the reference PHI OS that uses lib/
├─ rootfs/                # files copied into the disk image
├─ samples/               # arcade.phi, os.phi, ...
└─ tests/                 # QEMU integration tests (.phi + .expected)
```

---

## Planned for 1.2

What 1.2 has, as it was decided: four things. One piece of the first waits until after 1.2:
raylib's own PHI library (the user, 2026-12-10: "We will wait on raylib"); it's in [Later](#later).

### One name for a C library, or a PHI library where there's no C

Asked for by the user, 2026-12-05, about a program that uses raylib and should run on PHI OS
too. As they wrote it:

```phi
use raylib graphics.philib as rl;
```

The program calls `rl.InitWindow`, `rl.DrawText` and the rest, and never says which system
it's on. Built for Windows, macOS or 64-bit Linux, those are raylib's own functions, in its
library. Built for PHI OS, where no C library can be called, they're the methods of a library
written in PHI (`graphics.philib`) that has the same names.

**What there is in 1.1, tried with the release:**

- `use 'raylib.dll' 'libraylib.620.dylib' 'libraylib.so.620' as Ray;` names a C library's
  file on each system. A `.philib` in that list is refused (`'graphics.philib' doesn't say
  which system it's on`), and a program that calls such a library can't be built for PHI OS
  or 32-bit Linux at all, even from a file nothing there reaches.
- `use graphics;` brings a PHI library's classes in under their own names: it has no `as`
  (`expected ';' but found 'as'`).
- So a program does it by hand: a class of its own with a file for each system
  (`phi.Gfx:MacOS`, `:Windows`, `:Linux64` calling raylib, `phi.Gfx:PhiOS` calling `gui.app`
  and `Draw`). That builds for all four. The raylib calls are written out in each of the
  three files, since a file shared between them is refused when building for PHI OS.

**What it needs:**

1. The compiler: a PHI library as what a name stands for on the systems the C library has no
   file for (PHI OS programs, 32-bit Linux). A call through the name is a C call or a call of
   the PHI library's method, by the system being built.
2. Checking, when a program is built for such a system, that the PHI library has each
   function the program calls, taking and giving the same things: an error that names the
   function if not, as `Sql has no file named for ...` is today.
3. The PHI library itself. For raylib: its 2D drawing, window, keys and mouse on `gui.app` and
   `Draw`, as much as is written. PHI OS has no OpenGL, so the 3D part has nothing under it.
4. The reference, a sample that builds for every system, and tests on each.

**Settled** (the user, 2026-12-07): it's for PHI OS. A PHI program that uses raylib builds
for PHI OS and runs there, on a PHI library that stands in for raylib. It's done last of 1.2's
items and isn't a priority. To test the way a name stands for either, a small example library
is written twice, in C and in PHI, and a program using it is built against each.

Decided from that (2026-12-07, following the user's guidance to choose what's best for the
user):

- A program that uses raylib doesn't change: `use vendor.raylib;` and `Ray` stay as they are.
  The PHI library is named once, beside the C library's files in the binding's quoted list
  (`vendor/raylib/raylib.phi`), as what `Ray` is on PHI OS. The binding says where `Ray` comes
  from on each system, and the program never does.
- The PHI library uses the binding's own structs (`Color`, `Vector2`, `Texture`), so a value
  passes between the program and either side unchanged.
- A function the PHI library hasn't got is an error only where a program calls it, naming
  the function and PHI OS, so a program that doesn't use 3D builds.
- 32-bit Linux isn't a target of it, as the user asked for PHI OS; it calls no C either, so
  it gets the PHI library too (the same rule: wherever no C file can be called).
- The test library: one small C library (a few functions taking and giving numbers, a
  pointer and a struct), built for macOS, Windows and 64-bit Linux, the same functions written
  in PHI, a binding naming both, and one program using it, built for each system and run in
  the combined suite.

**Built: the `use` and the example library** (2026-12-07, at the user's ask: "Not raylib just
the example that's both C and PHI to test PHI's use conditions"):

- `use 'example.dll' 'libexample.dylib' 'libexample.so' example_phi as Example;`: the PHI
  library is a module named without quotes among the files (or first). It's read only when
  building for a system it stands in for: one that calls no C (PHI OS, 32-bit Linux) or that
  the `use` names no file for. Its one `:Library` class, of any name, is what `Example` is there.
- Each call is checked where it's made: the PHI method takes and gives what the C function
  does (a struct may be borrowed or given new), or an error says how they differ; a function
  the PHI library hasn't got is an error only where it's called.
- `tests/clib/example/`: `example.c` (numbers, an i64, an f64, text, a buffer, a struct in
  and out), `example.phi` (the `use`), `example_phi.phi`. `tests/clib/c_example_program` gives
  the same answers from each side (but the line saying which): C on macOS, 64-bit Linux and
  Windows 32 and 64; PHI on 32-bit Linux and on PHI OS (`tests/kernel32_example_library`, in
  plain `phi test`). `tests/phi_library_errors`: a different parameter, a different answer,
  a missing method.
- Not in 1.2: raylib's PHI library itself. It was to be last of 1.2 and not a priority; the user,
  2026-12-10: "We will wait on raylib." What 1.2 has is the way a name stands for either
  library, tested with the example. The library is in [Later](#later).

### FAT32

Asked for by the user, 2026-12-06.

**What there is in 1.1:** FAT16 only (`fs.fat16`). `drivers.disk` takes the first partition of
type 0x04, 0x06 or 0x0E, so a FAT32 partition (0x0B, 0x0C) isn't found at all. `Fat.Mount`
reads a FAT16 boot sector, keeps the whole allocation table in memory as `u16`s, and has the
root folder in a fixed place after the tables. `phi build` (`FatImage.cs`) makes FAT16 of
16 MB to 2047 MB. So a disk stops at 2 GB, and PHI OS's own disk (`tools/disk.sh`, 64 MB) can
grow only that far.

**What it needs:**

1. `drivers.disk`: take partitions of type 0x0B and 0x0C too, and say which kind it found.
2. The driver: FAT32's boot sector (sectors per table as a `u32` at offset 36, the root
   folder's first cluster at offset 44, the FSInfo sector); 28-bit cluster numbers; the root
   as a folder of clusters like any other, so it grows. Mounting either kind by what the boot
   sector says, with the same calls (`Fat.ReadFile`, `Fat.Entries`, `FatPlace` and the rest),
   so programs, `proc.process`, `fs.stream` and `fs.readahead` don't change.
3. The allocation table not kept whole in memory: on a big disk it's megabytes (8 GB in 4 KB
   clusters is 8 MB of table), so it's read and written a part at a time, with the free
   clusters found from the FSInfo sector rather than by reading all of it.
4. `phi build` making a FAT32 partition above 2047 MB, and a kept disk of either kind read
   unchanged.
5. The file calls taking and giving `i64` sizes and offsets (below), in the kernel's, PHI OS
   programs' and the other systems' `OS` calls, and the reference updated.
6. Tests in the combined suite: a FAT32 image made by `phi build` and one made elsewhere
   (mtools, Windows), read and written; a file grown to the limit and a write past it
   failing; a FAT16 disk still working; a file over 2 GB on each other system.

**Settled** (2026-12-06, the user taking the recommendations):

- `phi build --disk-mb` chooses: up to 2047 MB is FAT16 exactly as now (so every build that
  works today gives the same disk), above 2047 MB is FAT32. No switch of its own.
- Long file names (VFAT) aren't part of it. A disk from Windows is still read by its 8.3
  names. Long names would be an item of their own, only if the user adds one.
- Reading and writing aren't limited by PHI's calls (the user, 2026-12-06): a file is as big
  as the file system lets it be, and the same calls work on either kind. `OS.FileSize`,
  `OS.ReadFileAt` and `Fat`'s `FileSize` and `ReadAt` give and take sizes and offsets as
  `i64`, on every system (on Windows, macOS and Linux they stop at 2 GB today too, as an
  `int`). A write that would take a file past what its file system allows (4 GB less a byte
  on FAT32; on FAT16 the disk runs out first) fails as a full disk does, with the call's
  failure value, and leaves the file as it was.
- The same names, not new calls beside them (2026-12-06, as recommended: C's `ftell` and
  `ftello`, `lseek` and `lseek64` show where two calls for one job leads). Every position and
  size in a file is an `i64`: `OS.FileSize`, `OS.ReadFileAt`'s offset, `Fat`'s `FileSize` and
  `ReadAt`, and `Stream`'s `Seek`, `Position` and `Size` (which are `u64` in 1.1; signed, as
  Go's, Java's and C#'s are, so -1 can say "not there" and a subtraction can't wrap round). A
  count of bytes in one read or write stays 32 bits, as it's the room of a buffer. A negative
  offset is refused. Inside a 32-bit kernel positions stay `u32`, which FAT32 never passes.
  A 1.1 program that keeps a size in an `int` doesn't build, and the error says to take an
  `i64`: see [Whole numbers](#whole-numbers-a-number-never-changes-on-its-way-into-another-type).
  (Tried with 1.1: an `i64` into a `u64` builds already, so `u64 where: (Stream.Position: s);`
  is unchanged.)
- `OS.ReadFile`, `OS.ReadFileAt` and `OS.FileSize` work through `Stream` underneath (the user,
  2026-12-06), so the kernel has one way of reading a file.
- One driver for both kinds, reading which it is from the disk. `use fs.fat16;` and `Fat`
  stay the names, so a 1.1 program builds unchanged.
- It doesn't wait for the file system that survives a crash (`FuturePlan.md`), and nothing in
  it is built to be kept by that one.

**Settled too** (2026-12-06, the user taking the recommendations):

- PHI OS programs ask the kernel for a file by a numbered call passing 32-bit registers, and a
  64-bit offset needs two. The 64-bit `SYS_READ_FILE_AT` and `SYS_FILE_SIZE` get
  new numbers and the old numbers keep working, so a program built by 1.1 runs on a kernel
  built by 1.2.
- At most 64 streams are open at once, the kernel's and every program's. `OS.ReadFile` keeps its place in the file itself (a `FatPlace`) and takes no stream's slot,
  so it can't fail for want of one as it never could before.
- `Stream.Open` takes `http://` and `https://`. `OS.ReadFile` and the others stay
  files only, so a program given a path never fetches from the web without meaning to.
- What a program asks the kernel for is checked by the kernel itself before it's used, never
  an error that stops PHI OS. Tested: a program asking for an offset of 5,000,000,000 reads
  nothing (past the end), one below 0 gets -1, and the kernel runs on.
- The driver trusts nothing on the disk (a FAT32 disk may come from anywhere): a chain of
  clusters that loops, a cluster past the end, a file's size bigger than its chain, a root
  folder's cluster out of range, sums of cluster and sector numbers that would wrap; FSInfo's
  free count is only a hint. Each is refused without hanging, and FAT16's driver is looked at
  for the same. Tested with crafted images.
- 32-bit Windows and Linux programs need those systems' 64-bit file calls
  (`SetFilePointerEx`; `_llseek`, `fstat64`).
- Files of gigabytes for the tests: a sparse file made by the test's helper on Windows, macOS
  and Linux; on a PHI OS disk in QEMU a file at FAT32's limit means writing 4 GB through an
  emulated disk, on a Mac of 8 GB running one machine at a time, so those may be a slow group
  of their own rather than in every run.

**Built** (on `phi-1.2`, 2026-12-07; not yet pushed):

- File calls: `OS.FileSize`, `OS.ReadFileAt`'s offset, `Fat`'s `FileSize` and `ReadAt`, and
  `Stream`'s `Seek`, `Position` and `Size` are `i64`s on every system. Windows, macOS and Linux
  use their 64-bit calls (32-bit Linux opens with `O_LARGEFILE` and seeks with `_llseek`);
  `Fat.ReadAt` reads through a `FatPlace` of its own, as a stream does, taking no stream's slot.
  A PHI OS program's two go to `host/files_phios.phi` (a built-in's `OnPHIOS`): its size through
  the new call 47 (which writes the whole size where it's told), its offsets through 1.1's
  call 31, which takes a `u32`. An offset below 0 is -1; one past what a file there can be reads
  0 bytes, as past any file's end does on every system (not -1, as this plan first said). 1.1's
  call 21 still answers. PHI OS's file guard counts 47 as looking. A method can say an `i64`
  answer fails (`throws below 0`), which `OS.FileSize` needs.
- FAT32 in `fs.fat16`: the kind by its clusters, as FAT says; the table through `Entry`, `Next`
  and `SetNext` (FAT16's whole in memory as before, FAT32's a sector at a time, written back to
  every copy); FAT32's root folder a chain from its cluster; an entry's cluster's high half;
  FSInfo's next free as a hint, its count made "unknown" once the table changes; `Append` past
  4 GB less a byte fails; the boot sector's numbers checked before mounting; every walk of a
  chain bounded (FAT16's too: a chain that came round to itself kept `FreeChain` going for ever).
  `drivers.disk` takes partition types 0x0B and 0x0C.
- `phi build --disk-mb` past 2047 (to 131071, the IDE driver's 28-bit sectors) makes FAT32,
  written sparse (`DiskImage`, `FatImage.SparseSpace`); a kept FAT32 disk is brought up to date
  where it is (`FatImage.RefreshInPlace`: a changed program's clusters freed and new ones taken,
  a new program or folder put where there's room, everything else untouched).
- Tests: `kernel32_fat32` (3000 MB, through IDE, virtio and NVMe), `kernel32_fat_crafted` and
  `kernel32_fat32_crafted` (a chain that loops, one that leaves the disk, a file at FAT's most),
  `kernel32_file_offsets` (a PHI OS program's sizes and offsets, 1.1's call too), the rewritten
  `big_file_sizes_program` (2 to 5 GB on Linux, Windows and macOS, a read and an append at 5 GB),
  `file_size_errors`. Checked by hand: a FAT32 disk made by mtools, kept and brought up to date
  by phi (a program put in a new folder), read and written by a kernel, read back by mtools, and
  `fsck.fat` finding nothing wrong with it or with phi's own (its one note: the free count it was
  told is unknown).
- `phi test`: everything passes on PHI OS kernels, macOS, 32- and 64-bit Linux and 32- and 64-bit
  Windows but what failed there before (`vec_lanes` on 32-bit Linux; the Windows VM's window,
  sound and x87 tests); 684 unit tests pass.
- Where the change stopped 1.1 code building: about 20 places in PHI OS and about 45 in the
  libraries' tests kept a file's size in an `int` to read the file whole. That's common enough
  for PHI's library to have it: `user.wholefile`'s `WholeFile.Size` gives the size as an `int`
  (-1 if the file isn't there, -2 from 2 GB up); PHI OS and the libraries' tests use it, and all
  16 of the libraries' test runs pass (PHI-Code-Library `phi-1.2`, PHI OS `phi-1.2`, local).

- A PHI OS program's `Stream.Size` through the new stream call 107 (the whole size, as 47 does
  for `OS.FileSize`); 1.1's 103 still answers.

Not in this, still: long file names (decided), and folders that grow in the kernel's driver (the
host's `RefreshInPlace` grows them).

### Whole numbers: a number never changes on its way into another type

Settled 2026-12-06, under the user's guidance: "many advanced languages like C# have already
solved the problems you face. I want you to make choices that are best for the user. the user
should not have to know what goes on under the hood. the user should be able to trust the
language they are piloting." This replaces the plan of earlier that day (a 64-bit number going
into an `int` without `as`, checked as it runs, with a warning).

**What there is in 1.1, tried with the release (macOS):**

- `int` and `u32` into `u8`, `i8`, `u16`, `i16` and `chr`, and the 8- and 16-bit types into
  each other, are made without `as` and without a word, keeping the low bits: 70000 into a `u8`
  is 112, -1 is 255, `u8` 200 into an `i8` is -56, `u16` 40000 into an `i16` is -25536. Only a
  number written in place that can't fit is an error (`u8 small: 300;`).
- `u32` into `int`, and a negative `int`, `i16` or `i8` into a `u32`, are checked as the program
  runs (`ErrorKind.CONVERT`), even inside `unsafe`.
- An `i64` or `u64` into anything narrower is an error when building, unless written with `as`.
- 64-bit sign changes aren't checked at all: an `i64` or `int` of -1 into a `u64` is
  18446744073709551615, a `u64` of 10^19 into an `i64` is -8446744073709551616 (PHI-Code-Library
  `docs/phi-notes.md`, 2026-12-06).
- Counted with a scratch compiler on copies of the 9 libraries (with the parts of PHI's library
  they use): 128 places cut a number without `as` (69 `u32` to `u8`, 28 `int` to `u8`, 22 `int`
  to `u16`, 9 `u32` to `u16`). About 50 always fit (a mask, `>> 24`, two `u16` flags put
  together); most of the rest split a number into bytes on purpose (SHA-256, TLS, the random
  numbers' pool).

**The rule** (C#'s, with PHI's checked sign changes kept):

1. Without `as`, a number goes into another whole-number type when every value it can have
   fits: a wider type (`u8` into `int`, `u32` into `i64`), a number written in place that fits,
   or what the compiler can see fits (a mask with a number written in place, `& 255` into a
   `u8`; a shift that leaves few enough bits, a `u32 >> 24` into a `u8`; a remainder by a
   small number). What it sees only ever takes an error away; it never changes a value.
2. Into a narrower type, anything else is an error when building, saying both ways out:
   `'b' is a u8, and this is an int, which may not fit; take an int, or write "as u8" for its
   low 8 bits`. As C#'s CS0266. This is new for `int` and `u32` into the 8- and 16-bit types and
   for the 8- and 16-bit types into each other; 64-bit into 32 is as 1.1 has it.
3. A change of sign only (the same width or wider: `u32` and `int`, `u64` and `i64`, `int` into
   `u64`, `i8` into `u8`) is checked as the program runs, as `u32` and `int` are in 1.1: the
   value goes in unchanged, or it's an error that `if call ... throws` catches. Never another
   number. This closes the 64-bit gap. (C# asks for a cast here, which then wraps without a
   word; PHI's check is the safer of the two, and code that mixes `u32` and `int` is common.)
4. `as` is the low bits on purpose: no check and no error, anywhere.
5. `unsafe` leaves out these checks made as the program runs, as it does indexes' and refs':
   in an `unsafe` block a sign change keeps the same bits. (1.1 checks `u32` into `int` even
   there.) Errors when building are the same in or out of `unsafe`.
6. What this does to a 1.1 program is an error when building, never a different result when it
   runs: each line is named, with the fix. `int size: (OS.FileSize: path);` is one: the error
   says to take an `i64`. The release notes list what 1.2 refuses.

**The code PHI has itself** (`lib/`, `tests/`, `samples/`, `docs/examples/`, `vendor/`, the 9
libraries, PHI OS): every line the rule refuses is looked at, not only given `as`. A deliberate
cut gets `as`; one that's a bug (a value that can be too big for the type it goes into) is fixed
and written up. Libraries count warnings as bugs, so nothing is left behind.

**Tests** (in `tests/`, which `phi test` runs together):

- `tools/widths/gen.py` makes `tests/number_conversions.phi` and
  `number_conversions_program.phi`: every whole-number type into every other (and `chr`) where
  the rule lets it in without `as`, at each type's edges (0, 1, -1, -2, the least and greatest,
  one past each in the type it goes into), through a declaration, an assignment, a parameter, a
  result, a struct's field, an array's element and a method value. Each line prints the value or
  the error caught (its kind, line and text). The `.expected` is a run's output, kept once every
  system and both code generators agree.
- The same pairs with `as` (the low bits) and inside `unsafe` (the same bits, no error).
- Errors when building (`.errors` tests): each narrowing pair refused, with its message; none
  for a wider type, a number written in place that fits, or what the compiler can see fits
  (each kind of mask, shift and remainder, and one just too big for each).
- `numbers_checked` and `kernel32_numbers_checked` get the 64-bit sign changes (a PHI OS kernel
  stops with the message; a program ends with -1).
- `phi fuzz numbers` makes conversions without `as` as well, on macOS, Windows and both Linuxes,
  with the optimiser on and off (`PHI_OPT_OFF=all`), and on a 32-bit kernel.
- The file calls: `int size: (OS.FileSize: path);` refused with its message; `i64` sizes of a
  file over 2 GB right on each system.

**Built** (on `phi-1.2`, 2026-12-07; not yet pushed):

- The rule in `Binder.ConvertChecked`, with what the compiler can see fits (`ValueRange`: a
  number written in place, masks, shifts, remainders, divisions, sums and products whose range
  fits, a counted loop's counter). Results of `i64` and `u64` methods are held to it too, and a
  call's answer (`call x is Name;`, `if call x is Name throws err`) goes in by it: in 1.1 that
  went in unchecked.
- The check made as it runs, for every width, in all three generators (the 32-bit x86 one,
  the IR's 64-bit x86 and ARM ones). 16-bit code (a boot sector) has no errors, so no checks,
  as in 1.1.
- Tests: `number_conversions` (kernel and program: every pair the rule lets in, every place a
  value goes, `unsafe`), `number_conversion_fits` (what's seen to fit, and its values), and
  `number_conversion_errors` (what's refused); the expected output of the first two is worked out
  by `tools/widths/conversions.py`, not taken from a run. The number fuzzer makes conversions
  without `as` too.
- Every line the rule refuses was looked at: 146 in PHI's library, 2 more once call answers
  were in it, about 30 in its tests and samples, 28 in the 9 libraries (PHI-Code-Library
  `phi-1.2`, local) and 2 in PHI OS (`phi-1.2`, local). Each was a cut on purpose (bytes of a
  number, a pixel, a lower-cased letter, a clamped sample) and says `as` now; none was a bug.
- Found on the way, written up in PHI-Code-Library `docs/phi-notes.md` for the user: `int -
  u32` is a `u32`'s sum, so `0 - 2147483649` is 2147483647 even in an `i64`.
- The reference, the C programmers' guide and `docs/releases/1.2.0.md` (a draft) say the rule.

**Built too (2026-12-07, the user: "Get working on the fixes"):**

- An `int` and a `u32` together (C#'s rule, with what the compiler can see): unsigned when the
  `int` can't be negative, an `int` when the `u32` is below 2^31, else an `i64`. An `i64` and a
  `u64`: the same, else an error naming both `as`. `&`, `|`, `^` stay unsigned (bits). `-x` of a
  `u32` is an `i64`; of a `u64` an error. Numbers written in place whose answer doesn't fit their
  type are an error (`0 - 2147483649`), as in C#. 16-bit code keeps 1.1's rule (no `i64`s there).
- A counted loop's counter is known from its start and its limit's type when the limit isn't
  written in place (`while int i: 0; i < count; i++;` is never negative).
- A method gives back an 8- or 16-bit `[end: value]` as itself (`Largest<u8>` is a `u8`); an
  early `return` of something wider that may not fit says to write `as` or declare the result.
- Lines changed: in PHI 38 (library 25, tests 11 and the vector tests' generator, samples 2), in
  PHI-Code-Library 11, in PHI OS 2 (its browser); most were digits read as `n * 10 + (c - '0')`, written
  now `n * 10 + c - '0'`. Tests: `mixed_signs`, `mixed_signs_program`, `mixed_signs_errors`.
  `bench/maps` and `bench/strings` needed `as u32` too (found by building them; `phi test` doesn't).
- Measured (2026-12-07), the compiler before (ad9925c) and after: instructions counted in QEMU
  (`phi test --bench`, 54 measures) 0.05% more in all; the most, finding a session +8.7%, is a
  `u32` compared with an `int` from `Random` that the compiler can't see is never negative, now
  compared as `i64`s (12 instructions more each in 32-bit x86; one on 64-bit systems).
  Comparing names ignoring case +2.5% (`Lower`/`Upper` give a `u8` now). On macOS, the 13
  `bench/` programs built by each, run alternately, best of 15: each within 0.4%, the same
  output.

Tested (2026-12-07): `phi test` passes on PHI OS kernels (QEMU), macOS, 32- and 64-bit Linux
(Lima) and 32- and 64-bit Windows (the VM), except what fails there anyway: `vec_lanes_program`
and `vec_lanes_v2_program` aren't built for 32-bit Linux by 1.1 either, and the Windows VM has no
desktop or sound (`window_program`, `sound_program`) and gets x87's last digits wrong in 32-bit
programs (`float_paths`, `ir_floats_program`), as it did before. 684 unit tests pass. `phi fuzz numbers`
(600) and `phi fuzz code` (300) on macOS: 0 wrong (on Linux through Lima, x87 compares are
mis-emulated, as tests/README.md says). Committed as d6c9fcd.

The file calls and FAT32: see the FAT32 item.

**An evaluation of PHI's code** (2026-12-07, the user: "lets turn this into a general
optimization evaluation. Create the app in phi. Then create it in ASM. Then compare and take
notes"): [bench/relay](bench/relay/NOTES.md), a game server's packet work in five parts, in PHI,
in ARM64 assembly by hand and in C. PHI took 3.21 times the assembly's time, and takes 2.05
times now (1.57 times faster). Changed on the way:

- The `+8.7%` above: an `int` and a `u32` compared in 32-bit code are a sign test and a 32-bit
  compare (both generators); the session count is back where 1.1 had it.
- An `i8` or `i16` with a `u32` follows the rule too (1.2 had covered `int` only, so `i8 x: -1;`
  equalled a `u32` of 4294967295). `heap_lists` needed `as u32`; no library line did.
- `s.len` reads a method's own `str`'s kept length (the text part 4.6 times faster).
- Division by a constant: ARM, 32-bit methods, and a parameter that's a constant once written
  in place. A class's variable just written is reused in its block (64-bit, ARM).
- `total++ v + x` with an `i64` on the right names `total` in its message.

What was found and not changed, ranked, is in the notes' last part: proving bounds checks away
(half of the packing part's time), reading what a loop doesn't change once, arguments in
registers, a CRC on ARM's instruction, ranges that follow an `if`. Done since, at the user's
go-ahead: `x// v` and the other compound assignments follow the number rule as C# does (39
lines in PHI, 2 in netlib; an `as` where the count was already checked). Each needs the user's say. Tested: `phi test` 1181/1183 (the two `vec_lanes` on
32-bit Linux), both Windows, PHI OS's tests and builds, the libraries' 16 runs, 684 unit tests,
fuzz code and numbers (200 each, macOS) 0 wrong.


**Parsers audited** (2026-12-07, the user: "Go ahead you have permission"): PHI's code that reads
what the network or a disk gives through pointers (IP, TCP, DHCP, DNS, TLS 1.3, DER and X.509,
HTTP, FAT16 and FAT32, the disk), and `new` and the heaps. Eleven problems fixed, each with a
test where one can send it (`new_too_big_program`, `kernel32_new_too_big`, five more cases in
the `fat_crafted` tests). The write-up, with what triggers each, is kept outside the repository
until a release has the fixes. Not audited yet: netlib, weblib, imagelib, fontlib, medialib,
PHI OS's browser. Next: `phi fuzz` for parsers (malformed records, packets, answers and disk
images on the checking heap), then bounds checks made cheaper (merged, never left out).

**Parsers fuzzed** (2026-12-08): `phi fuzz parsers` (DNS answers, certificates, TLS 1.3 messages
and records, HTTP replies, each input ending against an untouchable page on the checking heap),
`kernel32_fat_fuzz` and `kernel32_fat32_fuzz` (120 rounds of a disk changed where it keeps its
numbers, then used), and `kernel32_net_options` (DHCP and TCP options that run past the end).
Found and fixed: a certificate whose date isn't digits stopped the program (1.2's checked
conversion of a year of billions; `X509.Parse` now refuses such dates), a `WriteFile` on a disk
that wasn't mounted saved a table it never read, and a second `Mount` kept the last disk's
buffers and caches. Every fix of the audit now has a test that sends its input. 300 programs on
macOS and 100 on each Linux, 0 wrong after the fixes.

**Bounds checks made cheaper** (2026-12-08): on ARM a check against a length `cmp` can't take
reads it from a register given it once (relay's message writing 1.23 times faster). Not merged:
a merged check fails before the stores before it and names the wrong line, and C# keeps index
errors exact (bench/relay/NOTES.md says what doing it exactly would take).

### Faster code: checks proved away, and the code generator's small things

Asked for by the user, 2026-12-08, taking the recommendations of the relay evaluation
(`bench/relay/NOTES.md`, "Found, not changed"). After the rest of the parser audit.

1. **Where the text is still slow.** relay's text part is 3.07 times the assembly's time after
   the 4.6 times of 2026-12-07; find what's left before changing anything else.
2. **A bounds check left out only where the compiler proves it can't fail**, as C#'s JIT does,
   so an index error stays exact everywhere it can happen. The cases: a counted loop's index
   below a length it can't pass (`while int c: 0; c < 4096;` over an array of 4096, or
   `c < a.len` where `a` isn't changed in the loop; 32-bit x86 already does the first, ARM and
   x64 don't); an index whose range fits (`(slot + 1) & 4095`, `x >> 20`, from `ValueRange`);
   and an index inside `if i < a.len` or after a guard that leaves (`if i >= a.len return;`).
   That last needs a variable's range after an `if`, which also lets 1.2's number rule take
   a value checked by a guard without an `as`. With every check out relay goes from 647 ms to
   529 (1.22 times faster): the most this can give it. Tested: each rule with an index just
   inside and just past, a fuzzer comparing checked and proved builds, and the parser fuzzers.
3. **The code generator's small things** (no change of rule): a byte stored without narrowing
   it first, `y * 64` as a shift, an index into 24-byte items as an add and a shift, a limit
   kept in a register for the loop, a class's variable written three times in a block stored
   once, and the library's CRC-32 on ARM's `crc32` instructions.

Each measured three ways (relay, `phi compare` against C and C#, QEMU's counts) and tested on
every system. Not in 1.2 (in Later): reads a loop doesn't change taken before it, and arguments
in registers.

**Step 1, done (2026-12-08):** relay's text part is building its lines (60 ms of its 86), not
hashing them (24 ms, as C): ten `phi_grow_store` calls a line, the line copied from a temporary
into `line`, and its length lost in the copy and measured again (`bench/relay/NOTES.md`). The
hash loop's extra instructions cost next to nothing on the M1, beside the multiply each byte waits
for. So the text part's next step is building text, not its loop.

**Step 2, the first part done (2026-12-08):** `IndexExpr.Proved`, set by the binder, honoured by
both generators: an index whose every value `ValueRange` puts inside the limit (a counted loop's
counter, a mask, a shift, a remainder that fit; arithmetic that may wrap falls back to its whole
type), and a str's character at a counter its loop keeps below the str's length (`BelowLength`: the
method's own str, the body only reading and writing its characters). relay: 21 checks fewer, the
same output, and the same time (each was a well-predicted branch beside other work). Tests:
`opt_proved_program` (proved and still-checked cases, each error on its own line; the same output as
the compiler before), `ProvedIndexTests` (11). Not yet: adjacent checks (pack's 12 stores at
`pos` to `pos + 11`, a parameter's range), an array parameter's `.len`, ranges after an `if`.

**Text built straight into its str (2026-12-08):** a declaration's (or `is`'s) text put in one value
at a time, not built aside and copied, its length kept: relay's text part 1.40 times faster.

### The optimisation plan

Written at the user's ask, 2026-12-08 ("write a plan for optimization. Then start with the options
that have the fewest downsides"), from `phi compare` (PHI's time over clang -O2's: 1.14 all told;
over C#'s: 0.73) and relay (1.80 times the hand-written assembly's). In order of how few downsides
each has, the first done first. Every step the same way: measured before and after (relay,
`phi compare --runs 10`, QEMU's counts), the program's output the same as with the compiler
before (its tests, a test of its own, the fuzzers), on every system; one commit each.

| # | What | Where it shows | Downsides |
|---|---|---|---|
| 1 | **Text built in one go**: a text's length worked out at most, room made once, each value written in place (numbers written there, not each by a call) | strings (C# 1.86 times faster), relay's text (the assembly 2.19 times) | next to none: the text is the same; each write still checks its room, so a bound too small is slower, never wrong; the bound capped |
| 2 | **The code generator's small things** (step 3 above): a byte stored without narrowing it first, `y * 64` as a shift, `* 24` as an add and a shift, a constant or a limit made once for a loop, a class's variable written three times in a block stored once, the library's CRC-32 on ARM's `crc32` instructions | most rows a little; crc | few: each a rule of its own, checked against the compiler before |
| 3 | **Small inner loops unrolled** (2 to 4 times) on ARM, loads and stores paired (`ldp`/`stp`) | pixels (clang 1.62 times faster), crc, sieve, sort, relay's unpack | a bigger program (so only short inner loops, only where it's measured faster); the iterations left over need their own tail; an index error must stop where it does now, with the steps before it made (easy where the checks are proved, else not unrolled) |
| 4 | **Why interp's class variables stay in memory** (`pc`, `sp`, `bp`), then kept in registers through the loop where the rules allow (written back before every call, lock and throw; never a `volatile` one) | interp (clang 1.40 times faster, C# 1.50) | another thread or an interrupt handler would see a change late: the rules must be right, and a mistake shows only with threads. Looked into first, built only if it's sound |
| 5 | **Map lookups: a few bits of each key's hash beside its index**, so a key that isn't there, and most collisions, are told without reading the entries | maps (clang 1.86 times faster; PHI already 2.2 times faster than C#) | a little more memory an entry; the map's order kept (it's insertion order, as C#'s) |
| 6 | **The heap: blocks of a few sizes kept ready** (size classes), measured on its own first | lists (C# 1.78 times faster) | more memory held back; every program uses the heap, so it's tested hardest of all (the checking heap, the fuzzers, PHI OS) |
| 7 | **Arguments in registers** for PHI's own methods | fib (clang 1.38 times faster), sort, every call | a change of calling convention (`.philib` files rebuilt, assembly blocks that read arguments change); arguments aren't in the frame when a program stops; the most work and the most risk. In 1.2 (the user, 2026-12-09: "Go ahead with both step 6 and 7. It can be added to 1.2") |

**Step 1, done (2026-12-08/09):** text built in one go on ARM (85b7e02, c3dddf4, 8de4a15): room made
once, each value written where the last ended; texts written in the program, whole numbers, strs
by name; a str that grows, and one with a size (in one go when the most fits, else a value at a
time as before). relay's text part 1.69 times faster; `phi compare`'s strings 1.36 times (now 0.67
of clang -O2's time).

**Step 2, done (2026-12-09):** multiplies by 2^k and (2^up + 1) * 2^k as shifts, a narrowing after
a fitting mask a copy, a class variable written again with only arithmetic between stored once
(not in a program with a volatile), a loop's big numbers given a register once (f5d35ba, 655094e).
relay's world 1.03 times faster. Left out: the CRC-32 instructions, as an assembly block takes its
values through class variables, which threads calling `Crc32.Add` at once would share; it waits for
assembly blocks that take arguments.

**Step 3, built (2026-12-09):** `IrUnroll` (ARM, `PHI_OPT_OFF=unroll`): a loop of one small block
(12 instructions at most, calling nothing, nothing that can throw but its index checks) with a
step of a number and a test of `i < n`, done four times a time round when four more are certain
(checked in 64 bits), the body as it was otherwise; each copy's own values its own. pixels 1.21
times faster (0.41 s to 0.34 for 2000 rounds); the browser engine's program 0.67% bigger. Test:
`opt_unroll_program`. Loads and stores in pairs (`ldp`/`stp`) not yet.

**Step 4, looked into (2026-12-09): not the class variables.** interp's `pc` and `sp` are kept in
registers through its loop already (IrBuilder's held class variables, as the loop writes them);
only `bp`, which it reads and never writes, was read from memory each time. Held too (read
before the loop and after each call, never written back, none the loop's test reads), interp took
the same time (0.92 s both), so it was taken out again: a thread rule's risk for nothing. What's
left between PHI and clang there is the dispatch: every case jumps back to one `cmp`, table load
and `br`, where a compiler can give each case its own copy of the dispatch (each then guessed
apart). That would be a step of its own, not in this plan yet.

**Step 5, tried (2026-12-09): no gain.** The key's hash's high bits in its place, above its index
(`(hash & ~mask) | (i + 1)`), so a place that isn't the key's is told without reading `hashes` or
`keys`: maps took the same time (0.15 s both). Its 100,000 keys' arrays (keys, hashes, places,
about 1.3 MB) are in the M1's caches, so those reads cost next to nothing; what's left against C
is more likely the calls each lookup makes (Get, Hash.Of, FindHashed, their arguments through
memory: step 7). Taken out again.

**Step 6, measured (2026-12-09): the lock, not the sizes.** lists spends three quarters of its time
in Heap.Alloc and Heap.Free (sampled), and their blocks of up to 512 bytes already wait on a list
of their size (heap_kept), so size classes are there. The same heap with `locked heap_lock` taken
out (for measuring only): lists 0.36 s to 0.25, 1.44 times faster, quicker than clang -O2's 0.279;
the code inside is the same, so it's the lock's atomic swap and release, about 2.75 ns a call. The
lock can't simply go: a program's threads, the system's audio callback and a C library calling a
method back on a thread of its own all reach the heap. What tcmalloc and .NET do: each thread its
own small cache of freed blocks by size (on PHI's thread block, x28 on ARM), taken from and given
to without a lock, the shared heap (locked) only when it's empty or full. Not started: it changes
the heap every program uses, on every system; the user's to say.

**Step 6, built (2026-12-09, the user: "Go ahead with both step 6 and 7").** Two parts:
- *One thread: the lock as x86 has it.* x86 already took a lock with a plain store while a
  program has one thread (`phi_threads_many`, set before a second thread can run PHI code);
  ARM didn't, and paid `swpa`'s acquire on every new and free. Now it does too (A64Generator's
  LockI; the flag in throw.s, set by threads.s before `pthread_create`, by foreign.s for a
  thread of C's, and by `_main` in a program C calls back). lists 0.35 s to 0.28 (1.25 times
  faster; clang -O2 0.279). Given back with `stlr` either way: a plain store measured no faster.
- *More than one: each thread's own blocks* (tcmalloc's and .NET's way). lists' work over four
  threads took 3.2 s against 0.35 on one: nine times as long, every thread waiting on the
  heap's lock. Now each thread keeps freed blocks of up to 256 bytes on lists of its own
  (program_heap.phi's ThreadHeap, which its block points at: +1008 in 64-bit code, +1016 in
  32-bit; `OS.ThreadHeap` gives it, or 0 while there's one thread, so a program with one keeps
  the heap exactly as it was). A full list goes to the heap whole and an empty one takes a whole
  one back, so the lock is taken once in some hundreds of calls and moving a batch reads none
  of its blocks (a first try that moved half a list a block at a time made one thread 1.3 times
  slower). Counts for refs are taken 1024 at a time, so every block's is still its own. A
  thread's last instructions (each system's threads.asm, `phi_thread_gone`) give its lists back.
  Over four threads 3.2 s to 0.11 (29 times faster); two 1.8 to 0.19; one worker 0.35 as before.
  What it costs: a thread holds at most 8 KB of each size (256 KB if it used all 32), which other
  threads can't have meanwhile; used_blocks and used_bytes catch up with a thread's news and
  frees when it next takes the lock (exact once threads have gone); two threads freeing the
  same block at the same moment is no longer always caught (one after the other still is).
  Test: `heap_threads_program`.
  On x86 (the Linux session's Intel Core Ultra 9 185H, one core, best of 9): OS.ThreadHeap in
  every new and free sent Heap.Alloc and Heap.Free to the 32-bit generator, which doesn't take
  it, so lists as a 32-bit program went 0.226 s to 0.304 (and 64-bit 0.233 to 0.253: the call
  was 3.7% of it). Since 2b6ff49 new and free test a flag user.threads sets, and no more until
  a thread has started: 32-bit 0.234, 64-bit 0.233. (2b6ff49 kept the flag in Heap, so a program
  with a heap of its own and threads no longer built: `phi fuzz parsers` builds every program on
  the checking heap, and all 100 failed. A heap of one's own needs only Alloc and Free, so the
  flag is `Threaded.started` now, in a module of its own, memory.threaded: 7d91d3e.)
  Found on the way: the checking heap (samples/own_heap) counted its blocks with `++` and `--`
  outside any lock, so threads lost each other's counts and threads_program said "heap as it
  was: 0" on it, before step 6 too. Its counts are `atomic` now (dcc25b5).

**Step 7, measured first (2026-12-09): registers aren't where fib's time goes.** fib's code by
hand on the M1, three ways: its argument also passed in x0 (the store kept), 0.40 s, as before;
in x0 only, no store, 0.41; as it was but with the frame made only past `if n < 2 return n`,
0.37. The M1 hands a value stored a moment ago to the load that reads it back at no cost worth
measuring, so a calling convention changed, every `.philib` built again and old ones refused,
would buy nothing here; it isn't built. clang's fib (0.29) is quicker for another reason: it
makes `(fib: n - 1) + (fib: n - 2)` a loop with a running total, calling itself half as often.
So step 7 became what measured faster:
- *Built: a method's frame made only where it's needed* (ARM, A64Generator's Frameless): a method
  that may return at once (fib's `if n < 2 return n`) whose first block and the block that
  returns need nothing of the frame (no call, nothing that can stop with an error, every value
  in a register, no --debug) makes it where the rest begins, as clang's do; the early way out is
  a load of its argument, a compare, a branch and `ret`. fib 0.40 s to 0.34 (1.18 times faster;
  clang -O2 0.29). Test: `opt_early_return_program` (the same output as the compiler before).
- *Tried, not built: clang's running total.* `[end: (Fib: n - 1) + (Fib: n - 2)]` made a loop
  that adds Fib: n - 1 to a total and goes round with n - 2 (a pass of its own, for + * & | ^,
  making the call for real every 1024 times round so a method that never stops calling itself
  still runs out of stack): 0.37 s against 0.34 without it. It halves the calls but makes each
  one dearer (four kept registers to save, and no frameless way out); tightened by hand, 0.36,
  and 0.33 only with the argument in a register as well. Not worth a pass.
- *Arguments in registers on x86:* not measured, as nothing here times x86 code (Lima's Linux
  is ARM; the Windows VM's x86 is emulated). Chips from AMD's Zen 2 and Intel's recent ones pass
  a stored value to its load as the M1 does; older ones (Skylake) take 4 to 5 cycles, so it may
  pay there. Timed since by the Linux session (Intel Core Ultra 9 185H, Redwood Cove; fib's x64
  code edited by hand, each version at 4 to 8 code offsets, since moving fib 0-14 bytes alone
  moves it between 0.262 and 0.316 s): the argument in edi, 0.314-0.375 s; in edi with no rbp
  frame, 0.282-0.329; as built, 0.262-0.316. No gain on this chip either; Skylake and AMD before
  Zen 2 untested. The frame made only past the early return, on x64: 0.341-0.355, slower at every
  offset, so it stays ARM's alone. (IrUnroll tried on x64 there made matrix 1.63 times slower,
  from registers spilled; on ARM matrix takes the same with it and without, 85 ms.)

**After the plan (2026-12-09).** The x86 passes the Linux session built and timed (6da9f50 a loop's
test and a `when`'s dispatch copied where a block jumps back to it, IrTails; f923fef a loop's
index arithmetic kept as running totals, IrStrides; 68dd5d7 an element's index stepped as a
pointer once checks before the loop show it can't wrap; eba0cb3 text built in one go on x64):
PHI's time over gcc -O2's all told 1.14 to 0.99, over C#'s 0.72 to 0.64 (its Intel Core Ultra 9).
On ARM:
- *A `when`'s dispatch copied where its cases jump back* (IrTails with `tests: false`, f18ed66):
  interp 0.872 s to 0.474 (1.84 times faster), the dispatch step 4 found. A loop's test copied as
  well made collatz slower on the M1, so ARM copies only dispatches.
- *maps* (91d3766), profiled first: Set 33%, Grow and its copying and zeroing 30%, Remove 20%,
  lookups 17%. Set looked for a key and then looked again to place it; it now places a new key
  where the looking stopped (1.15 times faster alone). Remove looked four times (Find, Unplace's
  own search, then the last key taken out and put back to fill the gap), where the last key's
  place doesn't change, only the number in it: it now looks once, and renumbers the last key
  where it is. Grow places the keys in a loop of its own. maps 0.152 s to 0.121 (1.26 times
  faster); on x86 (the Linux session, best of 15, pinned) 64-bit 0.212 to 0.151 (1.40 times),
  32-bit 0.274 to 0.199 (1.38 times), the same at three code offsets. Tried, not kept: an array's room looked at inline on ARM before calling
  phi_array_grow (the same time: the M1 makes an always-taken call nearly free). New test
  `map_churn`: 80,000 sets, gets and removes checked against plain arrays (the map before
  passes it too, and a Remove broken on purpose fails it).

**Found along the way (2026-12-09).**
- *vec_lanes hadn't built since 7 December.* It wrote 2^63 into an i64 lane, which 1.2's number
  rule (d6c9fcd) refuses; a test that builds for no system runs where its failure shows, and with
  a Linux machine to hand that's 32-bit Linux, which says vec isn't there yet. So the "two that
  always fail" there were hiding it, and vec went untested for two days. A vec's lanes didn't
  follow the rule either (`vec<i64> v: 0x8000000000000000` built as -2^63, `vec<u32> v: -1` went
  in without a word): both fixed in 9ec1e5e, and the whole suite passes now, 1232 of 1232.
- *threads_program's lines mixed on 32-bit Linux*, 4 to 9 runs in 200, back to 1.1.0. Lima runs
  32-bit x86 programs under QEMU's user mode, which keeps one set_thread_area entry for all
  threads where Linux keeps one each; a thread set its own as it began, so two starting together
  could load each other's block, and the log's lock, telling threads apart by their blocks, let
  both in. clone gives a thread its block now (CLONE_SETTLS, as a C library does, c9eb729): 0 in
  600. Linux itself was never wrong here; a thread no longer runs on its parent's block either.
  64-bit programs under QEMU mix lines too, and about one run in 200 then hangs with three threads
  spinning: the same with 1.1.0 (3 mixed and 1 hung in 200 both ways). There a thread's block
  comes from fs, which QEMU keeps for each thread, so not that cause. On real x86 (the Linux
  session's Core Ultra 9, 22 threads, not pinned) threads_program ran 21,000 times as a 64-bit
  program and 21,000 as a 32-bit one, 10,000 of each with 80 threads on 22 CPUs: none wrong,
  none hung (1.1.0's: 1000 of each, none). So it's QEMU's; the likeliest way is a lock given back
  with a plain store, right under x86's store order, seen out of order on the ARM host.
- *`else if`* read as an if inside the else that never closed, reported at the method's end; it
  says to write `elif` where it's written now (55ba3d0).

Not done at all: a multiply and an add fused into one instruction (clang's way in mandelbrot),
as it changes a float's last digits; PHI and C# keep them apart.

## 1.2.1

The user, 2026-12-17 ("Lets put it in 1.2.1"), after PHI Media's assessment of PHI
(`PhiMediaPlayer/assessment.md`, written on the Linux PC 2026-12-13 to 16) was checked against
1.2.0: its one bug, and the error messages that misled. Notes: [docs/releases/1.2.1.md](docs/releases/1.2.1.md).

- [x] **A compiled library's catches on 64-bit Linux in a program that calls C.** Its code reached
  the thread's block through `fs` (`X86Generator.BlockSegment` chose by the unit, and a library
  calls no C), which such a program leaves to the C library, so every catch inside a `.philib`
  was lost there. Library code on 64-bit Linux uses `gs` now and every 64-bit Linux program
  sets it (`x86_64_linux/threads.asm`); `CompiledLibrary.AbiVersion` 1.4, so a 1.2.0 `.philib`
  is refused with "build it again". Test `tests/clib/c_library_catch_program` (fails on 1.2.0).
- [x] **Messages:** `xc:best:0` written for `xc:(best:0)` (it said `xc` was an int); a name or
  method without its class that several classes have (it said "unknown name"); `[M: ... : vec<u8>]`
  refused (`FitResult` made any declared type but a number, pointer or float an int); a failed
  `[end: value]` cascading to "can't print a nothing" at its calls; vec in 32 bits naming macOS;
  "a int" → "an int". Tests `index_name_errors`, `vec_program` (Doubled's header).
- [x] **An expression quoted whole** (found building the browser with 1.2.1, 2026-12-17): `Written`
  quoted a span that ends before the brackets closing round its last part (`3 * (2 << (f & 7`);
  it takes in the brackets the text leaves open, at either end (`(a) + (a)`), and a fix that
  says `as` or puts it in a sum brackets it (`WrittenAs`, `WrittenPart`). In `index_name_errors`.

The user, 2026-12-17 ("All bug fixes etc go in 1.2.1"), after a second pass over the assessment
(its addendum on loops, and what the first pass hadn't tried):

- [x] **A fault in C code** (found trying the assessment's "no line" on a fault): on macOS the
  program went round its fault handler for ever (the throw wrote through `x28`, C's register
  there; the guard caught only a fault at `phi_fault_entry` itself); on 64-bit Linux and Windows a
  catch round the call caught it, past C's frames, with no line. Now it stops, as C# does, naming
  the line of the call into C: macOS follows the frames (`faults.s`), Linux and Windows note each
  call's place in the thread's block (`PHI_THREAD_C_CALL`: +1000, +1012 in 32-bit; `EmitOutsideCall`);
  32-bit Windows lets C's own handlers have it first (`SetUnhandledExceptionFilter`), 64-bit can't:
  its exception dispatch unwinds by tables PHI's code hasn't, and a fault left to C's handlers
  ended the program silently (tried in the VM). A fault in the throw's own code
  stops (`phi_throw_end`); 64-bit Linux catches `SIGILL` and `SIGBUS` too. Test
  `tests/clib/c_fault_program`.
- [x] **The thread warnings see a caller's lock:** a method every call of which is in a `locked`
  block (or in such a method) isn't warned about (`CalledHoldingALock`). `data.crc32`'s table,
  made on first use (a race, which the new AVIF test found), is written into the library.
- [x] **Vector code of more loops** (the addendum's loops): a shift by a count the loop doesn't
  change (masked to the width), `>>` of what's worked out in 32- and 64-bit lanes, and 8- and
  16-bit elements widened into 32-bit lanes (`MemKind.V32`/`V64`: `movss`/`movsd`, `ldr s`/`d`).
  `vec_loops_program` has each (generated by `tests/support/vec_loops.py`, against the loop as
  written: macOS, 64- and 32-bit Linux, plain and x86-64-v2). `PHI_IR_TRACE` prints on macOS.
  `roundsd` for `Float.Round` and the rest with `--x86-64-v2` (`ir_fpu_program`).
- [x] **The libraries' warnings** (PHI Code Library, its branch `phi-1.2.1`): imagelib's
  `ImgReader`, medialib's decoders' own errors, `MdAvif` one picture at a time. PHI Media's build
  went from 73 library warnings to 2 (both right: its loader uses `Img.error`).

- [x] **ARM's reads and writes of class memory are ordered** (the user, 2026-12-18: "Start on 2
  and 3. We will add those to 1.2.1"). The memory model promises each thread's writes are seen
  in order, and a flag set with `atomic` and read plainly says a record is ready; ARM's plain
  `ldr`/`str` don't. A litmus test on the M2 (one thread `data:i` then `flag:i`, the other waits
  for `flag:i` and reads `data:i`) saw it out of order in every run: 1 to 24 in 819,200 with a
  plain flag, 38 to 234 with an atomic one. Decided: keep the promise (a program right on x86 is
  right on ARM), for a class's memory, where flags are (every `atomic` in PHI's library, the Code
  Library and PHI OS is on a class variable), in a program that may have another thread
  (OS.ThreadCreate anywhere in it, C that may call back, a compiled library): a read is `ldr`
  then `dmb ishld`, a write `stlur` (FEAT_LRCPC2, every Apple CPU), a vec's write `dmb ish`
  first; `A64Generator.Order.cs`. A program with one thread is as it was. Measured: `ldapur`
  for reads, tried first, made the benchmarks 1.21 times slower all told (interp 2.4, whose
  stack through `sp` was taken for class memory, crc 1.29: `ldapr` is ~4 times `ldr` where the
  next read depends on it, an M2's; `ldr` + `dmb ishld` costs nothing there), and what a
  pointer reaches stays plain (as C#'s), ordered by the class variables round it; docs/language.md
  says so, and that a flag in an object is tested with `atomic ... when`. After: 0 in 20 runs.
  Tests `tests/memory_order_program` (fails built by 1.2.0 on the Mac), `OrderTests`. A read of
  a class variable no method writes or takes the address of (a literal table) loses its barrier
  once the whole program is written (`DropOrders`; each method notes what it writes,
  `NoteWrites`); a compiled library keeps them all. medialib on four threads (vbench `nt4`, best
  of 3, checksums the same): AV1 720p/1080p 0.98/0.99, HEVC 1080p 0.98, H.264 1080p 1.045; 20
  runs each then put H.264 at 1.007 (622 to 626.5 ms mean), and taking groups of barriers out of
  the listing by hand put it on medialib's CABAC tables (`MdH264.renorm`, `next_mps`,
  `next_lps`, made by the first `New`) and `MdH264Rec.tr_ok`, not the `MdH264Fast` hooks (2 ms
  of it): written into the library (1.2.1's medialib), 622.0 ms, level. bench/ (one thread each):
  the same code but where ARM's `IrRanges` takes checks out, the same times (0.99 to 1.00).
- [x] **ARM runs `IrRanges`:** after the peephole, as x64; a check whose limit ARM's `limits`
  step gave a value (a big number) is read as that number, and what only the checks read goes
  (`RemoveDead`). `RangesTests` runs its cases on ARM too. A check whose limit is a value that's
  always one number is read as that number on x64 too: one x64 listing of 160 changed
  (`same_place_program`'s copy of one fixed array into another, both counts known).

- [x] **`Float.Sqrt` on x86 is `sqrtsd`** (X86Generator.Ir.cs, X87I fsqrt), where it was the
  x87's `fsqrt` through memory. A program sets the FPU to 53 bits (`EmitFloatReset`, 0x27F),
  and threads take it from the thread that made them (Linux) or start with it (Windows), so
  PHI's own code rounded once; code C calls finds C's 64 bits on Linux, and an exact model of
  64 then 53 differs from one rounding about once in 2000 roots. Seen in Lima with the FPU set
  to 0x37F: `...1309066658` for `...57`. `tests/ir_fpu_program` takes five such roots with the
  FPU at 0x37F (x64 blocks `Extended`, `Double`).
- [x] **`crypto.aes`'s tables written in** (`aes_te0` to `aes_te3`, no `MakeTables`), and
  language.md's Cryptography says each class is for one thread at a time. Not done: the round
  keys per key, which was the plan, as every crypto class keeps its working state in the class
  (ChaCha20, Poly1305, AesGcm's GHASH, bignum, X25519, EC, X509; even Sha256's `sha_w`), so a
  key of AES's own would make nothing safe on two threads. PHI OS's browser does TLS on one
  thread (its video thread and pool do no network). Crypto's state in objects is for after 1.2.1.

What the assessment asked for that waits (some already here): a warning for a `u8` appended to
a `str`, `OS.Arguments` as an array, a way to wait for a thread to be woken, lanes moved
about in `vec` (interleave), a library's thread warnings quieted, symbols and DWARF on Linux (H8),
`NASMENV=-O1` by default, `use` paths (#10, the user's to raise). Wrong in it: PHI has methods
that take types (it said there were no generics), `ind` is in the reserved words' table, 64-bit
code allocates registers (1763 of the media suite's 1772 methods; it said there was no register
allocation) and works out floats in SSE (it said x87).

- [x] **The Windows PC's run** (2026-12-19, from source): 756 units, `phi test` 1508/1510 (a full
  disk; the 32-bit `web_program` taken by Defender as `Wacatac.B!ml`, as in 1.2.0's notes), C
  library tests for what it has DLLs for (C fault test, `--debug`, `cdb`), vec loops with and
  without `--x86-64-v2`, the Code Library's but medialib's media tests. Found and fixed: `phi build`
  stopped with .NET's stack trace when Defender took `program.bin` (now a plain error,
  `Builder.Assemble` and `Program.cs`); the media tools wrote references with CR LF (now `\n`,
  PHI-Code-Library). `phi compare` level with 1.2.0 but 32-bit `strings` 1.17 times faster: the
  same program code, the runtime's routines at other addresses.

The 1.2.1 work is done. What's left is the release itself, in
`~/Documents/prj/phi-1.2.1-release-plan.md`: the draft's zips, the Linux PC's run on them, the
Windows zip's check, then `main` and publishing, each at the user's say.

After 1.2.1, only at the user's say:
- PHI Media's `ImgReader` in `view.phi`'s Load (its repo; the user, 2026-12-19: after the release).
- Crypto's working state in objects, so its classes can be used from several threads.
- The assessment's requests above.
- Steadier timings: 32-bit `strings` moves by 1.17 with where the runtime's routines sit (the
  runtime's hot loops aren't aligned); `lists` takes 3 to 4 times as long inside a whole
  `phi compare` pass on Windows as alone, in 1.2.0 too.

## Later

These come after the basics work:

- **raylib on PHI OS:** a PHI library that stands in for raylib where there's no C (its 2D
  drawing, window, keys and mouse on `gui.app` and `Draw`), so a program that says
  `use vendor.raylib;` builds for PHI OS too. 1.2 has the way a `use` names a PHI library
  beside a C one ("One name for a C library, or a PHI library where there's no C", above),
  tested with a small example library; the raylib library itself was held back from 1.2
  (the user, 2026-12-10)
- **Graphics:** done: a linear framebuffer through QEMU's Bochs VBE adapter (`drivers.vbe`),
  drawing and the VGA font (`gfx.draw`, `gfx.font`), and the keyboard and mouse on their
  interrupts (`drivers.input`), and windows for programs with a desktop and widgets
  (`gui.*`). Still to do: other fonts (and text bigger than 8x16 that isn't blocky)
- **64-bit long mode:** done for Linux and Windows programs; kernels stay 32-bit until a
  real cloud machine needs them. An **ARM** back end is done for macOS programs
  (2026-11-18: `CodeGen/A64/`, from the intermediate form, assembled by Apple's clang);
  still to do on ARM: Linux programs, and kernels (QEMU's `virt` machine).
- **Networking:** done: PCI, an RTL8139 driver, ARP, IPv4, ICMP, UDP, DHCP, DNS, a TCP
  client, HTTP/1.0, and a TLS 1.3 client for https (`lib/phi/net/`, `samples/web.phi`) with
  its cryptography (`lib/phi/crypto/`: SHA-256, HMAC, HKDF, AES-128-GCM, ChaCha20-Poly1305,
  X25519, random numbers), the server's certificate checked (`crypto.x509`), and listening for
  connections. Still to do: the e1000 card, and interrupts instead of polling
- **Sound:** done: an AC'97 driver (`drivers.ac97`), a synthesizer for songs written as text
  in the style of MML (`audio.synth`: 4 voices, square, pulse, triangle, sawtooth, sine and
  noise), WAV files with resampling (`audio.wav`), `audio.sound` to play them from a kernel,
  system calls and `play`/`volume` commands in PHI OS, `samples/music.phi`, and tests that
  check QEMU's recording of the card. Still to do: interrupts instead of polling (so music
  keeps going without `Sound.Pump`), recording, Intel HD Audio, and compressed formats
- **More hardware:** AHCI, PS/2 → USB, ACPI shutdown (PCI enumeration is done: `drivers.pci`)
- **C compatibility:** call C functions and link C object files (a README goal). **On hold**
  until every other feature in this plan is implemented.
- **Self-hosting:** rewrite the PHI compiler in PHI, so development can go on on PHI OS.
  **Under way since 2026-12-22**, as PHI 1.5: [SelfHostPlan.md](SelfHostPlan.md). (It was on hold
  until a release was out: the user, 2026-11-18.) What it needs was looked at then: an assembler of PHI's own (NASM doesn't run on PHI OS; this is what PHI-Assembler is
  for), long file names on PHI OS, maps keyed by an object, starting other programs from a
  Linux or macOS program, and most usefully methods that can see the variables of the method
  they're written in (the C# compiler has some 2,300 of them).
- **A first release:** one `.zip` with the `phi` command and the docs in it, needing only the
  outside tools (NASM, QEMU, clang on a Mac). Next (the user, 2026-11-18).
- **Real hardware and UEFI boot**
- **Running on Linux, Windows and macOS** as ordinary programs: done on all three (Linux and
  Windows in 32 and 64 bits, macOS on Apple Silicon); see [Running on other systems](#running-on-other-systems)

- **Faster code, after 1.2** (from the relay evaluation, `bench/relay/NOTES.md`): a value a loop
  reads but doesn't change read once before it (C# does; a loop waiting on another thread's
  variable is why it's held back: start with reads the loop's own test doesn't use, or settle
  a `volatile`). PHI's own methods taking their arguments in registers on x86: no gain timed on
  the M1 or an Intel Core Ultra 9 (Redwood Cove); only if older x86 chips (Skylake, AMD before
  Zen 2) show one.

- **Small things 1.2's checking found, after 1.2** (the Windows PC with the zip, 2026-12-11):
  `phi fuzz parsers` makes Windows ask about the firewall for every program it makes, as
  each is a new `.exe` that listens on a port (`ParserFuzzer.cs`, `Tcp.Listen`): have the
  fuzzer's programs listen on 127.0.0.1 only, which Windows doesn't ask about (to try there
  first). `phi test` sets a test aside when the C library it calls isn't on the computer
  (`TestRunner.MissingLibrary`, 0xC0000135 on Windows), and says FAIL when a 32-bit program
  finds the library in 64 bits only (0xC000007B; QEMU for Windows has a 64-bit `zlib1.dll` in
  its folder, which is on the PATH): set that aside too. Two `phi build`s of one program into
  one folder at once: one ends with an unhandled `IOException` reading `obj/program.bin`
  (`Builder.Assemble`), where it should be an error line.

- **Overflow caught as the program runs** (proposed 2026-12-07, the user agreeing it comes after
  1.2): a whole-number sum, difference or product that its type can't hold (`u - 5` for a `u32`
  of 3, an `int` past 2147483647) is an error when it runs, which `if call ... throws` catches,
  as Swift does (and Rust's debug builds), and as PHI already does for an index out of range and
  a change of sign into another type; `unsafe` leaves the checks out. C# wraps by default, and
  PHI does today. To settle first: how code that wraps on purpose (hashes, checksums,
  cryptography, random numbers, tick differences, CRCs) says so (Swift's `&+`, C#'s
  `unchecked { }`, or a word of PHI's own, as `unsafe` is for memory, not arithmetic); whether
  `x++ 1` and the other changes in place are checked too (the reference says they wrap); and
  vector loops. To count first, as for 1.2's rules: the lines in PHI, PHI-Code-Library and PHI OS
  that wrap on purpose. To measure: the benchmarks before and after, as it's a check after each
  sum, difference and product.

---

## Future scenarios for development

The long-term goal is a professional language that a AAA game studio could choose. The
phases above built the basics. The scenarios here are large, real projects that show
what is still missing on the way there. Each one lists what PHI already has for it, what
it lacks, and milestones that end in a demo, like the phases do.

Each gap is marked with the kind of work it needs:

- **Library:** written in PHI, in `lib/phi/`
- **Compiler:** code generation or the build, with no change to the language
- **Language:** new syntax or rules, documented in [docs/language.md](docs/language.md)
- **Platform:** booting, hardware, and where PHI runs

A gap that shows up in more than one scenario is worth more than one that doesn't. Those
are collected under [Gaps shared by the scenarios](#gaps-shared-by-the-scenarios).

### Scenario 1: an operating system that is an MMORPG server

**The idea.** A kernel with one job: running the server for a massively multiplayer game.
It has no shell or desktop. It boots, starts the network, and runs the game's tick loop:
accepting players, simulating the world and saving their progress.

**What PHI has for it today**

- A single-purpose kernel is what PHI already builds: `phi.Server:Kernel` with a 1000 Hz
  timer for a fixed tick, and no processes needed.
- Packed structs, `Net.Get16`/`Put32` and pointer math in bytes map straight onto a wire
  protocol.
- Bounds checks, the unmapped page 0 and single-owner objects mean a malformed packet
  can't corrupt memory.
- `f32`/`f64` for positions and physics, `i64`/`u64` for currency and IDs.
- SHA-256, HMAC, ChaCha20-Poly1305, AES-GCM, X25519 and `crypto.random` (RDRAND under
  QEMU) for login tokens and encrypted traffic.
- QEMU tests with input scripts, which could drive simulated clients.

**What's missing**

| Area | Today | The server needs | Kind |
|---|---|---|---|
| TCP | Client only; at most 4 connections, each with an 8 KB buffer in the kernel's 512 KB; `Write` waits for each segment to be acknowledged; segments out of order are dropped | Listen and accept; thousands of connections with buffers on the heap; a sliding window; keeping segments that arrive out of order | Library |
| UDP | One port listened on at a time, and one datagram held: anything that arrives before it's read is dropped | Sockets with a queue each; many clients on one port | Library |
| Network card | RTL8139 only (100 Mbit), polled, an 8 KB receive ring | Interrupts; bigger rings; virtio-net (what cloud machines offer) and e1000 | Library, Platform |
| Network in programs | Kernels only | Game logic in user programs, so a crash in one zone doesn't stop the others | Library (system calls) |
| Surviving errors | A bad index, a null pointer or running out of memory stops the whole machine on the panic screen | A bad packet or a broken quest stops only the work it was part of (one request, one zone), and the server goes on | Language, or Library through programs |
| Several CPUs | One core; the kernel isn't preemptive; no kernel threads | Zones, physics and the network on separate cores | Language (atomics, locks), Compiler, Platform (APIC, starting the other cores) |
| Memory | 32-bit; the heap is a quarter of RAM (at most half); first-fit `Heap.Alloc` walks every block (100,000 objects was too slow to build in the objects tests); a fixed array holds at most 16384 elements | Many GB; pools for objects made and freed every tick | Library (pools, a faster heap), Platform (64-bit) |
| Saving | FAT16 on a 16 MB partition, 8.3 names, folders that don't grow, no journal, a polled disk | Player data that survives a crash or a power cut | Library (an append-only log, a journal, or a database reached over the network) |
| Security | TLS client only, certificates not checked, no password hashing | Server-side TLS for logins; PBKDF2 or Argon2 | Library |
| Speed | Every value goes back to memory after each statement; no optimizer; no SIMD | Interest management and physics for thousands of entities each tick | Compiler |
| Building blocks | No generics, no hash map, no interfaces; errors are `-1` or `false` | Maps from player and entity IDs; kinds of entity that share behavior; errors that can't be ignored | Library (a map), Language |
| Measuring | No profiler; nothing times a test | Tick time and memory per player, watched as the code changes | Compiler, Platform (`phi test`) |
| Running it | QEMU only | A host or cloud machine | Platform (works now as QEMU with KVM on a Linux host, with ports forwarded) |

**Benchmarks for the server's data**

Each kind of data a game server handles has a benchmark (`phi test --bench`, see
[tests/README.md](tests/README.md#benchmarks)), so every phase shows what it changed for
the server. Each benchmark prints what it worked out, checked against a Python model of
the same work, so a change that makes it faster by breaking it shows too. Counts are
instructions (2026-10-29, after S3); QEMU ran about 2 billion a second on the computer
they were measured on, so a tick at 20 a second has room for about 100 million.

| Data | Benchmark | What it measures | Instructions each |
|---|---|---|---|
| World state | `bench_world` | moving an entity one tick (`f32`) | 158 |
| | | putting an entity in a grid of cells | 91 |
| | | finding the entities near one (its cell and the 8 around it) | 2,064 |
| | | a distance with a square root | 61 |
| Network messages | `bench_messages` | packing / unpacking a 10-byte move | 123 / 119 |
| | | a snapshot of 1,000 entities, 125 of them moved | 61,000 in all |
| | | finding a packet's session by address and port (`data.map`) | 176 |
| | | signing a 64-byte packet with HMAC-SHA256 | 84,000 |
| Text | `bench_text` | hashing a name and adding it to a map / finding it again | 667 / 330 |
| | | building a chat line with `str` | 922 |
| | | looking for 5 words in a chat line, ignoring case | 13,400 |
| | | comparing two names ignoring case | 483 |
| Player records | `bench_players` | picking up an item into a 40-slot bag | 1,092 |
| | | sorting 1,000 scores for a leaderboard | 491,000 in all |
| | | saving / loading a 36-byte record, with a CRC-32 | 1,590 |
| NPC logic | `bench_ai` | an A* path across a 64x64 map | 289,000 |
| | | a timed event into and out of a heap | 1,049 |
| | | a loot roll on a table of chances | 101 |
| Memory | `bench_memory` | heap / pool / map (see S2) | 690 / 144 / 116 |
| Security | `bench_crypto` | PBKDF2 (1,000 rounds), X25519 (a TLS handshake's key) | 39 M / 109 M |
| The tick | `mmo/bench_tick` | one tick of the mmo world with 500 players: moves, creatures, the grid, a STATE each (S7) | 5.4 M |

What stands out:
- **Signing every packet with HMAC-SHA256 costs too much:** 1,000 players sending 20
  packets a second would take 1.7 billion instructions a second for that alone. A server
  wants a cheaper per-packet check (Poly1305 with a session key, from `crypto.poly1305`),
  and S6.
- **Calling a small method is a large part of many costs.** The chat filter calls
  `Text.Lower` for every character it compares, and that's most of its 13,400. Inlining
  small methods (S6) is aimed at this.
- **Finding nearby entities is the biggest cost of a tick:** about 4 million for 2,000
  entities. That fits a tick now, but grows with how crowded the world is, so it's the
  one to watch as worlds get bigger.
- **Pathfinding should be rationed:** about 300 A* searches fit in a tick's budget, so NPCs
  share paths or search less often, as on any server.
- Disk writes aren't measured: the disk finishes in real time on the host, so the counts
  change from run to run. S4, which builds saving, measures them its own way.

**Milestones**

These are reached through [Development phases](#development-phases) S1–S11; each
milestone names its phases.

1. **A demo server on one machine** (Phases S1–S4; done 2026-10-29, `samples/mmo/`). UDP sockets with queues, an interrupt-driven network
   card, a pool allocator for entities, a hash map, and an append-only save file. A small
   client (a PHI kernel in a second QEMU, or a program on the host) moves a character
   around.
   *Done when:* a test boots the server and several scripted clients, each client sees the
   others move, and after a restart the server has their positions back.
2. **Hundreds of players** (Phases S5–S7; done 2026-11-01: 300 players hold 20 ticks a second). A TCP server (listen, accept, a sliding window), register
   allocation in the code generator, and interfaces: this scenario is the kind of code
   item 3 of "Where things stand" was waiting for before choosing a design.
   *Done when:* a load test with hundreds of simulated clients holds a fixed tick rate,
   and `phi test` reports the tick time so a slowdown fails it.
3. **Ready to run for real** (Phases S8–S11). Errors contained to one request or zone, several cores,
   64-bit mode, virtio-net, and server-side TLS with certificates.
   *Done when:* an hour of malformed packets from a fuzzer doesn't stop the server, and it
   boots on a cloud machine without QEMU.

### Gaps shared by the scenarios

With one scenario this list is short. It grows as scenarios are added, and what's on it
are the strongest candidates for the next phase of the roadmap.

- **An optimizing code generator**, register allocation first, then SIMD. Speed is the
  first thing a studio asks about.
- **Several cores:** threads, atomics and locks in the language.
- **Containing errors** without stopping the machine.
- **Generic containers and interfaces.**
- **64-bit mode** and more than 4 GB of memory.
- **Measuring:** timing in `phi test`, and a profiler.
- **C compatibility** stays on hold (see [Later](#later)), but every AAA scenario will meet
  it: engines, middleware and platform SDKs are written in C and C++.

### Development phases

These phases reach the scenarios' milestones. Each is marked with what it serves:
**shared** phases close a gap every scenario has, so they carry over to scenarios written
later; the others are for one scenario. The same ground rules as the main phases apply:
every phase ends with a demo that boots in QEMU and an automated test that checks it, and
everything that works today (the samples, PHI OS, PhiOS and every test) keeps working.

| # | Phase | Serves | Kind | Demo at the end |
|---|---|---|---|---|
| S1 | Measuring | Shared | Platform, Compiler | `phi profile` names the slowest lines; a benchmark that gets slower fails |
| S2 | Building blocks for servers | Shared | Library | 100,000 objects from a pool and a map, fast |
| S3 | UDP for servers | Scenario 1 | Library, Platform | Several kernels on one virtual network trade datagrams |
| S4 | Saving, and the first server | Scenario 1 | Library | Milestone 1: clients see each other move; positions survive a restart |
| S5 | TCP for servers | Scenario 1 | Library, Platform | Hundreds of connections from a load tester |
| S6 | An optimizing code generator | Shared | Compiler, Language | `Draw.BlendRect` back in PHI, as fast as the assembly |
| S7 | Interfaces | Shared | Language | Milestone 2: entity kinds checked as one interface; a fixed tick under load |
| S8 | Containing errors | Shared | Language, Library | An hour of fuzzing doesn't stop the server |
| S9 | Several cores | Shared | Language, Compiler, Platform | Zones on 4 cores, faster than on 1 |
| S10 | 64-bit | Shared | Compiler, Platform | The test suite passes as 64-bit kernels |
| S11 | Running for real | Scenario 1, shared | Library, Platform | Milestone 3: boots on a cloud machine with TLS logins |

Measuring comes first, because every later phase (S6 most of all) needs numbers to show it
helped. Interfaces (S7) come after the server code of S2–S5 exists, since that code is
what the design is chosen from.

#### Phase S1: Measuring

Goal: know how fast PHI code is, and notice when it gets slower.

1. **Benchmarks in `phi test`.** A test prints `bench NAME VALUE` lines on COM1, and
   `phi test --bench` compares them with a saved baseline (`NAME.bench`), failing when one
   is more than a set amount worse. Run benchmarks under QEMU's `-icount`, so the count
   of instructions, not the host's speed, decides the time and results repeat.
2. **A tick timer for programs:** `OS.GetMicros` (or the timestamp counter, `rdtsc`) for
   timing short pieces of code.
3. **A sampling profiler.** `phi profile file.phi` runs the program with the timer
   interrupt recording `eip`, then maps the addresses back to PHI source lines (the
   generated `.asm` already shows each line above its code; NASM's listing gives the
   addresses).
4. **First benchmarks:** heap allocation, `Draw.FillRect`/`BlendRect`, SHA-256, AES-GCM,
   X25519, the synthesizer, and a TCP download from `phi serve`.

**Done when:** `phi profile samples/web.phi` lists the source lines that take the most
time, and making a benchmarked routine slower on purpose fails `phi test --bench`.

**Status: done (2026-10-29).** See [tests/README.md](tests/README.md#benchmarks).
- [x] `test.bench` (`lib/phi/test/bench.phi`): `Bench.Start`, `Bench.Stop: name` and
  `Bench.Count` on the timestamp counter, for kernels and programs
- [x] `phi test --bench`: runs the `bench_*` tests under `-icount shift=0,sleep=off` and
  compares each count with `NAME.bench`, failing one more than `--tolerance` (2%) over;
  `--save-bench` keeps new counts, and the first run saves them. Plain `phi test` leaves
  `bench` lines out of the comparison. The counts are exactly the same from run to run.
- [x] `phi profile`: samples the registers through a second QEMU monitor (about 1,500 a
  second), maps each address to its PHI line, method or library routine through NASM's
  listing (`-l`), and reports the busiest lines and methods, idle time (`hlt`) and time in
  user programs; with a window, or headless with `--input` or `--seconds`. Works for
  kernels and 16-bit programs. The generated `.asm` now names each method's class and file
  (`; method Fat.Mount (lib/phi/fs/fat16.phi)`), which the profiler reads.
- [x] Benchmarks: `bench_memory` (heap), `bench_crypto` (SHA-256, AES-GCM, ChaCha20,
  X25519, checked against Python's results), `bench_draw` (fill, blend, lines, circles on
  an image in memory) and `bench_synth` (one second of four voices)
- [x] xUnit tests for bench lines and baselines, register parsing, and address maps (a
  written listing and a real kernel's)
- Differs from the plan:
  - No `OS.GetMicros`: `Bench.Count` (the timestamp counter) times short pieces of code, and
    under `-icount` it's exact. Real microseconds need the counter's speed measured against
    the timer, which is worth doing when something needs wall-clock time.
  - No TCP download benchmark yet: how many times the kernel polls depends on the host
    network's timing, so the count changes from run to run. It belongs with S5, which
    rewrites TCP.
  - The profiler samples from outside (QEMU's monitor) rather than from the timer
    interrupt, so the program needs no changes and 16-bit programs work too.
- First numbers worth knowing for S2 and S6: one X25519 key is about 109 million
  instructions (optimized C needs a few hundred thousand cycles), and 92% of it is one
  method (`X25519.Mul`), three-quarters of that on one line. Allocating 2,000 heap blocks in a
  row costs 38 million instructions, because each `Alloc` walks every block before it.

#### Phase S2: Building blocks for servers

Goal: the containers and allocators a server uses on every tick, in the library.

1. **`memory.pool`:** fixed-size blocks for one struct type, with allocate and free in
   constant time, and checks for double frees like the heap has.
2. **A faster heap:** free lists by size class in front of the first-fit heap, so
   `Heap.Alloc` no longer walks every block.
3. **`data.map`:** a hash map from `u32` keys to `u32` values (an ID to an index or a
   pointer), growing on the heap. Without generics a map stores numbers; a second key
   type (text) comes when something needs it.
4. **`data.queue`:** a ring buffer of fixed-size records, for packets and events.
5. **Password hashing:** PBKDF2 on the existing HMAC-SHA-256 (`crypto.pbkdf2`).

**Done when:** a test makes and frees 100,000 objects from a pool and the faster heap, and
fills a map with 100,000 IDs and finds each one, with benchmarks from S1 recording all
of it, and `Heap.used_blocks` back to 0.

**Status: done (2026-10-29).** See [Memory](docs/language.md#memory-32-bit-kernels).
- [x] `memory.pool`: `New: size per_chunk`, `Alloc`, `Free`, `Delete`; memory from the heap
  a chunk at a time, a list of free slots, and a tag on each slot that catches a double free
  or a free into the wrong pool. 144 instructions to allocate, 65 to free.
- [x] A faster heap, in kernels and programs alike: free blocks are on 28 lists by size
  (found with `bsr`), so `Alloc` no longer walks every block, and memory is zeroed with
  `rep stosd`. Allocating with 2,000 blocks in use went from about 19,000 instructions
  to about 700, and it stays there at 100,000.
- [x] `data.map`: u32 keys to u32 values, open addressing with Fibonacci hashing, doubling
  at three-quarters full, and rebuilt at the same size when removed keys pile up; `Next`,
  `KeyAt` and `ValueAt` walk it. About 116 instructions to find a key.
- [x] `data.queue`: a ring of fixed-size records: `Push`, `Pop`, `Front`, `Drop`
- [x] `crypto.pbkdf2`: PBKDF2-HMAC-SHA256, checked against RFC 7914 and Python's `hashlib`;
  the password's HMAC start is worked out once and copied for each round
- [x] Tests `kernel32_pool`, `kernel32_map`, `kernel32_queue`, `crypto_pbkdf2`, and
  `kernel32_program_data` (all three containers in a user program); `bench_memory` makes
  and frees 100,000 objects from the heap and from a pool and fills a map with 100,000
  IDs, and `bench_crypto` times PBKDF2
- Differs from the plan:
  - The size lists replace the walk over every block rather than sitting in front of it;
    blocks are still kept in address order, so `Free` merges neighbors as before. Freeing
    costs more than it did (about 290 instructions instead of 167), since it keeps the
    lists.
  - `Pool.Alloc` and `Queue.Front` return a `u32`, as `Heap.Alloc` does, so storing the
    result in any `ptr<T>` doesn't warn about one kind of pointer becoming another.
  - A queue isn't safe between an interrupt handler and the rest of a program. S3 needs
    that for the network card, and will add it there.

#### Phase S3: UDP for servers

Goal: a kernel can serve many clients over UDP without losing datagrams it had room for.

1. **Interrupts for the RTL8139:** frames are taken from the card on its IRQ
   (`OS.SetIrqHandler`), not only when something calls `Net.Poll`.
2. **A bigger receive ring:** the card supports 8, 16, 32 or 64 KB; use 64 KB.
3. **UDP sockets:** `Udp.Open: port` gives a socket with its own queue (`data.queue`), any
   number of ports at once, `Udp.Receive` that returns at once when nothing is waiting
   (for a tick loop) and `Udp.SendTo`. `Net.Listen`/`WaitUdp` stay for old code.
4. **Several machines in one test.** `phi test` boots a server and client kernels on one
   virtual network (QEMU's `-netdev socket` or a hub), each with its own expected output,
   and passes when all of them do.

**Done when:** a test boots a server and four clients that each send 1,000 numbered
datagrams, and the server receives every one that the network delivered, counted per
client.

**Status: done (2026-10-29).** See [The network](docs/language.md#the-network-32-bit-kernels).
- [x] `drivers.rtl8139` on its interrupt: the handler moves frames from the card's ring
  into a queue of up to 256 in the driver (`frames_dropped` counts what doesn't fit), and
  `Receive` takes them from there, with interrupts off while it does. `Receive` also empties
  the ring itself, so a kernel with interrupts off still gets its frames. `Net.Poll` and
  everything above it still run outside the interrupt, so the network code didn't change.
- [x] A 32 KB receive ring (from 8 KB)
- [x] `net.udp`: `Udp.Open: port queue` (0 picks a port), `Receive` (never waits), `Wait`,
  `SendTo`, `Close`; each socket has its own `data.queue` of `UdpDatagram`s and counts what
  it `dropped`. `Net.Listen`/`WaitUdp` still work for a port with no socket (DHCP uses them).
- [x] `Net.Start: address mask router` uses that address without DHCP; the ARP table holds
  32 addresses (from 8), and an IP packet from a machine on the same network teaches the
  ARP table its Ethernet address, so a server can answer a client without asking first
- [x] `NAME.machines` in `phi test`: the test and the kernels it lists boot at once on one
  network (`VirtualNetwork`, a hub that QEMU joins with `-netdev socket`), each with a MAC
  address of its own and a `Machine` class saying which machine it is; each must match its
  own `.expected`
- [x] `net_udp`: a server and four clients each sending 1,000 numbered datagrams; the server
  gets all 4,000, in order, nothing dropped, while resting 2 ms between looks
- Differs from the plan:
  - A 32 KB ring, not 64 KB: with a 64 KB ring the card ignores the setting that keeps
    each frame in one piece, and 32 KB plus the driver's queue is plenty.
  - The clients in `net_udp` rest 1 ms after every five datagrams. At full speed four of
    them send far more than one server handles, and it dropped about 70% (counted, as it
    should); UDP has no flow control, so pacing belongs to the game's protocol.
  - The hub is in `phi test` (C#) rather than QEMU's multicast networking, which needs
    multicast to work on the host; the hub works the same on every computer.
  - Records are copied whole into and out of each queue (about 1.5 KB at each step, three
    steps per datagram), however small the datagram. A way to fill a queue's slot in place
    would save that, if S5's load tests show it matters.

#### Phase S4: Saving, and the first server

Goal: Scenario 1's first milestone.

1. **Appending to a file** (`Fat.Append`) without rewriting it, and a flush that writes the
   FAT and the folder entry, so a file is whole up to its last flush.
2. **A bigger FAT16 partition** chosen at build time (up to FAT16's 2 GB), for save files.
3. **A save log:** records appended as players change, read back in order at boot; a
   torn last record (power cut mid-write) is found by a checksum and ignored.
4. **`samples/mmo/`:** a server kernel (a world, players in a `data.map`, a fixed tick,
   UDP) and a client kernel that moves a character and draws the others with `gfx.draw`.
5. **A protocol written once:** packet structs in one file the server and client both `use`.

**Done when:** Scenario 1's milestone 1: a test boots the server and several scripted
clients, each client sees the others move, and after a restart (the input scripts'
`reboot`) the server has their positions back.

**Status: done (2026-10-29): milestone 1.** `phi run samples/mmo/server.phi`.
- [x] `Fat.Append`: adds to the end of a file, filling its last cluster and then new ones;
  writes the data, then the FAT (only if it took a new cluster), then the size, so a stop
  part way through leaves the file as it was, and frees clusters an earlier stop left past
  the end
- [x] `data.crc32` and `fs.savelog`: records of one size, each with a CRC-32; `Read` calls a
  method for each, oldest first, and stops at one cut short or damaged (`torn`); `Clear`
- [x] `samples/mmo/`: `protocol.phi` (the messages, which both sides `use`), `server.phi`
  (players in a pool and a map, a 20-a-second tick, moves saved to a log as they happen,
  and the log read back and compacted at start-up) and `client.phi` (joins, moves with the
  arrow keys, draws everyone with `gfx.draw`, and joins again if the server goes quiet)
- [x] Its test: the server and three clients; each client moves five steps, sees the
  others move, and checks the squares on its screen; the server restarts on the same disk
  and each client comes back where it was (8 s)
- [x] `phi run` of a program with `NAME.machines` boots every machine on one network, each
  in a window; `phi test` with no folder also runs the samples that have tests
  (`mmo/server`); each machine of a network test can have its own `.input` and `.contains`;
  the class each machine gets is now `Machine` (`number`, `count`, `address`, `first`)
- [x] Test `kernel32_savelog`: 300 records, a torn one, a restart, reading back, `Clear`, and
  a file that fills its cluster exactly
- Differs from the plan:
  - No bigger partition yet: a save log of players is a few KB, so 16 MB is plenty for
    now. The image builder's layout is fixed constants and keeps the whole image in
    memory; a 2 GB partition needs it to compute the layout and write the image in pieces.
  - A client that sends JOIN again before the first WELCOME comes back gets two; it now
    counts only the first (the test found it).

#### Phase S5: TCP for servers

Goal: thousands of TCP connections, at a useful speed.

1. **Listen and accept:** `Tcp.Listen: port` and `Tcp.Accept`, with connections kept on
   the heap (not in the kernel's 512 KB), and no fixed limit of 4.
2. **A sliding window:** `Write` sends as much as the other side's window allows and keeps
   it until it's acknowledged, with a retransmit timer per connection, in place of
   waiting for each segment.
3. **Segments out of order** are kept and joined when the gap fills, in place of dropped.
4. **virtio-net:** a driver for QEMU's `virtio-net-pci`, which is much faster than the
   RTL8139 and is what cloud machines offer.
5. **A load tester on the host:** `phi load` (in `Phi.Cli`) opens hundreds of connections to
   the kernel through QEMU's forwarded ports and plays scripted clients.
6. **Logins:** the server checks names and passwords (`crypto.pbkdf2`) over TCP.

**Done when:** `phi load` holds 500 connections to `samples/mmo/` for a minute, every byte
sent arrives in order, and the S1 benchmarks show the TCP download from S1 got faster.

**Status: done (2026-10-29).** Done in three parts: (a) the TCP server, (b) virtio-net, (c)
`phi load` and logins. `phi load samples/mmo/server.phi --connections 500 --seconds 60`:
500 of 500 logged in, 29,958 lines answered over the minute, all in order, 500 quit,
250,195 frames on the network; answers took 3 ms on average (685 ms at most).
- [x] (a, 2026-10-29) `net.tcp` rewritten for servers, with the client calls unchanged
  (`net_http` still fetches over TLS):
  - `Listen: port backlog`, `Accept` (never waits), `Waiting`, `Send` (never waits: what
    fits in the buffer), `Address`; connections on the heap (up to 1,024, each with 8 KB
    each way), found through a `data.map` of their addresses and ports
  - a send buffer: as much goes out as the other side's window allows, and what isn't
    acknowledged goes again from the oldest byte (200 ms, doubling, 8 tries); a zero window
    is asked again a byte at a time
  - segments that come early are kept (one run of them) and joined when the gap fills
  - `Close` sends what's left and a FIN without waiting; the connection lingers until
    the FIN is answered (or 5 s), driven by `Tcp.Tick` from `Net.Poll`
  - `lose 1 in N` in a `.machines` file makes the test network lose every Nth frame
  - test `net_tcp`: a server and three clients sending 64 KB and 32 KB each way at once,
    losing one frame in 40; every byte arrives in order, segments are sent again and
    kept early, and every connection closes
- [x] (b, 2026-10-29) `drivers.virtio_net`: the virtio-net card through its legacy PCI
  interface (two shared rings, 256 receive buffers given to the card at Start, frames moved
  to a queue on the card's interrupt as the RTL8139 driver does); `drivers.nic` uses
  whichever card the machine has, and `net.net` and `net.dhcp` go through it. `--nic virtio`
  for `phi run` and `phi test`, and a `card virtio` line in a `.machines` file. Every
  network test runs on both cards (`net_tcp (virtio)`), and `net_http` passes over virtio
  too. The test network is now a switch (it learns where each Ethernet address is), as
  real networks are.
  - Found on the way: reading the card's 16-bit count of returned buffers a byte at a
    time could catch it half changed and read entries the card hadn't written yet; and
    with no interrupt, a card whose buffers were all full stopped taking frames, which
    held up every machine on the network. Both are fixed, and the tests caught both.
- [x] (c, 2026-10-29) `samples/mmo/lobby.phi`: logins over TCP (port 4001) with accounts
  kept as PBKDF2 hashes with a random salt each, in a save log; `say` and `quit`. `phi
  load` boots the server with load-client kernels (`lib/phi/test/load.phi`, 100
  connections each) on one network: every connection logs in, says a line a second and
  checks the answers come back in order, and quits; `--profile` samples the server
  meanwhile. `Tcp.Connect` now picks a local port no other connection to that server
  has (100 connections from one machine could repeat one).
- Differs from the plan:
  - The load comes from PHI kernels, not from the host through QEMU's forwarded ports:
    QEMU's user network on Windows waits on its sockets with `select`, which takes at most
    64, so it couldn't hold more than 64 connections from outside.
  - The RTL8139 ring is back to 8 KB: the 32 KB ring from S3 stopped taking frames the first
    time it wrapped round under load (the profiler and counters in `phi load` found it).
    With the interrupt emptying it into the driver's queue, 8 KB is enough.
  - PBKDF2 in the lobby uses 100 rounds, not the thousands a real server would: 500
    logins at 1,000 rounds are about 20 billion instructions in today's code. Raise it
    after S6.
  - No TCP download benchmark: S1 left it here, but the counts of a download depend on
    the host's timing. `phi load`'s numbers are the TCP measure instead.
  - No congestion control (slow start, backing off when frames are lost): on a local
    network the window is the limit that matters. The internet needs it.
  - Only one run of early data is kept at a time; a second gap waits for the first to
    fill. That covers a single lost segment, the usual case.

#### Phase S6: An optimizing code generator

Goal: PHI code fast enough that hot routines don't need assembly.

1. **`volatile` first.** Phase 2 left it out because generated code never keeps values in
   registers between statements; once it does, device memory needs it. Add it, and use
   it in every driver, before anything else here.
2. **A backend interface.** Phase 1 put this off until there was a second backend to
   compare against; the optimizer and the 64-bit backend (S10) are that reason. Split
   the generator so both share the work that doesn't depend on the CPU.
3. **Registers for values within a statement,** then **register allocation across a
   method** for its variables (class variables stay in memory, since interrupt handlers
   share them).
4. **Constants folded, small methods inlined** (`Net.Get16` and the like), and **bounds
   checks removed** where the index is proved in range (a `while` over `.len`).
5. Every behavior test passes unchanged; the S1 benchmarks measure each step.

**Done when:** `Draw.BlendRect` goes back from assembly to PHI at the same speed, and the
S1 benchmarks for crypto and drawing are at least twice as fast as before S6.

**Status: paused (2026-10-30)** to work on what the language and OS can do; optimizing
comes back later. Where it stopped, against before S6: X25519 3.2 times faster, PBKDF2 1.55,
AES-GCM 1.5, SHA-256 1.4, ChaCha20 1.4, `line` 1.6, `fill circle` 1.3. Left: a third
register and temporary values in registers (what `BlendRect` in PHI needs), more constant
folding, and (2) the backend interface, which S10 needs first.
- [x] (1) `volatile` before a variable, a field or a pointer (a reserved word now); the
  network drivers mark the memory their cards write. It changes no code yet, since every
  read still goes to memory; it's there before the register allocator needs it. Tests
  `volatile`, `volatile_errors`.
- [x] (3, first part) A constant or a 32-bit variable on either side of arithmetic or a
  comparison is used as the instruction's operand (`cmp eax, 32`, `add eax, dword [x]`)
  instead of going through `ecx` or the stack. Every benchmark got faster, by 5% to 21%:
  X25519 14%, AES-GCM 19%, the synthesizer 21%, a heap allocation 10%.
- [x] (3, second part) A method's two busiest variables live in `esi` and `edi` across
  statements (32-bit code). [VariablePlanner.cs](Compiler/Phi.Compiler/CodeGen/VariablePlanner.cs)
  picks them, with nothing in it about the CPU: a use counts 8 times more for each loop
  around it, and a variable only gets a register when that beats saving it and the fences
  it crosses. Only 32-bit numbers, enums and pointers go in registers, and not when they're
  `volatile`, placed `at` an address, have their address taken, or are a `while each`'s;
  class variables always stay in memory. A statement that uses a library routine, an
  `asm.` block, text, floats, 64-bit numbers or objects is *fenced* (the variables are
  stored to the frame before it and loaded after), and the generator checks its own output
  for a stray `esi` or `edi` outside a fence, or a register variable read from memory.
  Within a statement, places use the registers as they are (`[ebx + esi*4]`,
  `add dword [ebx + esi*4], eax` for `row:j is row:j + ...`), stores skip push and pop
  when the address leaves `eax` alone, compares and pushed arguments use variables and
  constants as they are. Against the counts after the first part: X25519 58% faster
  (39.3M, 2.8 times faster than before S6), ChaCha20 21%, PBKDF2 16%, AES-GCM 13%, map set
  30%, heap alloc 21%, sorting 22%, `line` 11%. Nothing got slower.
  - Differs from the plan: the benchmarks count instructions, and a variable in memory is
    already one instruction as an operand, so registers alone made things 0-8% *slower*
    (saving them costs instructions). The gain came from what registers let the generator
    leave out, so the register work and the work within a statement went in together.
  - Every method that may change `esi` or `edi` saves them (not only ones that use them
    for variables): `Draw.FillRect` calls `asm.DrawFillRow`, which changes `edi`, under
    `FillCircle`'s loop. They're saved just below the frame, so arguments stay where they were.
- [x] (3, last part) A `while`'s test (and a `while each`'s) is at the bottom, so each time
  round ends in one jump back; before the first time a test that calls nothing is written
  out again, and any other is jumped to. 0-10% on every benchmark: X25519 9% (35.6M, 3.1
  times faster than before S6), counting items in bags 10%, AES-GCM and PBKDF2 2%.
  - `ebx` as a third register is left for now: it's the place register in most of the
    generator, and with pointers reached through `esi` and `edi` the hot loops seldom
    need it. Whether `BlendRect` in PHI needs a third one decides it.
  - `net_udp` sometimes counts a packet for the wrong machine or out of order, on either
    card. It did before S6 too (2 runs in 12), so it isn't the code generator.
- [x] (4, first part) Small methods inlined (32-bit code): one with no loops and at most 40
  syntax nodes, whose parameters, variables and result are each one register and whose
  statements need no fence (`Math.Max`, `Draw.Pixel`, `Net.Get16`, `Draw.Rgb`) is written
  out where it's called, two levels deep at most. Its parameters and variables get room
  in the caller's frame for that call; one it never changes, given a variable in a
  register, is that register. Errors in it name its own line. `line` 15% faster, `fill
  circle` 10%, map get 19%, packing messages 27%, comparing names ignoring case 30%.
  Test `inlining`.
  - Done before (2), the backend interface: (4) is what S6's "Done when" needs, and (2) has
    nothing to serve until S10, so it can be shaped by a real optimizer.
- [x] (4, second part) Bounds checks left out where a `while` proves the index in range: its
  test is `i < n` (or `i <= n - 1`) with n a constant no more than the array's length, or
  `i < list.len` for an array parameter the loop only indexes; nothing in the body sets
  `i`; and a signed `i` starts at zero or more and only counts up. An array parameter's
  element is then `[elements + i*4]` with no other code. A-star 8% faster, the rest
  under 1.3%: most hot loops index through pointers, which have no checks. Tests
  `bounds_loops`, `bounds_loops_changed`, `bounds_loops_signed` (the last two show checks
  that must stay).
- [x] (3, more) Elements and fields used where they are: compared (`cmp dword [esi + 20], 0`),
  pushed as arguments, stored into (`mov dword [ebx], esi`), loaded straight into a
  register variable, and a field of an element (`pool:0.used++`) changed in place. A left
  side worked out in `eax` alone keeps the right in `ecx` instead of on the stack. The
  planner counts a declaration with a value as a use. Map set 14% faster, heap free 11%,
  PBKDF2 8%, HMAC 7%, SHA-256 7%, pool alloc 7%; A-star 1% slower (other variables chose).
- [ ] `BlendRect` back in PHI: tried, and not there. Its row in PHI is 21 instructions a
  pixel, against 16 for `asm.DrawBlendRow` (24% slower overall), so the asm stays. A third
  register for the pointer would make it 19; the rest needs temporary values kept in
  registers too, and 32-bit x86 has seven. The 64-bit backend (S10, sixteen registers) is
  where this is likely to be met.
- [x] Dividing by a constant without the CPU's divide: `x / d` and `x % d` with `d` a
  constant of 2 or more are a shift or a mask for a power of two (every kind of code), and
  a multiply by a number near 2^32 / d and a shift for any other (32- and 64-bit code;
  16-bit code keeps the divide, which is shorter). Times a power of two is a shift. A loop
  of `(i / 10) + (i % 8) + i * 5`, 200 million times, as a 64-bit Linux program: 0.48 s to
  0.19 s with the register variables (gcc -O2 0.11 s). The counts in `phi test --bench` go
  *up* where this is used (pool alloc 6%, pool free 9%, comparing names 5%), since it's more instructions
  than one `idiv`, each far quicker: the counts treat them alike, so those baselines were
  saved again. Tests `divide_constants` (against the divide itself, in the 16-bit run) and
  `DivisionMagicTests`.
- [x] **64-bit math in 32-bit code without the stack or the library's multiply**
  (2026-11-11), where the numbers allow it. A Montgomery product written in PHI
  (`bench_wide`) ran 6.0 times the instructions of `BigMontMul`, the same work in
  assembly, and runs 1.97 times now; its inner line, `u64 v: (bi as u64) * a:j + w:j + c;`,
  is `mov`, `mul`, `add`, `adc`, `add`, `adc` and the store.
  - The product of two 32-bit numbers made 64 bits is one `mul` (`imul` for two signed
    ones), and a 64-bit number times a `u32` is a `mul` and an `imul`. Anything else is
    still `phi_mul64`.
  - Adding, taking away and the bit operations use the right side where it is, a 64-bit
    variable or a `u32` variable, element or field, and a store to a variable doesn't go by
    way of the stack.
  - A statement of such math no longer sends the method's register variables back to
    memory around it, so a loop's counter stays in its register.
  - A side that calls a method is still worked out as before, the right side first.
    (The left side first since 2026-11-15: see "Left to right".)
  `int64_products` holds every form to what the old code gave (and Python, for two of its sums).
- [x] `phi fuzz code`: random programs, each written with what it must print, built for
  every system this computer runs and compared (tests/README.md has the details). It's what
  S8's (5) was waiting to come with, for the compiler rather than for packets: the register
  variables, the divisions and the class's loops above were each broken on purpose once to
  see it notice, and 3000 programs then came out right in 32 and 64 bits. `phi fuzz` with
  packets, for a kernel, is still S8's.
- [x] What weblib's JavaScript benchmark showed (`release_js_bench run`, as a 64-bit Linux
  program: 13.7 s for its 17 loops before, 10.9 s after; the plain loop 74 to 102 million
  rounds a second). Its time was sampled by attaching gdb again and again, since `phi
  profile` only samples a kernel in QEMU; over half was in the interpreter's loop:
  - A `when` whose values are constants close together (5 or more, the table no more than
    three entries a value) is one jump through a table, in 32- and 64-bit code, instead of
    a comparison for each: the interpreter's `when op`. Test `when_table`.
  - `x is y` with both 64-bit numbers kept somewhere is one load and one store of the whole
    number in 64-bit code (it was two halves, by way of the stack), and such a statement
    runs with the variables in registers. `p:(a >> 8)`, a pointer in a variable with an
    index worked out, works the index out first and needs nothing on the stack.
  - A 64-bit number shifted by a constant has that count's own instructions (it tested the
    count as it ran), and a 64-bit constant on the right of `+ - & | ^` and comparisons goes
    straight into its registers. Test `int64_shifts` (every count, against a variable's).
  - The planner counts a field reached through a pointer (`c.mark`) as a use of the
    pointer; it counted only the pointer by itself, so one used mostly for its fields
    seldom got a register (the collector's `MarkCell`).
  - What's left there is the library's: `pc`, `sp` and `bp` are class variables, which
    every method shares, so each step reads and writes them in memory.
- Tried and left out: a value that waits while another is worked out kept in `r8` to `r10`
  in 64-bit code, in place of a push and a pop. It took away 3% of weblib's pushes and made
  its tests 1% to 2% faster at most, for a rule about what the code in between may call. The
  pushes that are left are nearly all arguments (22,000 in `test_js`): passing the first few
  in registers is where that time is, and it's a change to every call.
- [ ] (4, last part) constant folding beyond what `ConstantFolder` does now
- [ ] (2) the backend interface
- [ ] (4) folding, inlining small methods, and bounds checks left out where the index is
  proved in range

#### A program's heap, for small blocks

- [x] The profiler said the heap was 46% of filling a map with names, and a program that
  only takes and gives back memory spent 95% of its time in the heap's lists: every `new`
  searched lists by size, split a block and filed the rest, and every `free` merged with
  its neighbors and filed again. A freed block of up to 512 bytes now waits on a list of
  blocks of exactly its size (`heap_kept`), and the next `new` of that size takes it
  straight back; it still counts as free. When nothing else fits, every waiting block is
  given back and merged first (`GiveBackKept`), so the heap doesn't grow for want of
  memory that's only waiting. Freeing one twice is still caught. As a 64-bit Linux
  program (C's malloc beside it):
  - one block taken and given back, 2 million times: 172 ms to 35 (C 12);
  - 200,000 of 32 bytes, freed in order, 5 times: 93 to 25 (C 14);
  - 200,000 of 8 to 200 bytes, freed in another order, 5 times: 200 to 104 (C 84);
  - a list of 200,000 nodes, 5 times: 92 to 41 (C 9);
  - weblib's `test_css_fuzz` 2.21 s to 1.52, and its JavaScript benchmark 10.9 s to 9.7
    (objects made 6.0 to 8.6 million a second).
  What's left against C is mostly each block's header, 32 bytes in 64-bit code where
  C's is 16: the same blocks fill more of the cache.
- [x] A method's variables are set to zero on the way in by a store for each word up to
  16 of them (it was 4): `rep stosd` takes longer to get going than that many stores, and
  it needs `edi`. Small blocks are zeroed a word at a time for the same reason.
- [x] Found by it: at a method's end, an array of objects that grows had its storage freed
  before its objects, which were then found by reading that storage. The old heap left a
  freed block's first words alone more often than not; this one writes its list's link
  there at once, and `array_copy_program` stopped on 32-bit Linux with "free of memory
  that new did not hand out". The objects are freed first now.
  - Not yet: the kernel's heap (memory.heap), which is the same design as this one was.

#### What the browser found in the newest features (test-projects' FINDINGS.md, 2026-11-11)

- [x] **A struct's array of structs that own text shared the text, then freed it.**
  `Request items[];` in a struct, with `Request` holding `new str`, was accepted (a class
  refuses it), and an item added had its numbers copied and its text shared. The check
  was there, but asked what a struct owns before that was worked out, so it never fired.
  It asks while structs are laid out now (`WillOwnObjects`): written so, it's an error
  that says to write `new`.
- [x] **One struct that takes types serves both kinds of item.** `Item items[];` holds a
  struct PHI manages as objects, as `new Item items[];` would, and numbers and plain
  structs in place. So `Map<int Request>` and a `Queue<Item>` are right for either, with
  no `new` to choose (tests/generic_owned_program, on the checking heap too). `new Item
  items[];` given an `int` is one error that says to leave `new` out, not nine about
  `items.len`.
- [x] **A `new` object below where the class's code ends is a compile error.** It's made
  when its line is reached, so below an `exit` (or a `while true` nothing leaves) it never
  was, and its first use stopped the program. A `new T name[N]` array is the same.
- [x] **`phi profile` names a compiled library's methods** (`JsVm.Run  (vm.phi)`, not
  `phi_lib_weblib_s356`): each method's section is named in the program's assembly. Its
  lines within a method aren't shown yet.
- [x] **`--help` after a command** (`phi test --help`, `phi profile --help`) prints that
  command's usage. It was read as a file name, and `phi test` crashed on it.
- [x] **`Clock.Count` is safe from several threads.** It passed the counter through a
  class variable, so two threads reading at once could each get half of the other's. Its
  halves come back in the caller's own variables now.
- [x] **`net.web` keeps connections** (2026-11-11). It said `Connection: close` on every
  request, so each of a page's files was a name looked up, a TCP connection and a TLS
  handshake. Three things, each of which stands alone:
  - A connection whose answer was read to its end is kept (8 of them, 30 s each), and the
    next `GET` or `HEAD` to that host goes out on it; one the server closed meanwhile is
    asked again on a new one. `Web.keep`, `Web.HangUp`.
  - `crypto.x509` remembers the certificates that chained to a root (32, by SHA-256, for
    the dates they hold between), so a chain seen before costs no signature check, and a
    new server under a known issuer one. A Let's Encrypt chain was 948 million instructions
    to check (three P-384 signatures: `x509 chain of 3, p384` in `bench_tls`), and is
    93 thousand the second time.
  - `Dns.Resolve` keeps the last 16 answers for as long as they hold, 5 minutes at most.

  `Web.opened`, `Web.reused`, `Web.finding_us`, `Web.connecting_us`, `Web.securing_us` and
  `Tls13.checking_us` say where fetching time went. What that showed: the time in
  `Big.MontMul` was P-384 signatures (ECDSA), not RSA; and as a Linux program a fetch was
  mostly waiting for the network (four round trips for each file, about 70 ms each to
  Wikipedia, against 60 ms of CPU), where under QEMU without KVM it was mostly the CPU.
- [x] **The arithmetic under a handshake is in assembly** (2026-11-11), where the CPU's
  `mul` gives a 64-bit product and a carry is one instruction. In instructions run
  (`bench_tls`, `bench_crypto`):

  | | before | now |
  |---|---|---|
  | P-384 signature checked | 325.7 million | 39.5 million |
  | P-256 signature checked | 98.9 million | 12.9 million |
  | RSA-2048 signature checked | 39.7 million | 4.0 million |
  | X25519, one operation | 34.2 million | 3.3 million |
  | A Let's Encrypt chain, the first time | 947.8 million | 115.8 million |

  - `Big.MontMul` joins its 16-bit limbs in pairs and multiplies 32 bits at a time
    (`BigMontMul`); a number's limbs are as they were, so `crypto.ec` and `crypto.rsa`
    didn't change. `Big.AddMod` and `Big.SubMod` are new, for the curves' sums.
  - `Big.Setup` reaches R^2 by squaring, not by 2 x 16 x limbs doublings: that was most
    of an RSA check.
  - `crypto.x25519` keeps a number as 8 parts of 32 bits modulo 2^256 - 38, with
    `X25519Mul`, `X25519Add` and `X25519Sub`; it was 32 limbs of 8 bits.
  - `crypto_bignum` and `crypto_x25519_cases` check all of it against Python's big
    numbers: every size of modulus, numbers that make every carry happen, and points at
    and around p, 2^255 and 2^256.
- [ ] Still to do for the network: `crypto.ec` takes one bit of the scalars at a time (a
  window of them would save about a fifth) and has no squaring routine; no TLS session
  resumption, no fetching several files at once, an 8 KB TCP window, and nothing asked
  for compressed.

#### Looking for memory that's used after it's freed

- [x] samples/own_heap, the heap that stops a program where it runs off the end of a block
  or uses one after `free`, was for Windows only. It's for Linux too now, in 32 and 64 bits
  (`mmap` and `mprotect` for Windows' VirtualAlloc and VirtualProtect; a freed block's
  pages go back to the system, and stay untouchable), and counts `used_blocks` and
  `used_bytes` as the standard heap does, so tests that ask for them build on it.
- [x] Every test run on it, by putting its folder beside the tests for a run
  (docs/patterns.md says how):
  - PHI's own, as Linux programs in 32 and 64 bits: nothing, in 135 programs. (Two differ
    for reasons of their own: one tests the standard heap's limit, and one counts blocks
    from four threads at once, which this heap doesn't lock for.)
  - The Code Library's corelib, imagelib and fontlib: nothing.
  - weblib: one, in 15 test programs. `@import "x.css" supports(display: grid)` called
    `CssSupports.Declaration` from the sheet's parser without giving it the sheet's tokens,
    so it read the tokens of whatever `@supports` condition was read last, freed since.
    On the standard heap that memory was still there and the wrong answer was put right
    by what came next; on this one the read stops, weblib catches the error as it does
    any, and the rule after the `@import` was lost. Fixed in weblib.
  - weblib's JavaScript objects are in slabs of its own, which this heap sees only whole,
    so those blocks aren't checked this way.
  - As 32-bit programs the libraries' fuzz tests run out of addresses on it part way (it
    never uses one twice, and there are 3 GB of them): what they did before that was right,
    and the 64-bit run does them whole.

#### Profiling a Linux program

- [x] `phi profile x.phi --target linux` (or `linux64`): `phi profile` only sampled a kernel
  in QEMU, through its monitor, and this computer has no `perf`; the 20% found in weblib's
  JavaScript benchmark was found by attaching gdb to it some thousands of times. The
  program is built with one more module (`test.profile_linux64`, or `_linux32`), which has
  Linux send it SIGPROF for every millisecond of CPU time it uses; the handler, a few
  instructions of assembly, writes where the thread was to `phi-profile.samples`, and the
  report is the kernel profiler's, by line and by method. Nothing new is asked of the
  compiler or the runtime: the module is PHI, with its two system calls declared in it.
  - On weblib's JavaScript benchmark: 11,420 samples in one run of 11.5 s (10.9 s without),
    half of them in the interpreter's loop and the same lines busiest as gdb had found.
  - On a `Map<str int>` filled and read: the heap is 46% of it (`Heap.FindFree`, `AddFree`,
    `RemoveFree`, `Free`, `Take`, `Alloc`), the map's own code 24%, and hashing the text
    7%. So a name's copy on the heap is what adding costs, as guessed, and the heap is
    what to look at next there.
  - A method of a struct made from a template is named in full in a report
    (`Map<str int>.FindHashed`); its name has a space in it, which the listing's reader
    didn't expect.
  - Tests `profile_program` (the samples a program writes are whole addresses, a fair
    number, all inside it) and `MeasuringTests`.
  - Not yet: Windows; who called the busy code (a sample is where the program was, not
    how it got there); and a PHI OS program's time, which the kernel profiler still shows
    as one total.

#### A stopwatch

- [x] `user.stopwatch`: `Stopwatch watch;` with `Start`, `Stop`, `Restart`, `Reset`, and
  `Milliseconds`, `Microseconds`, `Seconds` and `Ticks`, each readable while it runs; any
  number at once (asked for by the user, 2026-11-10, as C#'s Stopwatch). There was
  `OS.GetTicks`, in milliseconds, and `test.bench`'s one timer of raw counts. It reads the
  CPU's timestamp counter, so it's the same code in a kernel, a PHI OS program and a
  program on Linux or Windows, with nothing new asked of any system; how fast the counter
  counts is measured against `OS.GetTicks` the first time, from the moment one millisecond
  turns into the next to the moment another does, 10 later. On this computer a 50 ms sleep
  reads 50.08 ms, and two runs measured the counter within 0.02% of each other. Test
  `stopwatch`, which checks what must always be so, since the times differ run to run.
  - Not yet: a clock that needs no measuring (Linux's and Windows' own, exact to the
    nanosecond, which would want a call every system answers), and time of day.

#### Structs that take types (generics, first part)

Goal: a container is written once. Until now `data.map` held `u32` keys and values only,
and every program wrapped it or wrote its own.

- [x] `struct.Stack<Item> { ... }` and `Stack<int>`: a struct names the types it takes in
  `<>` after its name, and a use gives them the same way (`Map<Key Value>`, by spaces, as
  `method<int int: int>`). A type's name is any name that isn't a type already; there's no
  keyword. Decided with the user, 2026-11-10: `struct.Stack<Item>` over `struct.Stack: Item`,
  so a struct's heading and its uses line up.
  - Each use is a struct of its own, made before any name is looked up (`Templates.Expand`):
    the template's tokens are read again with each type's name standing for the type given
    (`Parser.Instantiate`), under the use's whole name, `Stack<int>`. The binder and the
    generator see ordinary structs, and nothing in them changed but the labels
    (`Stack_of_int`). Uses inside a template are followed (`Stack<Item>` in
    `Counted<Item>`, `Node<Item>` in itself), up to 2000 structs.
  - `Stack<int> undo;` is told from `a < b` by what's between the brackets: only types, on
    one line, then a name.
  - An error in a template is at its line, says which use it was for, and is said once
    when every use has it. Using the name alone, the wrong number of types, a name that's
    a type already and a struct that takes none each have their own message.
  - Tests `generic_structs`, `generic_structs_errors`, `generic_structs_misuse` and
    `TemplateTests`.
- [x] A method only has to suit the types it's used with. Every method of a template was
  compiled for every use, so one that doesn't suit a type (`Pop`'s `Item top: ...;`, which a
  struct variable can't be) stopped the whole use. The binder
  notes what uses each method (`NoteUse`), takes what's wrong in a made struct's method
  back out of the errors, and once every method is checked leaves out the ones nothing
  uses that had something wrong, with any other unused one that calls them
  (`LeaveOutUnusedTemplateMethods`). One that is used says its errors as any method does.
- [x] `Hash.Of: value` (data.hash): the hash of a number, a `chr`, an enum, an `i64` or
  `u64`, or text. The binder picks `OfNumber`, `OfWide` or `OfText` by the value's type,
  which is what lets a template hash a key without knowing what a `Key` is. Chosen over an
  interface a key must have (the user, 2026-11-10: the built-in), which would need a type
  that must have an interface first, and wouldn't cover plain numbers and text.
- [x] `Map<Key Value>` in data.map, beside the older `Map` class (u32 to u32, behind a
  pointer): keys and values in two arrays side by side, in the order they were added, and
  a table of places found by the key's hash, as data.keyed's is. `new Map<str int>
  counts;`, `Map<u32 Player>`, `while each k in counts.keys`. Test `generic_map`.
  - A struct or a pointer as a key has no hash yet.
  - What it costs, in `bench_text` (a 32-bit kernel, instructions run): finding 1000
    names in a `Map<str int>` is 312,000, against 189,000 for the way it was done before,
    each name hashed by hand into the u32 map (which finds a hash, not the name); adding
    them is 1,207,000 against 354,000, about half of it the text itself (its hash, and its
    own copy in the map). With
    numbers for keys it's 131 a find and 568 an add, against the older `Map`'s 64 and 196:
    the older one is all pointers with no checks, and this one is arrays that grow.
  - Each key's hash is kept beside it, so a key is hashed once however the table grows,
    and a key with another hash isn't compared (adding 1000 names took 22% less).
  - Two things in the generator came of it, for any struct with an array that grows: how
    many it has (`places.len`) is one load where the array is kept, and runs with the
    variables in registers; and an element picked by a variable in a register
    (`places:pos`) is the elements' address and `[ebx + i*4]`, with nothing on the stack.
    A find in the map took 29% less for them.
- [x] `List<Item>` in data.list (2026-11-14): an array that grows (`items`, the program's
  to index and walk) with `Add`, `Insert`, `RemoveAt`, `Remove`, `Find`, `Has`, `Count`,
  `Clear`, `Reverse`, `First`, `Last`, `Pop`, `Largest`, `Smallest`, `Sum` and `Sort` (a heap
  sort). It's the answer to a call always naming its types: `(Lists.Largest<int>: scores)`
  on a plain array is `(scores.Largest)` on a `List<int>`, the type said once where the
  list is made (the user's choice over calling a class's method on an array, which would be
  a second way to write one call and wouldn't say which class's). The methods that hand a
  value back or compare aren't for a `List<Player>`, and are left out of it unless called.
  It's a struct beside memory.list's `List` class (a kernel's u32 list behind a pointer),
  as `Map<Key Value>` is beside `Map`. Test `generic_list` (kernel, Linux in 32 and 64
  bits).
- [x] `Queue<Item>` in data.queue (2026-11-14), beside the older `Queue` class: `Add`,
  `Take`, `Front`, `Count`, `Clear`, over `items` and `first`. It's PHI OS's browser's
  (`brw/queue.phi`), which now uses this one. The older class stays for what it's for:
  records of one size in a block that never grows, so a driver's `Push` says when it's
  full and asks nothing of the heap (rtl8139, virtio_net, tcp, udp and mail use it). Its
  `Front` kept a pointer in a u32, which kept the whole module out of 64-bit programs:
  it gives a `ptr<u8>` now, as its callers took it. Test `generic_queue` (kernel, Linux in
  32 and 64 bits).
- [x] Evenness and what's said when something's wrong (2026-11-14), found by probing each
  thing thought to be missing with a program of its own, in 32 and 64 bits:
  - **A table of method values in 64-bit programs** (`method<int: int> steps: addr Up addr
    Down;`), which only the check before 64-bit code (`Check64`) stopped: the generator had
    it. `method_pointers` runs as a 64-bit Linux program now, which leaves `casts` (a
    pointer kept in a u32, on purpose) the only test that's 32-bit Linux's alone.
  - **A character of the text a call gives**, `(Name):0`, in 64-bit programs, likewise.
    Test `str_result_index_program`.
  - **`const f64 HALF: 0.5;`** (and `f32`, `f16`): a `FloatConstantSymbol`, whose uses the
    generator reads as the number written there (`FloatWritten`), so nothing is kept for
    it. Its value is numbers, constants and `+ - * /` (`Binder.FloatValue`); one that isn't
    a number (1.0 / 0.0) is an error. A library's interface has it as its number. Tests
    `const_float_program`, `const_float_errors`, and `Kinds.SCALE` in
    `library_generic_text_program`.
  - **An error in a library's struct made for the program's own type is the program's.**
    Sorting a `List<Player>` said "data.list doesn't work in a Linux program": every error
    in the standard library was taken for a module used where it can't work
    (`PhiCompiler.AtUses`). One from a copy of a template (`Diagnostic.ForAUse`) stays at
    its line and says which use. Test `generic_list_misuse`.
  - **One mistake, one error.** A call's new object used before it's stored (`(Make:
    4).x`, `((Make: 4).Twice)`) was said up to three times, with "addr needs a variable"
    and, in 64 bits, a warning about `self` besides: said once now (`saidStoreFirst`).
  - **What isn't in 64-bit programs yet is named in the program's words**: "VarDecl isn't
    in 64-bit programs yet" was a class of the compiler's. `phi`'s help said 64-bit
    programs had no `atomic` or `locked`, which they've had since S10.
  - **Tests of errors that never ran.** A test with `NAME.errors` runs only as a PHI OS
    program, and one whose class is a `:Program` isn't one, so six were never run:
    `generic_methods_errors` and `_misuse` (2026-11-14), `struct_generic_methods_errors`
    and `_misuse`, and two of today's. Their classes are `:Kernel` now, as the others' are,
    and all six pass.
- [x] `phi fuzz code` makes programs with structs that take types: every program has a
  `Box<Item>` (fields, an array, methods that work through self and a loop in one) used as
  `Box<int>` and `Box<u32>`, and a `Pair<First Second>` used both ways round. Until then
  its programs had no structs at all. Broken on purpose to see it notice: a field's
  element reached through self with the address in the wrong register (41 programs in 100
  wrong), and a template's types given in the wrong order (67 in 100).
- [x] Templates in a compiled library. Its interface has each of its templates whole, with
  the methods' code (a method is otherwise only its header there), so a program that uses
  the library makes its own structs from it, and their code is the program's, as it is from
  source. The interface also lists every struct the library had made (`struct.MadeFor...`,
  a pointer field each), its own templates' and the standard library's, so the program
  makes those too: that's where the library's calls to their methods go. Tests
  `library_generic_program` and `TemplateTests`.
- [x] `phi fuzz objects` (2026-11-13): random programs of what PHI manages, each written with
  what it must print, run on the standard heap and on the checking heap, and counting what
  was left behind (tests/README.md has the details). The hole 561cd20 closed, a struct's
  `Request items[];` sharing its text, was a check that asked what a struct owns before that
  was worked out, and was told "nothing". Asking early stops the compiler now
  (`StructSymbol.OwnsObjects`), so no check can pass that way again. What the fuzzer found
  on its first day, each fixed and in `tests/append_from_itself.phi`:
  - `spots++ spots:0;`, with structs kept in place, read the element from where it had been
    before the array moved to make room: freed memory. Only the checking heap showed it
    (`samples/own_heap/from_itself.phi`).
  - `tree.kids++ tree;` copied the tree after its kids had the new, empty element. The copy
    is made first now, for every array of objects; one with a most that's full stops before
    anything is copied.
  - `new Line<Spot> rows[];`, an array of objects made from a struct that takes types,
    didn't assemble: its routines' labels had the `<` and `>` in them.
  - `call a.b.c.d.e is Make: 1;`: an `is` more than seven tokens after `call` wasn't found.

  1,150 programs then came out right as 32- and 64-bit Linux programs, on both heaps.
  `tests/owned_everywhere_program.phi` is the same ground by hand, one case of each.
- [x] What `phi fuzz objects` left alone (2026-11-13). The checks read a name without its
  indexes, so two elements of an array looked like one place, and one place reached through
  an index wasn't checked at all. A place is now its names and its indexes (`Binder.Steps`),
  and two of them are the same, different, or only known as it runs:
  - A `str` among its own values is the text it had before the statement, everywhere:
    `s++ s;`, `s is 'x' s;`, `texts:i++ texts:j;` with `i` equal to `j`, and a value that
    calls a method which reads the `str`. Both refusals are gone ("can't be added to itself",
    "can only be the first value"): PHI should do what's meant without the programmer
    knowing how a `str` is written. The statements that need it are built into a text of
    their own first and then stored (`Binder.ReadAsItWas` wraps the values in a `TextExpr`,
    whose holder is freed with the method); the rest are written straight in as before.
    docs/language.md has the table, and how C# gets there.
  - `list:0.left takes list:1;` builds: different numbers are different objects.
    `list:0.left takes list:0;` and `list:i.left takes list:i;` are refused, and
    `nodes:a.left takes nodes:b;` builds with the two addresses compared when it runs: the
    same one is an error on that line (`ErrorKind.HIERARCHY`), before anything changes. Not
    checked: an index with a call in it (it would be called twice).
  - `tree.kids:0.kids is tree.kids;` copies the whole source first (the array's own copy
    routine into a temporary, then the target frees what it had and takes it). The other way
    round, `tree.kids is tree.kids:0.kids;`, was worse than the note here said: it freed the
    source while reading it, and stopped on an empty object. Arrays of a fixed size and with
    a most had the first fault too (`t.pair:1.pair is t.pair;`): there a copy of each object
    goes on the stack first.

  Tests `same_place_program`, `same_place_errors` and `str_build` (every mode, 16-bit too);
  the fuzzer writes all of these now.
  An object lent to a method with something inside it (`call Hang: x.left.left x;`, where
  Hang has `under.left takes from.left;`) made an object own itself, with no error: two
  blocks never freed. Nothing in the method says the two are related, so the call is
  refused (`Binder.CheckLentTwice`, test `lent_twice_errors`), when it's certain: the same
  names, and indexes that are numbers. A walk through what's handed over as it runs would
  find the rest, and make every such `takes` cost what the list is long, so there's none.
  Not found: a method in a compiled library (its code isn't there to read), and indexes
  that aren't numbers.
- [x] Text that grows was measured a byte at a time, twice, each time it was added to
  (2026-11-13; `bench/strings`, new, took 38 s where C took 0.33). `phi_strlen` goes by
  sixteen bytes in 64-bit code (SSE2) and by four in 32-bit, and an append goes on from
  the end it measured: 1.5 s and 5.8 s. What's left is the measuring itself.
- [x] A compiled library loads with any build of `phi` that lays things out and calls code
  the same way (2026-11-13). It carried the id of the compiler's own build, so every build
  of the compiler, whatever it changed, meant building every library again. It carries a
  version now, `CompiledLibrary.AbiVersion` (1.0, then 1.1, 1.2: the first number is for a
  release that promises to keep it), which is raised by hand when a layout or a
  convention between pieces of code changes (the list is where the number is), and for each
  standard library module its code uses, what the module's words were (`PhiCompiler.
  ModuleMark`: comments and spacing don't count). A module that has changed is an error at
  the `use`, naming it. `LibraryLayoutTests` fails when a struct, a str or an array is laid
  out another way and the number is the same. Still by hand: a change to how code is
  called, or to what a runtime routine keeps, which no test sees. And a change inside a
  module's method means building again, though the library would often still be right.
- [x] A method's own str that grows remembers its length (2026-11-13): `bench/strings` 1.5 s
  to 0.45 in 64-bit code and 5.8 s to 0.47 in 32-bit, where gcc -O2 takes 0.32. The length
  isn't in the str: the method keeps it beside its variables (plus 1; 0 for not known), an
  append starts from it when the byte there is still the zero, and measures only what it
  added. So nothing a str is laid out as has changed, and no library's version. It's only
  for a str that nothing but the method's statements can change, which the generator works
  out from every use of it (`RemembersLength`): built, added to, copied, logged, returned,
  or given to a `ptr<u8>` parameter that's only read through (`OnlyReadPointers`, followed
  through the calls). An index, `addr`, `ask`, a str parameter or an assembly block, and it's
  measured as before. Test `str_length_kept_program` does the same to such a str and to
  the class's, which never remembers, and they have to match.
- [ ] The other strs that grow could remember their length too: a class's, a field, an
  element, a parameter. What
  stands in the way: a `str` can be written through a pointer (`addr s`, a `ptr<u8>`
  parameter), and a zero written into the middle that way makes it shorter with nothing
  told. It needs the compiler to know which strs are never reached that way (a parameter
  only read, followed through the calls), and a place for the length in every layout a
  `str` has.
- [x] A type that must have an interface (`struct.Sorted<Item has Ranked>`), and a class's
  methods that take types of their own (2026-11-14).
  - `[Largest<Item>: Item items[];]` in a class, called `(Lists.Largest<int>: scores)`. **A
    call always names its types** (the user's choice over working them out from what it's
    given: it reads as `Stack<int>` does, a call says what it is where it's read, and the
    other way can be added on top of this one, not the reverse).
  - Made as a struct that takes types is (`Templates.Expand`): the method's tokens are read
    again for each set of types it's called with (`Parser.InstantiateMethod`), under the
    call's whole name, `Largest<int>`, and added to its class before any name is looked up.
    A method made that way has its own copy of its file (`MethodDecl.OwnFile`), so what's
    wrong in it says which call it was for. Calls and uses are followed until there are no
    more: a method's code may use a struct that takes types and call others, and a struct's
    methods may call one with the struct's type.
  - A call's `<int>` is told from a comparison by what's between the brackets (only types,
    on one line) and what's after them (the call's `:`, `;`, `)` or `throws`).
  - `has` in either `<>` is checked once every struct is made, at the line that gives the
    type: an interface that isn't one, a type that isn't a struct, a struct without it.
  - A compiled library's interface has the methods the library made (`[Biggest<int>: int
    items[]; : int]`), which a program calls by name; the method's text isn't carried.
  - Tests `generic_methods` (16-bit, kernel, Linux in 32 and 64 bits),
    `generic_methods_program`, `generic_methods_errors`, `generic_methods_misuse`,
    `library_generic_method_program`.
- [x] A struct's own method taking types of its own (`stack.Convert<f64>`), and a compiled
  library carrying the text of its methods that take types (2026-11-14).
  - **On an object, the method is made in every struct that has one of its name.** The
    struct isn't known where the call is read, which is when its method has to be made (the
    structs it uses are made then too, before any name is looked up). So `box.As<f64>` makes
    `As<f64>` in each struct with an `[As<...>]` taking one type, whenever that struct is made
    (`Templates.MethodTemplates`: a struct made later gets the calls read before it). The
    binder then finds the object's own. One that nothing calls is left out with whatever was
    wrong in it for those types, by what already leaves out an unused method of a struct
    that takes types (`LeaveOutUnusedTemplateMethods`); a type that hasn't the interface it
    must (`<Other has Ranked>`) is held the same way (`MethodDecl.HeldErrors`), so only the
    called struct's method says it. Known cost: a method made where it's never called can
    use a struct that takes types with types nothing else does, and that struct is made.
  - In a struct that takes types the method has the struct's types and its own
    (`MethodTemplate.Given`); read as itself, the struct's methods that take types go
    nowhere, and each struct made from it has its own.
  - **A compiled library's interface has each such method whole**, after the headers of
    the ones the library had made, in its class or struct. In an interface a method with
    code after its header is one that takes types (`Parser.CodeFollowsHeader`); any other is
    its header alone. A program's call with a type the library used is the library's code;
    with another, the method is made from the text and is the program's code, in the
    library's class (`MethodSymbol.IsOutside` is false for it).
  - **A library that has one made from another library's** (or in a struct made from one
    that takes types, whose code is the program's) doesn't hold that code, as two libraries
    would each have it. It lists them (`CompiledTarget.MadeMethods`: owner, method, types),
    and a program that uses the library makes them. That list is new in the file, so the
    libraries' version is 1.1 and every `.philib` is built again.
  - Tests `struct_generic_methods` (16-bit, kernel, Linux in 32 and 64 bits),
    `struct_generic_methods_program`, `struct_generic_methods_errors`,
    `struct_generic_methods_misuse`, `library_generic_text_program` (two libraries, the
    second calling the first's with new types).
- [x] The editor. The language server needed nothing: a made struct is a struct, read from
  a copy of the template's file, so going to a method or a field of a `Stack<int>` lands on
  its line in `struct.Stack<Item>`, and its members complete (test in
  `LanguageServerTests`). The VS Code extension (0.3.1) highlights the heading and
  variables of one, and its scanner reads both.

#### Phase S7: Interfaces

Goal: Scenario 1's second milestone, and the interface design Plan.md has been waiting for.

1. **Choose the design** from the server's entity kinds (players, monsters, NPCs) and
   PhiOS's tables of handlers: `interface.Name` with `struct.X has Name`, or checked tables
   of method fields. Decide at the same time whether containers become generic
   (`data.map` for any key and value) or stay one per type.
2. **Build it:** a struct that leaves out a method of its interface is a compile error,
   and code can hold and call any struct with that interface.
3. **Use it** in `samples/mmo/` for entity kinds, and in `gui.widgets` if it fits there.

**Done when:** Scenario 1's milestone 2: `phi load` with hundreds of clients holds a fixed
tick rate, `phi test --bench` reports the tick time so a slowdown fails it, and the
server's entity kinds are one interface.

**Status: done (2026-11-01): milestone 2.** `phi load samples/mmo/server.phi --client
samples/mmo/load_players.phi --connections 300 --seconds 60` holds 20 ticks a second (none
late, the longest 43 ms of its 50, on either card). 400 holds too, but its longest ticks
pass 50 ms (62); 500 doesn't (11 late on the RTL8139, 53 on virtio-net), which is the
optimising phase's to fix (see below).

- [x] (1) the design, chosen with the user: `interface.Shape { [Area] [Grow: int by;] }`
  lists method headers, `struct.Circle has Shape { ... }` writes them, and what each
  returns is taken from the structs (they must agree). A `Shape` owns its object, like a
  `new` variable. Generic containers go through interfaces (the user's choice over a
  built-in `map<K V>` and type parameters): a library container holds objects of an
  interface, so it works for any struct that has it.
- [x] (2) built: a missing method, or one that takes or returns something different, is a
  compile error. `new Shape s` is a variable, `new Shape all[atmost 8]` an array and
  `new Shape main;` a field, and `[Draw: Shape s;]` borrows one. `is` copies, `takes` hands
  over, `is empty` frees, and `if a is b` compares. Each heap object of a struct that has an
  interface keeps its type table's address in the 4 bytes before it. The table holds the
  struct's free, clone and equal routines, then its methods at each interface's place. A
  call through a `Shape` is a call through that table, made as a method value's call is.
  For now an interface method returns a number (or nothing), and a struct stored in place
  can't go into one. Tests: `interfaces`, `interfaces_errors`.
- [x] which struct an interface value holds (the user's choice of syntax): `if thing is Player p`,
  where `p` borrows the object as a Player inside the `if`, and a `when` with `is Player p` /
  `is Rock` branches. Each compares the type table address in front of the object. This is
  what library containers built on interfaces need. Tests: `interfaces_which`,
  `interfaces_which_errors`.
- [x] the first container built on interfaces: `data.keyed`, a `KeyedMap` of objects of any
  struct that has `interface.Keyed` (`[Key]`), found by key through a hash table kept in
  its array fields without a size. Test: `keyed_map`.
- [x] (3) the mmo world's entity kinds are one interface: `interface.Entity` (`Id`, `X`, `Y`,
  `Kind`, `Tick`), which `Player` has, and two creatures that move on their own
  (`Wanderer`, `Patrol`). The players are `new Player players[atmost 32]`, which replaced a
  pool and a map of pointers, and the creatures are `new Entity creatures[atmost 4]`. One
  `[Put: Entity thing; ...]` writes any kind into STATE, which now gives each entry's kind
  (9 bytes), and the clients draw creatures as smaller grey squares. `gui.widgets` doesn't
  fit yet: programs keep widgets in place (`Button ok;`) and `FocusChain` borrows pointers
  to them, and an interface holds objects it owns.
- [x] the milestone's tick time, in `phi load` and `phi test --bench`:
  - The world itself is `samples/mmo/zone.phi` now (the entities, their moves, a grid of
    cells and what each player is told), so the world program (`world.phi`) and a
    benchmark share it. Up to 512 players; a STATE is the player it's for, then what's
    nearest it, a ring of cells at a time, up to 64 things, so it fits in a datagram however
    crowded the world is (a quiet one is still sent whole). Players are found by id
    through `data.map`, and the ones who moved are saved once a second in one write
    (`SaveLog.AddMany`, kernel and program alike) rather than one a tick each. Each
    player's join and save is logged while there are 8 or fewer.
  - The world says how its tick kept up every 10 seconds
    (`tick: 200 ticks in 10000 ms, 0 late, longest 41 ms, 300 players`). `phi load` checks
    it: no tick late once the players are in, and the reports must come here as fast as
    they say. `--client FILE` boots another load client: `samples/mmo/load_players.phi`
    plays 100 players a machine (one socket each machine: a STATE names whose it is by
    putting them first). Test `mmo/bench_tick` (500 players' tick, 5.4 M instructions).
  - **The kernel's clock lost time**, which the load test found and is fixed: `OS.GetTicks`
    counted timer interrupts, and QEMU on Windows loses about a third of them even when
    idle (10 s took 14.7 s here), so every sleep and timeout ran long, and a late tick could
    look on time. Its ms come from the timestamp counter now, timed against PIT channel 2
    when the timer starts, and `[OS.TimerEvent]` keeps to 60 a second by it too.
  - **For the optimising phase (not done now: the user, 2026-11-01, optimising waits for a
    release):** most of a tick with 500 players is sending, not working out what to send
    (`bench_tick`'s 5.4 M instructions are about a fifth of it). Telling the virtio card
    about each frame costs about 80 µs under QEMU (500 a tick took 40 of the 50 ms; told
    once a millisecond instead, with the rest of a burst on the next timer tick, it took
    14), and `Net`'s UDP and IP sends copy and add up their checksums a byte at a time (16
    bits at a time, RFC 1071, took about 10% off). Tried on 2026-11-01, both held 500
    players with the longest tick 33 ms (virtio-net) and 44 (RTL8139), and were taken out
    again to wait for that phase.

#### Phase S8: Containing errors

Goal: a mistake stops only the work it was part of, not the whole machine.

1. **Network system calls for programs,** so game logic can run in user programs: sockets
   through system calls, with every pointer checked as the file calls are.
2. **Messages between programs:** a queue a kernel and its programs (or two programs) send
   records through, so a zone program can hand a player to another.
3. **Restarting:** the kernel sees a zone program stop, starts it again from its last save,
   and moves its players back in.
4. **In the language, decide** whether an error (an index out of range, an empty object,
   out of memory) can be caught in a kernel: a block that stops at the error, frees its
   objects (methods already know what to free at each exit) and goes on after it. Build
   it if the design holds up; programs (1–3) are the fallback that needs no new syntax.
5. **A fuzzer on the host:** `phi fuzz` sends malformed packets to a kernel through QEMU's
   forwarded ports and reports anything that stopped it.

**Done when:** an hour of `phi fuzz` against `samples/mmo/` doesn't stop the server, and a
test where a zone program crashes on purpose shows its players back in a restarted zone
(this half: `kernel32_program_restart`).

**Status: parts 1-4 done; part 5 (`phi fuzz`) waits for the work before a release.**
- [x] (1) Network system calls for programs (80 to 94). The kernel has `use net.calls`;
  a program has `use net.sockets`, whose `Udp`, `Tcp` and `Net` have the kernel's methods,
  so code moves by changing its `use` line. Every socket, connection and listener belongs
  to its process: a program can't use another's (or the kernel's), and they're closed
  when it ends or crashes. Pointers are checked as file calls' are. Test
  `net_programs` (a program echoing UDP and TCP, connecting out, and one that crashes
  holding a port).
  - Differs from the plan: a system call never waits. They come in with interrupts off,
    and sleeping in one would hold up the kernel and every program, so each call does one
    step and the program's side does the waiting (sleeping between looks). That needed
    `Tcp.Begin`/`State` (a connect that doesn't wait; `Tick` sends the SYN again) and
    `Tcp.Take` (a read that doesn't); `Connect` and `Read` are those plus a wait now.
    `Tcp.StopListening` is new too (nothing could close a listener before).
  - `net.calls` and `gui.surfaces` both answer `Process.more_calls` and `on_release`, so
    each now passes on what isn't its own to whatever was set before it.
  - `UdpDatagram` moved to `net.datagram`, which both sides use. `Net`'s address and
    byte helpers are copied into the program's `Net`, since a program can't use a
    kernel class.
  - Not yet: `Dns.Resolve` for programs (it waits, so it needs the same split).
- [x] (2) Mailboxes: the kernel has `use proc.mail`, programs `use user.mail`, both with
  `Mail` (`Open: name size capacity`, `Find`, `Send`, `Receive`, `Wait`, `Waiting`,
  `Close`, and `sender`). System calls 96 to 101. Anyone can send to a box; only its owner
  receives, and each record says who sent it. Boxes close with their program; a box's
  number changes each time its place is used, so an old number reaches nothing. Test
  `kernel32_program_mail` (zone A hands a player to zone B, which tells the kernel).
  - Differs from the plan: named boxes of fixed-size records rather than one queue per
    pair of programs, so a zone can find another by name without the kernel wiring them
    up.
- [x] (3) Restarting: `proc.supervisor`'s `Keep: path` starts a program and `Check` starts
  it again when it stops with an error, giving up after `give_up_after` restarts in a
  row. `Process.Ended` says a program has ended without waiting. `user.savelog` is
  `SaveLog` for programs (on a new `OS.AppendFile`, which is `Fat.Append` in a kernel), so
  a restarted zone reads its players back. Test `kernel32_program_restart` (a zone handed
  three players by mail saves them, crashes, and comes back with them; a program that
  always crashes is given up on).
  - Differs from the plan: the zone reads its own players back rather than the kernel
    moving them in, since it's the zone's save log. `fs.savelog` stays a kernel file:
    making it work in both would have meant every kernel that uses it also needing
    `use fs.fat16`, so the program's copy is a file of its own with the same calls.
  - `SaveLog.Read` (both) took a failed read (-1) for a long one, since an `int` and a
    `u32` compare unsigned; it stops there now.
- [x] (1-3 together) `samples/mmo/` runs its world and its lobby as user programs
  (`server.rootfs/world.phi`, `server.rootfs/lobby.phi`) that `server.phi`, now a small
  kernel, keeps running with the supervisor. `phi test samples/mmo/server.phi` stops the
  world on purpose (K in the server's window) and sees it come back with all three
  players where they were, then reboots and sees the same. `phi load` with 500
  connections for a minute still passes, with the lobby in a program.
- [x] Fixed along the way: `net_udp` sometimes counted a datagram for the wrong machine
  (since S3, on both cards). `Mem.Copy` passed its arguments to its asm block through class
  variables, and both network drivers' interrupts call it: a frame arriving in the middle
  of another copy changed where that copy went. `Mem`'s blocks now read the method's own
  arguments from its frame, so nothing is shared and it's safe from interrupts (and, later,
  other cores).
- [x] (4) catching errors in the language (2026-11-01; "not now" on 2026-10-30, then the
  user's own idea, and their words): `if call Load: path throws err ... ;;` (and `else`)
  stops only that call, and `throw 'no such file: ' path;` makes an error. Errors PHI
  finds itself (an index out of range, the heap out of room) are caught the same way, and
  one nothing catches stops the program as before, with the same message. `err` is an
  `Error` (`lib/phi/lang/error.phi`, which a program that catches gets without a `use`):
  kind, line, file, text, and a message that `log err` writes. Docs:
  [Errors](docs/language.md#errors-throw-and-throws). Tests `kernel32_throw`,
  `throw_program` (Linux, Windows), `kernel32_program_throw`, `throw_errors`,
  `throw_cores_errors`, `throw_boot_errors`.
  - How: a catch is a record on a list (`phi_catch_top`, `lib/x86_32*/throw.asm`) with
    esp, ebp and where to go. In a program that catches, each method with things to give
    back at its end keeps a record of itself while it runs (`phi_unwind_top`), and a throw
    calls each one's `_unwind` routine (its tidying-up, with ebp at its frame) before
    jumping to the catch. A program with no catch has none of this, so it costs nothing.
  - Not caught: an error inside a `locked` block (what it guards may be half changed), and
    in an interrupt handler or a system call (by the code they interrupted).
- [x] (part 6) catching errors in kernels that use several cores: the catches, the methods'
  records and the error being thrown were one each for the whole kernel. Each core now
  has a block of its own (`interrupts.asm`, which owns the GDT now: a data segment for
  each core whose base is its block), reached through `fs` in kernel code; the scheduler
  keeps each task's catches as the cores take turns, kernel code resuming on a core gets
  that core's `fs`, and a throw turns interrupts off until the catch has copied its error.
  Found on the way: turning a number into text (`phi_int_to_str`, the 64-bit and floating
  point ones, and printing) wrote its digits in one buffer for the whole kernel, so two
  cores writing a number at once could swap digits; each call has its own now. Test
  `kernel32_throw_cores` (four threads on several cores, each catching 600 errors of its
  own, thrown from methods holding text to give back and from an index out of range: none
  mixed up, and the heap back where it was).
- [x] (part 7) CPU exceptions as errors: dividing by zero, an empty object or a null
  pointer (a page fault under 4 KB), memory that isn't there and a general protection fault
  become `ErrorKind.DIVIDE`, `EMPTY` and `ACCESS`. In a kernel, the exception path asks
  `throw.asm` (`phi_fault_hook`), which, inside a catch, changes the saved state so the
  interrupt returns into `phi_throw` on the faulting code's own stack; anywhere else (no
  catch, a `locked` block, an interrupt handler) it's the panic screen as before. A PHI OS
  program that catches tells the kernel its fault entry at startup (system call 10, from
  its `throw.asm`'s init through `phi_fault_register`, which each system has), and the
  kernel sends a faulting program there rather than stopping it, unless its stack has run
  off its end or the entry itself faulted. Tests `kernel32_throw_faults`,
  `kernel32_program_faults`, and a divide in `kernel32_throw_cores`'s threads.
  - [x] Linux and Windows programs, 32 and 64 bits: `phi_fault_register` installs a signal
    handler for SIGFPE and SIGSEGV on Linux (`rt_sigaction`, with a restorer for
    `rt_sigreturn`), and a vectored exception handler on Windows
    (`AddVectoredExceptionHandler`), which each change the stopped code's saved registers
    so it carries on in the fault entry, as PHI OS sends a program. Test `faults_program`,
    the same output on all four. An uncaught one now ends a program as any error does
    (`PHI:` and the message, then -1), not with the system's own crash.
  - [x] the line a CPU exception happened on: a program that catches errors has a line
    table, `phi_lines` (each line's code's address, the line and its file's name, in the
    order the code is in, ending with a mark after the PHI code), which the runtime's
    `phi_line_at` looks the faulting address up in; each system passes that address to
    the fault entry. A fault inside an asm block or the runtime has no line.
  - Not yet: a line for a fault in the runtime (a null text given to a routine), which
    would need the caller's line, from its stack; and the panic screen's line (the table
    is only in programs that catch, to keep kernels small).


- [ ] (5) `phi fuzz`: **later**, with the optimisations, before a release (the user,
  2026-11-01). Until then this phase's "Done when" waits on it; parts 1-4 are done.

#### Phase S9: Several cores

Goal: one server uses every core of its machine.

1. **The local APIC and I/O APIC** in place of the 8259 PIC, and **starting the other
   cores** (a 16-bit start routine for each, then 32-bit, with a stack each).
2. **Atomics and locks in the language:** atomic add and compare-and-swap on a variable or
   field, and a spin lock; the heap, frames and scheduler made safe across cores (turning
   interrupts off is no longer enough).
3. **Data per core** (each core's current task, its own run queue), and a scheduler on
   every core.
4. **Kernel threads:** methods already have stack frames; decide what a class variable
   means when two threads run the class's methods (shared, and a warning when one is
   written without a lock?).
5. QEMU runs tests with `-smp 4`.

**Done when:** `samples/mmo/` runs its zones on 4 cores in QEMU, the S1 benchmark of its
tick shows them doing more work than one core, and a test that hammers the heap from 4
cores ends with `Heap.used_blocks` at 0.

**Status: done but the demo's 4-zone tick, which waits for the optimising phase (2026-11-02).**
- [x] (1, first part) `proc.cores`: `Cores.Start` wakes every other core at once (the
  local APIC's INIT and STARTUP to all but this one) with a start routine copied to
  `0x1000`. Each comes into 32-bit mode with the first core's GDT, interrupt table and
  paging, turns its own local APIC on, takes a number with `lock xadd`, and waits halted
  on a stack of its own. `Cores.Run: method` runs it on every core with its number and
  waits for them all; an interrupt (vector `0xF0`) wakes them. QEMU runs with 4 cores
  now (5 of the plan), `--cores n` for others. Test `kernel32_cores` (each core sums its
  share of an array; also tried by hand with 1, 2 and 8 cores).
  - Differs from the plan: no ACPI tables yet. Waking every other core at once, and
    counting them as they arrive, needs none; the I/O APIC (for sending devices'
    interrupts to other cores) will.
  - Until locks (2), work on another core must only touch its own data: no heap, log,
    files or network there.
- [x] (1, the I/O APIC) `drivers.acpi` reads ACPI's MADT (found from the RSDP the BIOS
  leaves below 1 MB): the cores' local APIC IDs, the I/O APIC, and how ISA IRQs are wired
  to its inputs (QEMU's timer, IRQ 0, comes in on input 2; IRQs a PCI card shares are level
  triggered). `drivers.apic`'s `Apic.Start` moves the IRQs there, with the vectors they had,
  and masks the PICs; the runtime (`interrupts.asm`) then masks and unmasks in the I/O APIC
  and sends end-of-interrupt to the local APIC, so drivers and handlers don't change. Tests
  `kernel32_acpi`, `kernel32_apic` (the timer, masking, the keyboard) and
  `kernel32_apic_net` (DHCP and a ping over each card's interrupt).
  - Found on the way: the EBDA's segment, where the RSDP may be, is in page 0, which
    paging leaves unmapped for null pointers; `Paging.ReadLowWord` maps it for the moment
    a read takes.
  - Not yet: Cores.Start and the kernels switching to it by themselves; IRQs sent to other
    cores.
- [x] (1, rest) a timer on each other core (its local APIC's, counting for 10 ms, measured
  against the first core's clock), which takes the CPU back from its programs (with 3)
- [x] (2, the language) `atomic` and `locked` (the user's choice, 2026-10-30: words in the
  language). `atomic x++ n;`, `atomic x-- n;` (lock add/sub), `atomic x is v;` (xchg) and
  `atomic x is v when old` (lock cmpxchg; as a statement or a bln value) on a number,
  `bln` or pointer of up to 32 bits in memory. `lock guard;` declares a lock;
  `locked guard ... ;;` takes it (xchg, spinning with `pause` while another core has it),
  runs with this core's interrupts off, and gives it back at the end and on every
  `return`, `break` and `continue` that leaves the block. Test `kernel32_atomic` (4 cores
  adding to one counter with `atomic`, and with plain math in a `locked` block: none
  lost, where a plain `total++` from 4 cores loses some), and `atomic_errors`.
  - The interrupts-off part isn't in the plan: without it, an interrupt handler wanting
    a lock its own core's code holds would wait forever.
- [x] (2, the heap and frames) `Heap.Alloc`, `Free` and `LargestFree` work in a
  `locked heap_lock` block, which replaced turning interrupts off (that kept the flags in
  one shared variable, which two cores would have overwritten); `Frames.Alloc`,
  `AllocContiguous` and `Free` take `frames_lock` (they had no protection at all). Test
  `kernel32_cores_heap`: four cores allocating, filling and freeing 3,000 blocks each at
  once, every block holding only its own core's number, and `Heap.used_blocks` back
  where it was (this is one of the "Done when"s). Without the lock the same test crashes
  at once (double frees, then a page fault on every core).
- [x] (2, `log`) In a kernel, each `log` and `debug` statement is wrapped in a lock
  (`lib/x86_32/log_lock.asm`) once `Cores.Start` has run, so a whole statement comes out
  at once. It knows its core (by its local APIC ID), so a log whose value calls a method
  that logs doesn't wait for itself, and it keeps that core's interrupts off while held.
  Test `kernel32_cores_log` (four cores logging long lines: every one whole; with the
  lock taken out, they come out mixed).
- [x] (2, the rest of the library) and (3), together: programs on every core, with **one
  kernel lock** (the user's choice, 2026-11-01). `Cores.SharePrograms` has the other cores
  run programs from then on; each core takes a ready program no other core is running.
  Kernel code (interrupts, system calls, and the kernel's own code, task 0, which stays on
  the first core) runs on one core at a time under a ticket lock, so the scheduler, files,
  the network and the rest of the kernel library work unchanged. Whoever holds the lock
  sets `phi_current_task` to its core's task, so everything that reads it is as it was.
  Each core counts how deep it is in kernel code (the kernel's own code counts 1) and
  holds the lock while that isn't 0; the kernel lets go of it while it waits (`OS.Idle`,
  `OS.Sleep`, `OS.Yield`, so `Process.Wait`). Data per core: its task, its depth, its TSS
  (where ring 3's interrupts land), and for each other core an idle loop. A program
  killed while another core runs it counts as running until that core has let go of it,
  so its memory isn't freed under it. Single-core kernels don't change: the lock is only
  there once `SharePrograms` has run. Test `kernel32_cores_programs`: four busy programs
  making system calls on 3 or 4 cores at once, finishing in about 1.7 times the time one
  takes alone (four times, on one core), each with the same answer, then one killed while
  another core runs it, and every frame of memory back.
  - Found later, with the mmo's kill and restart: a program killed while its core waited
    for the kernel lock to make a system call made the call once it got the lock, and a
    call that sets its state (to sleep, say) brought it back, so it never ended. A system
    call from a task that has been stopped now isn't made.
  - Not yet: finer locks than the one, which the benchmarks would justify part by part;
    devices' interrupts sent to other cores.
- [x] (4) kernel threads, and what a class variable means in them (the user's choice,
  2026-11-01: shared by every thread, with a warning for writes that aren't guarded).
  `proc.threads`: `Threads.Start: method value` runs it as a task of its own, in ring 0
  with a stack of its own, scheduled on any core like a program and without the kernel
  lock, so threads run at once on several cores once programs share them; `Wait` and
  `Done`. The first core's timer takes the CPU back from a thread as from a program (not
  from kernel code inside an interrupt: the core's depth says). When its method returns,
  a thread marks itself finished and gives up the CPU. The compiler warns when code a
  thread runs (a method given to `Threads.Start` or `Cores.Run`, and every method it
  calls) writes a class variable, or a field of one, outside `locked` or `atomic`; an
  array's element isn't warned about, as that's how each thread keeps its own result.
  Test `kernel32_threads` (four threads summing their parts into their own elements and
  a shared total with atomic, using the heap, first on one core and then on several;
  four busy threads on two or more cores, faster than one after the other), and unit
  tests for the warning. Nothing in the library or the samples warns.
- [ ] (the demo) `samples/mmo`'s zones on 4 cores: the world can be split into zones
  (`Game.ZONES` in `protocol.phi`), each its own world program on its own port
  (`Game.PORT + n`) with its own save log, which `Supervisor.Keep` starts with its zone on
  the command line; the server shares the cores (`Cores.SharePrograms`); `phi load`'s
  players spread over the zones, and it checks each zone's tick (`zone N tick: ...`).
  The scripted test (`mmo/server`) passes with 1 zone and with 4, killing zone 0's world
  while another core runs it and seeing it back with its players. Measured with `phi
  load` (400 players, 40 s): **one zone holds its tick** (20 a second, none late, the
  longest 67 ms), but **four zones don't** (18 a second each, every tick late, the longest
  92 ms; with 100 players, 2 late and the longest 89 ms). A shorter timeslice on the other
  cores changed nothing, so it isn't waking up late. What's left is the one kernel lock:
  every STATE a zone sends is a system call through the network, and each zone polls
  the network and sleeps a thousand times a second, all of them taking turns for the
  lock that one zone alone never waits for. So `Game.ZONES` stays 1 until the network
  path has a lock of its own (the finer locks the user's choice left for when a benchmark
  shows the need: this is that benchmark).
  - [x] the network's own lock (the user's choice, 2026-11-02). `Net.Lock` and `Unlock`:
    one core at a time in the network's code, with that core's interrupts off; the core
    holding it can take it again (`Tcp.Write` calls `Net.Wait`, which calls `Poll`), and
    `Net.Wait` lets it go while it sleeps. Every public method of `Net`, `Udp` and `Tcp`
    takes it (a wrapper around its `...Locked` work). The cards' drivers keep their queue
    of received frames under a lock of their own (`rx_lock`), shared by the interrupt and
    `Receive`. Programs' network calls (80 to 94) don't take the kernel lock at all: the
    system call entry asks `tasks.asm`'s `phi_own_call` first, which sends a range of
    numbers that `net.calls` registered (`phi_own_first`, `phi_own_count`) straight to
    `NetCalls.Calls`, which takes the network's lock; `OS.CurrentTask` now gives this
    core's task, not the kernel lock holder's.
    - Measured on the way, with counters added for the runs: a first version that only
      let the kernel lock go once inside `net.calls` made things worse. Each call then
      took the kernel lock twice, and the entry before it (the general system call path)
      held it about 90,000 cycles each time, more than the network work itself. Waiting
      for the network's lock by reading first (and exchanging only once it looks free)
      cut its holds by about a third under contention.
    - With `phi load` (400 players, 40 s): **one zone** now holds its tick with nothing
      late (20 a second, the longest 59 ms; 11 late and 169 ms before, measured the same
      day). **Four zones** no longer get stuck (before, at 400 players, the worlds never
      emptied their queues of datagrams). Each keeps 20 ticks a second with every player,
      but about 7% of ticks are late, the longest 110 ms, so `Game.ZONES` stays 1. What's
      left: all the zones' network work is one lock's (one card, one queue), and,
      probably, each zone's once-a-second save, which goes to the one disk under the
      kernel lock and is part of the tick's time (even 10 players a zone had 50 ms
      ticks; not measured yet).
  - [x] the file system's own lock (2026-11-02), after measuring the save. With 4 zones
    and 400 players, timing each part of a tick: a zone's save (`OS.AppendFile`) held the
    kernel lock for 20 to 30 ms, and the other zones' calls waited for it. With saving
    turned off, one run had 1 tick late of 2,400 once the players were in; with it on, 598.
    So:
    - `proc.corelock`: `CoreLock`, the network's lock made into a struct any part of the
      kernel can have (`Take`, `Give`, `LetGo`, `TakeAgain`): one core at a time, its
      interrupts off while held, and taken again by the core that holds it. `Net.Lock` is
      one now. Test `kernel32_corelock`.
    - `Fat` has one: each public method takes it (a wrapper around its `...Locked` work).
      Programs' file calls (17 to 21, 31, 38 to 42) go to `Process.FileCalls` without the
      kernel lock, holding `Fat.Lock`. `phi_own_call` takes up to 8 ranges of calls now
      (`phi_own_add`: first, how many, method), the network's and the files'. Test
      `kernel32_cores_files` (four programs on several cores appending to their own file
      and a shared one while the kernel reads the disk: every record whole).
    - A file's date is from `OS.Now` (worked out from the seconds, as Hinnant's
      civil_from_days), not `drivers.rtc`, and `OS.Now` reads the CMOS clock under a lock
      of its own (`phi_clock_lock`), since a file call no longer has the kernel lock.
      `Rtc.Read` in a kernel isn't under that lock yet (only `samples/terminal.phi` uses it).
    - Measured: a save took 10 to 23 ms in a good run, and only holds up other saves. But
      the 4-zone run varies too much between identical runs for one to show the whole
      effect: 2 late of 2,400 in the best run, and the same code in later runs 320, 800 and
      more. Six runs back to back, three before and three after, went 307, 1,108, 1,600
      late and then 1,600, 1,190 and 800 (ticks counted fall when the zones fall behind),
      getting worse run after run whichever code was in. In every bad run the time is in
      sending: a tick's 100 STATEs took 70 to 200 ms (receiving up to 200 ms), against
      about 30 ms in good ones. Each `Rtl8139.Send` waits, holding the network's lock
      with interrupts off, for one of the card's 4 transmit buffers, which free up as
      QEMU hands frames to the test network's switch (`VirtualNetwork`, on the host),
      which a slow client machine can hold up. The runs vary because the computer they ran
      on was in use meanwhile (the user, 2026-11-02). So `Game.ZONES` stays 1, and the
      4-zone tick (the network's speed with four senders) waits for the optimising phase
      before a release, on a machine kept for measuring; the rest of S9 is done.

#### Phase S10: 64-bit

Goal: 64-bit kernels and programs, with more than 4 GB of memory.

1. **A loader that enters long mode,** with 4-level paging, and a memory map past 4 GB.
2. **An x86-64 backend** behind the interface from S6: 64-bit pointers, `i64`/`u64` in a
   register, SSE2 for floating point in place of the x87.
3. **The library on 64 bits:** the assembly in `lib/x86_32/` and `lib/x86_32_user/` ported,
   struct layouts with 8-byte pointers, system calls, and the start routine from S9.
4. **Tests run in both modes,** as tests made of `:Library` classes already run in 16 and
   32 bits.

**Done when:** the test suite passes as 64-bit kernels and programs, and `samples/mmo/`
runs with 8 GB of memory.

**Status: in progress (since 2026-11-01).** Decided with the user: `int` stays 32 bits and
every sized type keeps its size (only pointers become 8 bytes); 64-bit host programs come
before 64-bit kernels (H4 first, then the kernel); and 64-bit is a mode of the x86
generator, not a second backend: x86-64 shares almost everything with 32-bit x86, so (2)
the backend interface waits for ARM, which needs one. The user will test the macOS step on
their Mac.

The order: (a) 64-bit Linux programs, (b) 64-bit Windows programs, (c) 64-bit kernels
(long mode, 4-level paging, the kernel library), (d) macOS.

- [x] (a, first part) `--target linux64`: an ELF64 program at 0x400000 (`bits 64`), a
  runtime of its own (`lib/x86_64_linux/`: the syscall instruction, console, numbers as
  text), and the generator's 64-bit mode. What's the same at either width is translated as
  each instruction is written (`Widen`: the stack and frame registers, push and pop, lea);
  what isn't is each place's own (8-byte argument slots, parameters from rbp + 16, labels'
  addresses by `lea ..., [rel label]`). So far: numbers up to 32 bits (and bln, chr,
  enums), their variables and math, methods that take and give them, calls, if, while,
  when, log, debug and exit. Anything else is an error saying it isn't in 64-bit programs
  yet (`Check64`), which leaves that test to the other systems; 7 tests run as 64-bit
  Linux programs (`bitwise`, `compare_words`, `if_else`, `math`, `numbers`, `while_loop`,
  `while_many_iterations`). Register variables and inlining are off in 64-bit code for now
  (register variables came later: see "register variables" below).
- [x] (a, second part) arrays of numbers kept in place (fixed and `[atmost N]`: indexes,
  their bounds checks and the index error, `.len`, `.max`, `sizeof`, `++`, `.len is`,
  `while each`), and pointers to numbers (`addr`, `p:i`, `p + n`, comparing, casts,
  parameters and results, a `ptr<u8>` printed as text). A pointer is 8 bytes in 64-bit
  code (`PhiType.AddressSize`, which the binder sets for each program, so structs are laid
  out for where they run). `p + n` is still typed as a number, so programs see no change,
  but in 64-bit code it's worked out in all 64 bits (`IsAddress`). A register in a memory
  operand is 64 bits (`Widen`). `lib/x86_64_linux/throw.asm` has 64-bit catch records
  ready, but 64-bit code doesn't catch yet. Tests: 15 run as 64-bit Linux programs, and
  `pointer_math` (new) on all three systems.
- [x] (a, third part) structs made of numbers, pointers and arrays of them (in place,
  arrays of them, and through pointers: `p.x`, `p:i.x`, `t.next.id`), arrays of pointers,
  and the heap (`new`, `free`, `OS.Grow` by Linux's brk). Two decisions on the way:
  - **Addresses are `ptr<u8>`** (the user's choice over a new address-sized number type):
    the heaps (`memory.heap`, `memory.program_heap`) keep addresses in pointers now, so
    `Heap.Alloc` gives a `ptr<u8>` and `Heap.Free` takes one, `OS.Grow` gives a `ptr<u8>`,
    and a header's size is `sizeof HeapBlock` (24 bytes, or 32 in 64-bit code). 32-bit
    code is the same as before.
  - **`x64.Name { }`** is an assembly block's 64-bit version, beside `asm.Name { }` (chosen
    after seeing code for `asm64.Name` and for rewriting in PHI): calls don't change, the
    compiler takes the version for the code it's building, and using a block with no
    version for it is an error naming it. `x64` is a reserved word. The heap's two blocks
    have one so far.
  Tests: 19 run as 64-bit Linux programs, and `heap_lists` (new) on all three systems.
- [x] (a, fourth part) text: strs with a size and strs that grow (a slot of its text's
  address and its room, 16 bytes in 64-bit code), building them and adding to them, the
  caller's str as a parameter, str results, comparing, `has`, characters, `.len`, `.max`,
  text in parentheses, and `lib/x86_64_linux/text.asm`. Two fixes on the way: storing a
  constant into an 8-byte place (`p.next is 0`) wrote only 4 of its bytes, and a method
  giving a str took its hidden result argument as 4 bytes. A test's `NAME.MODE.expected`
  is used before `NAME.expected` (`sizeof.linux64.expected`: a pointer is 8 bytes there).
  Tests: 33 of the 51 that run as Linux programs run as 64-bit ones too, and
  `text_basics` and `heap_churn` (new) on all three systems.
- [x] (a, fifth part) arrays of numbers and pointers as parameters (`int numbers[]`): a
  view is 16 bytes in 64-bit code, laid out as in memory (the elements' address, then how
  many and the most, pushed as one 8-byte value), so `.len`, `.max`, indexes, `while each`
  and passing one on work. Test `array_views` (new); 34 tests run as 64-bit programs.
- [x] (a, sixth part) arrays of strs (`str days: 'Mon' 'Tue';`, `str names[atmost 8];`,
  `str slots[3];`): their texts' addresses and rooms are 8 bytes each in 64-bit code, and
  indexes, `++`, `.len`, `.max`, `while each`, `is` and passing an element as the caller's
  str (a copy of its slot, written back after the call) work. Two fixes on the way, in 32-bit
  code too: an array of strs with no size for its texts (`str slots[3];`) cleared its own
  table of addresses at the start instead of the texts they point to, and a program with
  one (`str names[atmost 8];`) didn't get the heap its texts grow on. Test `str_arrays`
  (new) on all three systems; 41 tests run as 64-bit programs.
- [x] (a, seventh part) str fields kept in the struct (`str name: [8];`, `chr home[atmost
  12];`): set, built, compared, indexed, `.len`, in arrays of structs and through pointers,
  and passed as text or as the caller's str. Test `str_fields` (new) on all three systems;
  42 tests run as 64-bit programs.
- [x] (a, eighth part) copying and comparing structs (`b is a`, `if b is a`), objects
  (`new Point a: 1 2;`, copies, comparing, `takes`, `is empty`, methods that borrow them
  and give new ones, objects in objects: lists and trees), new str fields (`new str bio;`),
  and struct methods. The routines each struct's objects get (free, clone, assign, set,
  renew, equal) keep their frames in 8-byte slots in 64-bit code (`Pushed`), and
  `lib/x86_64_linux/out_of_memory.asm` is new. Tests `struct_copy` and `objects_program`
  (new) on all three systems; 44 tests run as 64-bit programs, and 14 of the kernel tests
  made into programs (the crypto ones, the objects ones, `synth`, ...) give the same output
  as 32-bit and 64-bit programs.
- [x] (a, ninth part) arrays of structs (fixed and `[atmost N]`: `++` a copy or zeros, `while
  each` over them), and arrays that grow (`int scores[];`) of numbers, pointers and structs:
  in 64-bit code one is laid out as a view is (its elements' address, how many, its room:
  16 bytes), so `phi_array_grow`, indexes, `.len`, `.len is` and passing one as `int
  numbers[]` read it alike. Tests `struct_arrays` and `growing_arrays_program` (new) on all
  three systems; 48 tests run as 64-bit programs, and 15 kernel tests as programs.
- [x] (a, tenth part) catching errors (`if call ... throws err`, `throw`, and the runtime's
  errors): a catch's record and each method's are 8 bytes a field in 64-bit code, as
  `lib/x86_64_linux/throw.asm` reads them, so a throw gives back what the methods it passes
  own. The rest of the system calls (`OS.Arguments`, keys, files and folders, memory,
  clearing the screen) in `lib/x86_64_linux/system.asm`, and `ask` (`read_line.asm`). Test
  `throw_unwind` (new) on all three systems; every program test that runs on Linux runs as
  a 64-bit Linux program too (51).
- [x] (a, eleventh part) 64-bit whole numbers (`i64`, `u64`) and floating point (`f16`,
  `f32`, `f64`). For now an i64 is still worked on in edx:eax and a float on the x87, as in
  32-bit code (the same code: functionality first); what differs is that one goes as a
  single 8-byte argument, and a value is loaded onto the FPU through memory rather than by
  pushes. `lib/x86_64_linux/int64.asm` does the 32-bit code's routines in one register each,
  and `float.asm` writes floats out. Test `numbers_program` (new) on all three systems; the
  kernel tests `floats` and `int64` made into programs give the same output in both modes
  (17 kernel tests so far).
- [x] (a, twelfth part) arrays of objects (fixed, `[atmost N]` and growing), copying and
  comparing whole arrays (`b is a`, `if b is a`: numbers, structs, strs and objects), and
  arrays of structs as parameters (`Point points[]`). Tests `object_arrays_program`,
  `array_copy_program` and `struct_array_params` (new) on all three systems; 19 kernel tests
  made into programs give the same output in both modes. (`kernel32_throw` as a program
  doesn't: its `Fill` grows an array until the heap runs out, which a 64-bit program, with
  room for far more, doesn't reach before Linux stops it.)
- [x] (a, thirteenth part) method values (`method<int: str> say: addr Say;`, called through
  `rax`), and str arrays that grow (`str names[];`: each text's address and then each one's
  room, 8 bytes apiece in 64-bit code, as fixed str arrays have them). A fix on the way: the
  generator's size of an address was 2 bytes in 16-bit code, where it's 4, which broke
  copying a str array there (`array_copy` in 16 bits). Test `str_growing_arrays` (new) on
  all three systems; 22 kernel tests made into programs give the same output in both modes.
- [x] (a, fourteenth part) interfaces (`interface.Shape`, structs that have them, calls
  through a type table, `is Square`, `when` on what an interface value holds), and arrays of
  objects in struct fields (`new Shape others[atmost 4];`, whose elements the binder now lays
  out 8 bytes apart in 64-bit code). An object of a struct with interfaces keeps its 4-byte
  type table address before it, and a type table's entries stay 4 bytes, in 64-bit code
  too: the program is below 4 GB, so an entry is read into a register and jumped to. Test
  `interfaces_program` (new, the kernel test as a program) on all three systems; 26 kernel
  tests made into programs give the same output in both modes.
- [x] (a, fifteenth part) a struct's arrays without a size (`int scores[];`, of numbers,
  structs, strs and objects, in a struct): laid out as a view, so the routines each one gets
  (free, clone, equal) and the code that grows, indexes, measures and cuts one read it at
  `ViewCount` and `ViewMax`. Test `growing_array_fields_program` (new, the kernel test as a
  program) on all three systems; 29 kernel tests made into programs give the same output in
  both modes, among them `keyed_map`.
- [x] (a, sixteenth part) str arrays and arrays of objects as parameters (`str rows[]`,
  `new Node list[]`), arrays of texts kept in place (`str codes[atmost 2]: [3];`, in
  variables and fields), and `has` on arrays (numbers of up to 32 bits and pointers, texts,
  structs, objects). Tests `has_program`, `text_growing_arrays_program` and
  `array_params_objects_program` (new, the kernel tests as programs) on all three systems.
  Every kernel test that can be a program (35) now builds as a 64-bit Linux program and
  gives the same output as a 32-bit one, but `kernel32_throw` (above); the rest use what
  only a kernel has (drivers, ports, interrupts, cores).
- [x] (a, the rest) what was left for 64-bit programs:
  - `atomic` and `locked` (S9): an atomic step on a pointer is all 8 bytes of it, and a
    locked block keeps its slots as wide as an address. Found on the way: a *program's*
    `locked` block turned interrupts off (`cli`), which a program in ring 3 may not do, so
    it stopped the program, on PHI OS and on Linux and Windows alike (only kernels had
    tests). A program's block now only takes the lock. Test `atomic_program`.
  - `has` on arrays of 64-bit numbers (whole: both halves) and of floating point numbers
    (compared as `is` compares them: `0.0` finds `-0.0`, `nan` finds nothing), in 32-bit
    code too, where `has` turned them away before. Test `has_numbers`.
  - `x64` versions of the blocks programs can reach: `memory.mem`'s four (they read their
    method's arguments, 8 bytes apart in 64-bit code), `gfx.draw`'s three (whose addresses
    were `u32`s; they're pointers now) and `test.bench`'s. Tests `mem` (a library test now,
    so on every system) and `draw_surface` (drawing into memory). The blocks left without
    one are kernels' (the heap, paging, cores and drivers), as kernels stay 32-bit.
- [x] (a, register variables) A 64-bit method keeps up to four of its most used variables
  in `r12` to `r15`, chosen by the same planner and fenced by the same rules as 32-bit
  code's `esi` and `edi`: a 32-bit number in the low half (`r12d`), a pointer in the whole
  register. An index held in one is part of the address as it is when it can't be negative
  (unsigned, or just checked), and goes through `r11` with its sign otherwise, so a
  negative `int` index through a pointer still reaches before it. `p:i` with a pointer and
  an index that are each one load is one `lea`, pointers in variables are compared where
  they are, and pointer arithmetic with a simple right side no longer uses the stack. As
  64-bit Linux programs: a sieve of 5 million 0.62 s to 0.35 s (32-bit 0.35, gcc -O2 0.31),
  blending a million bytes 100 times 0.30 s to 0.13 s (32-bit 0.14, gcc -O2 0.06), and
  weblib's `test_js`, `test_js_fuzz` and `test_css_fuzz` 8% to 14% faster at the same
  size. Test `register_variables`.
  - Inlining stays off in 64-bit code. `EmitInline` can do it (pointers get 8-byte room)
    and every test passes with it on, but it made weblib's test programs 42% bigger and no
    faster, at 40 nodes or at 8, 14 or 20: an inlined method's parameters are in memory.
  - Found on the way: a number written as text went through one buffer that every thread
    shared (`phi_int_to_str`, and the 64-bit and float ones), so two threads writing
    numbers at once could get each other's digits. That was `files_threads_program`'s
    failure once in a while on 64-bit Linux. Each call has the digits on its own stack
    now, as the 32-bit runtime's do; the test passed 40 times in a row.
- [x] (a class's own loops) A `while` in a class's own code keeps the class variables it
  uses most in registers while it runs, in 32- and 64-bit code: only ones nothing else can
  reach meanwhile (no method or asm block names them, they aren't `volatile`, and their
  address isn't taken), loaded before the loop and stored after it. A sieve written in the
  class itself, as a Linux program: 0.59 s to 0.34 s in 64 bits and 0.58 s to 0.34 s in 32,
  the same as in a method. Test `class_loops`.
- [x] (b) `--target windows64`: a PE32+ .exe at 0x400000 (no relocations, so the code's
  32-bit addresses of labels hold), the same generated code as a 64-bit Linux program, and
  a runtime of its own (`lib/x86_64_windows/`: kernel32's functions called the x64 way, in
  rcx, rdx, r8 and r9 with the stack aligned and its shadow space, by `PHI_CALL`; the
  import table's entries 8 bytes), which shares the pure routines and errors with
  `lib/x86_64_linux/`. Its heap is reserved past 4 GB (at 0x500000000), so every address
  must be whole: the test suite and the kernel tests made into programs give the same
  output there as everywhere else. Casting between a pointer and an `i64` or `u64` keeps
  all of the address now. Every program test runs as a 64-bit Windows program too.
  (Windows programs, 32 and 64-bit, sometimes take more than the 10 seconds a test has
  when the whole suite runs, a test or two a run, and pass when run again: something
  outside PHI, still to look into.)

#### Phase S11: Running for real

Goal: Scenario 1's third milestone: the server boots on a cloud machine.

1. **Checking certificates** (Later's TLS item): ASN.1 and X.509, RSA and ECDSA P-256
   signatures, a set of trusted roots.
2. **Server-side TLS:** signing with the server's own key, so logins go over TLS.
3. **Disks a cloud machine has:** virtio-blk (and NVMe), behind the same block layer
   (`drivers.disk`) that ATA uses.
4. **Booting on a cloud machine:** UEFI (shared with the console OS scenario), or a BIOS
   image where a cloud offers that; serial output where the cloud shows a console.
5. **A deployment guide** in `docs/`: building the image, uploading it, opening ports.

**Done when:** Scenario 1's milestone 3: `samples/mmo/` boots on a cloud machine without
QEMU, players log in over TLS with a certificate the client checks, and it survives the
fuzzing from S8.

**Status: in progress (since 2026-11-01).** The order chosen with the user: what doesn't
need 64-bit kernels first (kernels stay 32-bit until booting on a cloud machine needs
them, step 4).

- [x] (1) Checking certificates, all in PHI, any kind of program:
  - `crypto.bignum`: numbers of up to 4096 bits as 16-bit limbs (every product and carry
    fits 32 bits), multiplied modulo an odd number by Montgomery's way (no division).
  - `crypto.rsa`: RSA signatures of a SHA-256 digest, PKCS #1 v1.5 and PSS.
  - `crypto.p256`: ECDSA on P-256 (Jacobian points, Shamir's way for u1 G + u2 Q, the key
    checked to be on the curve).
  - `crypto.x509`: DER, certificates (keys, signatures, names, dates as text,
    basicConstraints, subjectAltName; an unknown critical extension fails), a signature
    checked by its issuer's key, host names (wildcards, letter case, IPv4 addresses), and a
    chain followed back to a trusted root (issuers in order, CAs, path lengths).
  - `crypto.roots`: five RSA roots (ISRG Root X1, DigiCert Global Root G2 and Global
    Root CA, GlobalSign R3, USERTrust RSA), from Windows' store, with their fingerprints.
  - `net.tls` checks the server's certificate: its chain, the host, and CertificateVerify
    (P-256 or RSA-PSS over the transcript). A connection whose certificate doesn't check
    out fails (the error says why); `Tls.verified` is true when it did. ClientHello offers
    only what's checked (0x0403, 0x0804, 0x0401).
  - Tests `crypto_rsa`, `crypto_p256`, `crypto_x509` (a chain OpenSSL made, and changed
    ones that must fail), `crypto_roots` (Let's Encrypt's real R11, signed by ISRG Root X1
    with RSA-4096), each a library test on every system but 16-bit (`# runs only in 32 and
    64 bits`, new for tests too big for a 16-bit program); `net_http` now trusts the test
    server's own certificate (`TestWeb.root`) and checks it, and with nothing trusted
    fails to connect.
  - [x] P-384 and SHA-384 (Let's Encrypt's ECDSA chains, DigiCert's G3, Microsoft's and
    Azure's chains are signed with them). `crypto.sha512` (SHA-512 and SHA-384; 64-bit
    numbers, so not in 16-bit programs); the curve math moved out of `crypto.p256` into
    `crypto.ec`, where the curve is a parameter (an `EcCurve`), so `crypto.p384` is the
    same code with P-384's numbers, and a digest of any size works with either curve.
    `crypto.x509` reads P-384 keys and ecdsa-with-SHA384 and sha384WithRSAEncryption
    signatures; `net.tls13` checks a server's ecdsa_secp384r1_sha384 handshake signature,
    and a server's `TlsIdentity` can have a P-384 key. Tests `crypto_sha512` (FIPS 180-2's
    examples and .NET's digests), `crypto_p384` (OpenSSL's signatures and key files, and
    a P-256 key .NET used with SHA-384), `crypto_x509_p384` (a chain made the way Let's
    Encrypt's is), `tls_memory` (a P-384 server), and `tls_host_p384`: Windows' own TLS
    client checks a PHI server's P-384 chain and handshake signature. What it costs
    (`bench_tls`): signing 271 million instructions, checking 326 million, about 3.3 times
    P-256's; faster crypto waits for the optimizations, as before.
  - [x] dates: `OS.Now` (new: seconds since 1970, UTC, a `u32`) on every system: a kernel
    reads the CMOS clock (`lib/x86_32/clock.asm`), a PHI OS program asks it (system call
    43), Linux has `time` and Windows `GetSystemTimeAsFileTime`, all four agreeing with the
    host to the second (test `clock_now`). `X509.Chain` checks each certificate but the
    root against it, or against `X509.now` when that's set; the tests whose certificates
    are from 2026-11-02 set it to 2026-11-05, so they don't start failing when those
    expire (`crypto_x509` checks before and after a leaf's dates too).
  - Not yet: RSA-PSS with SHA-384 (TLS servers with RSA keys sign with SHA-256 when it's
    offered, as it is).

- [x] (2) server-side TLS, so logins go over TLS. Its foundations first (the user's
  "build good foundations"):
  - [x] ECDSA P-256 signing (`P256.Sign`) with RFC 6979's nonce, so it needs no random
    numbers, and key files (`P256.ReadPrivate`: SEC 1 and PKCS #8). It matches RFC 6979's
    own example and OpenSSL's deterministic signatures (test `crypto_p256_sign`). The DER
    reader moved out of `crypto.x509` into `crypto.der`.
  - [x] `net.tls13`: TLS 1.3 as an engine with no input or output of its own, each
    connection a `TlsSession` (keys, transcript, buffers), either side: the client as
    before, and a server that shows a `TlsIdentity` (its certificates, and its P-256 key,
    checked to be the certificate's) and signs the handshake. What arrives is given to
    it (`Room`, `Received`), and what it makes is taken from it (`Pending`, `Outgoing`,
    `Sent`), so a kernel's TCP, a program's sockets and a test's memory all drive it the
    same way. A side that fails sends the other an alert saying why; a client's records
    are encrypted from the ServerHello on, as RFC 8446 has it. `net.tls` is now the
    kernel's blocking client on top of it (the same calls as before). `crypto.random`'s
    blocks have `x64` versions. Test `tls_memory`: a client and a server joined in
    memory, on every system but 16-bit: the handshake, data both ways, 40000 bytes,
    close_notify, ChaCha20-Poly1305 and a wildcard name, and a wrong host, nothing trusted
    and a changed byte refused (with the alerts each side sees).
  - [x] `net.tlslink`: TLS on a TCP connection, driven without ever waiting (`Secure.Accept`
    or `Connect`, then `Pump` each time round a server's loop, `Read`, `Write`, `Close`),
    through whichever `Tcp` the program uses (a kernel's `net.tcp`, a program's
    `net.sockets`, which have the same calls). Test `net_tls`: a PHI server showing
    crypto_x509's leaf and three PHI clients (`net.tls`, checking the certificate) on a
    network that loses one frame in 40, each sending 20000 bytes it echoes, on both
    network cards.
  - [x] the lobby (`samples/mmo/`) takes logins over TLS only, showing the sample's own
    certificate (`samples/mmo/certs/`: a root and a P-256 certificate for
    `lobby.mmo.phi.test` it signs, whose keys are public, for the sample), and `phi load`'s
    clients check it (`--root FILE --host NAME`). 100 logins over TLS: every handshake done
    in 14.8 s (both sides in QEMU), every answer in order, and the world's tick never late.
    What a handshake costs (test `bench_tls`): signing (the server) 79 million
    instructions, checking a P-256 signature 99 million and an RSA-2048 one 40 million (the
    client checks one of each), X25519 34 million on each side: about 115 million on the
    lobby's side and 175 million on a client's. Faster crypto waits for the optimizations
    before a release.
  - [x] a check against another TLS 1.3 client: an input script's `tls PORT HOST ROOT TEXT`
    has QEMU forward the port, and the host's own client (.NET's SslStream: Windows'
    SChannel) connect to a PHI server, check its chain and host, and get a line echoed
    (test `tls_host_client`, on both network cards). So both sides of PHI's TLS have met
    another implementation: the client Windows' server (`net_http`), the server Windows'
    client.
- [x] (3) Disks a cloud machine has, behind one block layer:
  - `drivers.block`: whichever disk the machine has (virtio-blk, then NVMe, then IDE), as
    sectors from the start of the disk, with its size; `drivers.disk` (the FAT partition)
    now sits on it, so the file system, programs and saved files work on any of them.
  - `drivers.virtio`: what virtio devices share (the legacy PCI registers, turning one on,
    its queues), which `drivers.virtio_net` now uses too.
  - `drivers.virtio_blk` and `drivers.nvme` (any maker's NVMe disk, found by its PCI class
    with the new `Pci.FindClass`: an admin queue, Identify, one I/O queue pair, page
    lists for requests of more than two pages, the disk's own limit on a request). Both
    poll, and go through a buffer of their own, so a caller's buffer can be anywhere.
    `Ata` gained `Present` and `Sectors` (IDENTIFY).
  - `phi run` and `phi test` take `--disk virtio` or `--disk nvme`; a kernel test that uses
    the disk itself runs on all three (test `disk_block`: the size, sector 0, a request
    bigger than the drivers' buffers, a count the layer refuses, past the end; and
    `kernel32_files`, `kernel32_folders`, `kernel32_reboot`). Programs loaded from the disk
    were checked on each too.
  - Not yet: NVMe disks with 4096-byte sectors, and a disk whose registers are above 4 GB
    (out of a 32-bit kernel's reach: a 64-bit kernel, step 4, will have them).
- [ ] (4) booting on a cloud machine. Getting ready, with what can be checked here:
  - [x] a network's MTU: some clouds' networks carry less than Ethernet's 1500 bytes
    (Google Cloud's 1460) and say so by DHCP (option 26). `Net.mtu` takes it, and what IP
    sends and TCP's segments (the MSS it offers and takes) keep to it. The test network
    can act like such a cloud: `mtu N` drops bigger frames and `dhcp` answers DHCP itself
    (test `net_mtu`: three machines by DHCP on a 1400-byte network, 32 KB each way; with
    the MTU ignored, TCP stalls on the dropped frames).
- [ ] (5) the deployment guide

### Scenarios to write up next

Candidates, each a large project that tests a different side of PHI:

- **A game engine runtime:** rendering, loading assets, audio and input at 60 frames a
  second or more. Tests speed, SIMD and access to a GPU.
- **A game console OS:** boots on real hardware, runs games from storage, reads
  controllers. Tests drivers, USB, UEFI and real hardware.
- **Studio tools:** asset pipelines and build tools that run on Windows and Linux. Tests a
  hosted target (PHI programs that run outside PHI OS).

---

## Running on other systems

In progress: H1-H3 are done, so a PHI program builds as a 32-bit console program for Linux
and Windows (`phi build hello.phi --target linux`), and the tests run on both. This is the
plan for PHI programs running on Linux, Windows and macOS as ordinary programs, as well as
on PHI OS. It comes up in every
AAA scenario (studio tools, build machines, editors and test machines all run on those
systems), and it's most of the distance between PHI and a language a studio could choose.

### What stays the same

- PHI OS, the kernels, the samples and QEMU stay as they are. Running on another system
  is another target, not a replacement.
- The same program builds for PHI OS and for a host, unchanged.
- What a program can do is what it already asks PHI OS for. A user program
  (`phi.Name:Program`) never touches hardware: everything it does outside itself is one of
  about 60 system calls (`OS.ReadFile`, `OS.WriteFile`, `OS.Grow` for its heap, `OS.GetTicks`,
  `OS.Sleep`, the UDP and TCP calls, windows, sound), in one small runtime folder,
  `lib/x86_32_user/`. A host target is a second version of that folder, answering each call
  with that system's own, and a different file around the code (an executable instead of a
  disk image).

### Decided

- **How a program says where it runs:** a build flag, `--target linux` (or `windows`, or
  `phios`, the default), on `phi build`, `run`, `check` and `test`. The source doesn't
  change.
- **Which modules work where:** found by building, not marked by hand. A module that can't
  work in a program on that system (it uses ports, interrupts, or a kernel's calls) fails to
  bind there, and its errors become one at the `use` that brought it in: `drivers.ata doesn't
  work in a Linux program (lib/phi/drivers/ata.phi:37: user programs can't use ports ...)`.
  PHI OS programs get the same message for a kernel's module. So a module works wherever it
  builds, with nothing to keep up to date.

### Phases

| # | Phase | Size | Demo at the end |
|---|---|---|---|
| H1 | Linux, 32-bit, console | Small | `phi build hello.phi --target linux` makes a program that runs on Linux |
| H2 | Tests on the host | Small | `phi test --target linux` runs the program tests without QEMU |
| H3 | Windows, 32-bit, console | Medium | the same program as a Windows `.exe` |
| H4 | 64-bit on the hosts | Large | Linux and Windows 64-bit programs (with S10), and macOS (done, as ARM programs) |
| H5 | The network and threads | Medium | the mmo server's world and lobby running as Linux programs |
| H6 | The runtime in PHI | Medium | the hosts' sockets and threads written once, in PHI, with a little assembly per system |
| H7 | Windows and graphics | Large | a PHI game window on Windows and Linux |
| H8 | Tools for a host | Medium | a debugger steps through PHI lines; an editor shows PHI's errors |

#### Phase H1: Linux, 32-bit, console

1. **The executable:** an ELF file. NASM can write the ELF header itself, so no linker is
   needed at first.
2. **A runtime for Linux:** `lib/x86_32_linux/`, with the same calls as
   `lib/x86_32_user/` made as Linux system calls: `log` and `ask` through `write` and
   `read`, the heap through `mmap`, files through `open`, `read` and `write`, time through
   `clock_gettime` and `nanosleep`, and `exit`. Linux system calls are traps with their
   arguments in registers, as PHI OS's are, so most are a line or two each.
3. **The target flag,** and an error for a module that only works on PHI OS.
4. **Calls with no Linux equivalent** (`OS.PutCell`, the PHI OS process calls) are errors
   for this target, not something that fails when it runs.

**Done when:** the programs among the tests (`phi.Name:Program`, and `:Library` tests built
as programs) build for Linux and give the same output as on PHI OS.

**Status: done.** `lib/x86_32_linux/` answers the program calls with Linux system calls:
`log` to standard output (a statement at a time, as on PHI OS) and `debug` to standard error,
`ask` and `OS.ReadKey` from standard input (Enter is 13, as on PHI OS), files and folders,
`OS.Arguments`, time, `OS.Grow` (the heap) through `brk`, memory through `sysinfo`, and
`OS.ClearScreen` as a terminal code. The generator writes the ELF header itself, so the
executable is NASM's flat output with no linker. Not there yet: `OS.ListFiles` and
`OS.ListFolder` (a host's long names don't fit `FileInfo`'s 8.3 name), and what has no
equivalent (`OS.PutCell`, `OS.IsKeyDown`, `OS.Reboot`, the PHI OS process calls); each is an
error when the program is built. Sound, windows, the network and mailboxes come in H5 and
H7. `phi run --target linux` runs the program under WSL on Windows.

#### Phase H2: Tests on the host

1. **`phi test --target linux`** runs each test as a Linux program and compares its output,
   as it now does with QEMU's serial port. On Windows it runs under WSL.
2. **Both targets in the suite:** a test runs on PHI OS, and on the host as well when it
   can, so the two can't drift apart.

**Done when:** the program tests run on the host in a fraction of the time QEMU takes, and a
difference between the two targets fails the run.

**Status: done.** `phi test` runs each test that can be a program (`:Library` tests, built
with a `:Program` wrapper, and `:Program` tests) on Linux and Windows too, where the computer
can run them, after PHI OS: 46 of the tests, which pass on all three. A test is left to PHI OS
when it doesn't build for the system or needs QEMU (an input script, a web server, sound,
other machines); `pointers_structs` builds but writes to the VGA buffer, so it says
`# runs only on PHI OS`. `phi test --target linux` runs only those, in about 8 seconds under
WSL. `host_program` tests the calls a program makes of its system (files, folders, the heap,
time, input), on Linux and Windows. Building them found that a PHI OS program couldn't use
`has` on text (`lib/x86_32_user/` didn't have `str_has.asm`), now fixed.

#### Phase H3: Windows, 32-bit, console

1. **The executable:** a PE file with an import table, since Windows has no fixed system
   call numbers: programs call `kernel32.dll` (`WriteFile`, `ReadFile`, `VirtualAlloc`,
   `CreateFileW`, `GetTickCount64`, `Sleep`, `ExitProcess`).
2. **Calling those functions** the way Windows does (stdcall). This is the first piece of
   calling C code, which C compatibility builds on later.
3. **`lib/x86_32_windows/`,** the runtime, as for Linux. Text is converted to UTF-16 for the
   file and console calls that need it.

**Done when:** the same programs as H1 build as Windows `.exe` files and give the same output.

**Status: done.** `lib/x86_32_windows/` makes the same calls through `kernel32.dll`:
`imports.asm` is the import table (the functions by name; Windows fills in their addresses),
and each call is `call [phi_imp_Name]` with stdcall. The generator writes the PE headers: one
section, with section and file alignment both a page, so no linker is needed here either.
The heap is 128 MB of addresses reserved at the first `OS.Grow` and committed as it grows;
paths are converted to UTF-16 for `CreateFileW` and the other `W` functions. Console text is
written as bytes, not UTF-16 (PHI's text is bytes; the console shows ASCII the same either
way). `OS.KeyAvailable` asks a pipe how much is waiting, and a console whether it has any
input event, keys or not. The tests give the same output as on Linux and PHI OS.

#### Phase H4: 64-bit on the hosts

Comes with S10 (the x86-64 backend). macOS only runs 64-bit programs, many Linux
distributions don't install 32-bit support any more, and Windows on ARM emulates it, so
32-bit is where hosting starts, not where it stays.

1. **The x86-64 backend** from S10, and the System V (Linux, macOS) and Microsoft x64
   calling conventions for system functions.
2. **ELF64, PE32+ and Mach-O** executables.
3. **macOS** (`lib/x86_64_macos/`), and ARM64 once there's an ARM backend (Apple machines,
   Windows on ARM, phones and consoles).

**Done when:** the H1 programs build and pass as 64-bit programs on Linux, Windows and macOS.

**Status: in progress.** 64-bit Linux and Windows programs (`--target linux64`,
`--target windows64`) are done with S10's (a) and (b): ELF64 and PE32+, the System V
system calls and the Microsoft x64 calling convention, and every program test passing on
both. **macOS is done (2026-11-18), as native ARM code for Apple Silicon** rather than
x86-64 (`--target macos`, `lib/arm64_macos/`, `CodeGen/A64/`; no Intel Macs): Mach-O programs
and `.app`s, assembled, linked and signed by Apple's clang. [MacPlan.md](MacPlan.md) has how
it was done and where it stands; 218 of the tests run as macOS programs.

#### Phase H5: The network and threads

1. **Sockets:** the UDP and TCP calls answered by BSD sockets on Linux and macOS and
   Winsock on Windows. PHI OS keeps its own network stack.
2. **Threads:** `atomic` and `locked` work across threads made with pthreads or
   `CreateThread`, with the same rules S9 sets on PHI OS. PHI's memory model is written
   down in `docs/language.md`.

**Done when:** `samples/mmo/`'s world and lobby run as Linux programs, with clients on PHI
OS or on the host, and `phi load` holds the same tick rate.

**Status: done (2026-11-03).** The world and the lobby run as Linux and Windows programs,
and `phi load --target linux` (or `windows`) plays them with clients that are programs
too, all on this computer: 500 players in the world for a minute at 20 ticks a second,
none late (the longest 4 ms on Linux, 5 on Windows), and 500 TLS logins in the lobby,
30,000 lines answered in order, 500 quits, on both. The same clients still play the
kernels on PHI OS (500 logins; 300 players, none late).
- [x] (1) Sockets on Linux and Windows, 32 and 64 bits: `net.sockets`' calls (`OS.UdpOpen`
  to `OS.TcpStopListening`, the 15 that net.calls answers on PHI OS) in each system's
  `sockets.asm`: Linux's socket system calls (non-blocking, `MSG_DONTWAIT`), and Winsock
  (`ws2_32.dll`, a second DLL in every Windows program's import table, started the first
  time it's needed). Each call never waits, as on PHI OS. A program's sockets are checked
  as on PHI OS: on Linux a socket is its file descriptor, kept with its kind (UDP,
  connection, listener), so a wrong number (standard output, say) is refused; on Windows
  it's a slot holding Winsock's socket, whose handles can be any number. `Net.Address` is
  the address the machine would reach the internet from (or 127.0.0.1). Test
  `sockets_program` (UDP and TCP to itself over 127.0.0.1) on all four.
  - Found on the way: on Windows, `getpeername` works on a connection that is still
    connecting, so a connection is "connecting" until `select` says it can be written to
    (or failed). And Windows asks the first time a new program opens a socket whether it
    may use the network (its firewall); until someone answers, UDP sockets fail.
- [x] (the demo, first part) `samples/mmo/`'s world and lobby build as Linux and Windows
  programs, unchanged. A program in a rootfs folder built on its own now finds modules
  next to its kernel, as it does when the kernel builds it (`use zone;`). Tried by hand:
  the world on Windows with a Python player, and on Linux with a PHI one (a Linux program
  too): it joins, moves, gets 20 STATEs a second, and is back where it was after a
  restart; the lobby on Windows with Python's TLS client (OpenSSL), which checks its
  certificate: TLS 1.3, a login, `say`, the account kept across a restart, a wrong
  password refused.
  - [x] (2026-11-03) `phi load` against a world on the host. `phi load FILE --target
    linux` takes a program (`server.rootfs/world.phi` or `lobby.phi`), runs it here in a
    folder of its own with copies of the files beside it (the lobby's certificate), as a
    fresh disk has them, and runs the clients as programs (a hundred connections each) to
    127.0.0.1. The clients (`lib/phi/test/load.phi`, `samples/mmo/load_players.phi`) are
    now `:Library` with no network of their own: phi load adds the one for where they run
    (`net.tcp` and `net.udp` in a kernel, `net.sockets` in a program, which got `Net.Start`
    and `Net.Wait` so the calls are the same), and the class that makes them a kernel or a
    program. Found on the way:
    - `Tcp.Waiting` on Linux and Windows said a connection had closed when data came in
      between its two looks (the count, then a peek): about 17 of 500 lobby connections
      died mid-run that way. Data the peek finds is now data waiting; an interrupted call
      on Linux is "not yet", as in `Send` and `Read`.
    - On Windows, `OS.Sleep: 1` slept up to 15.6 ms and `OS.GetTicks` stepped by 15.6 ms
      (the timer's usual step), so the world's ticks looked late, or took "0 ms". A program
      now asks for 1 ms steps (`timeBeginPeriod`, from `winmm.dll`, a third DLL in its
      import table) and its clock is `timeGetTime`: the same milliseconds as elsewhere.
    - A module's classes start in the order they're used, so the default client's file
      has the network's `use` lines before `use test.load;` (its body talks to the
      network as it starts). And on a host the build goes next to a rootfs folder, not in
      it (a kernel's disk is made from it).
- [ ] (2) threads in programs, on every system (the user's choice, 2026-11-02: PHI OS
  programs too, so a program behaves the same everywhere), with the kernel's calls
  (`Threads.Start`, `Wait`, `Done`, as `proc.threads` has them). The parts:
  - [x] (a) PHI OS: several tasks in one program (2026-11-02). Done as planned:
    `phi_task_process`, `OS.CreateUserThread`, system calls 11 (a thread's end) and 44 to
    46, `user.threads` and `lib/x86_32_user/threads.asm`, the program's end ending every
    task of it, its memory back once no core runs any. `MAX_TASKS` is 64 (and the tables
    sized by processes in `proc.process`, `net.calls`, `proc.mail`, `gui.surfaces`,
    `proc.threads`). Test `kernel32_program_threads` (four threads on one core and on
    every core, atomic and locked across them; a thread's uncaught error ends the
    program; every frame back). The heap and catching in several threads at once wait
    for (b) and (c).
  - (a, as planned) PHI OS: several tasks in one program. Each task knows its program
    (`phi_task_process`); a thread is a task with the program's page directory, its own
    kernel stack and a stack the program gives it from its heap. System calls start one,
    end one, say whether one is done and give its number back. What belongs to a
    program (sockets, files' checks, mailboxes, its heap's end) goes by its program, not
    its task. When a program ends (`exit`, an error nothing catches, a fault, a kill) all
    its threads end, and its memory goes back once no core runs any of them. More tasks
    than 16 (`MAX_TASKS`), since threads take them too.
  - [x] (b) A block of its own for each thread (2026-11-02), as each core has in a kernel:
    its innermost catch, its methods' records and the error it throws
    (`PHI_THREAD_...` in each `throw.asm`; `phi_main_thread` for the first thread, and a
    new thread's at the top of its stack). Each system's runtime has `phi_thread_setup`
    and `phi_thread_block`, and the code generator reaches the block as the runtime does:
    on PHI OS through `gs`, a descriptor of the task's own (`phi_gdt_tasks`, one for each
    task, its base set by system call 12, so the scheduler needn't change anything); on
    32-bit Linux through `gs` too (`set_thread_area`); on 64-bit Linux through `fs`
    (`arch_prctl`); on Windows, whose `fs` and `gs` are its own, from a TLS slot in the
    TEB (`TlsAlloc`, read at `fs:0xE10` or `gs:0x1480`). Test `kernel32_program_threads`:
    four threads on every core each catching 600 errors at once (throws with texts of
    their own, indexes out of range, divisions by zero), none mixed up.
  - (b, as planned) A block of its own for each thread, as each core has in a kernel: a program's
    catches and methods' records (`phi_catch_top`, `phi_unwind_top`) are one per thread.
    On PHI OS a user segment whose base the scheduler sets for the task it runs; on Linux
    the thread area (32-bit, `gs`) or `fs` (64-bit); on Windows a TLS slot.
  - [x] (c) (2026-11-02) Threads on the hosts: `OS.ThreadStart`, `ThreadDone` and
    `ThreadFree` in each host's `threads.asm`: Linux's `clone` (the program's memory,
    files and signal handlers shared, the thread's slot cleared by Linux when it has gone)
    and Windows' `CreateThread` (on the stacks Windows gives them; finished once the
    handle is signaled). The program's heap takes a lock; each `log` takes a lock in
    programs too (the line flushed inside it), told the thread by its block, so the first
    thread's block is set up in every program now (each `threads.asm`'s
    `phi_threads_init`). A catch keeps how deep its thread (or core, in a kernel) was in
    the log's lock, and a throw back to it puts that back: before, an error in a log's
    value kept the lock, which hung every other thread, and in a kernel with cores left
    interrupts off. Linux's runtimes keep their scratch for system calls (the time, stat,
    poll, sysinfo) on the stack. Tests `threads_program` (sums, catching, the heap and
    whole lines from four threads at once, on all four hosts) and the heap and log in
    `kernel32_program_threads`.
    - Not yet: Windows' file calls from several threads at once (they share the buffers
      their paths are made wide in; fixed in H6), and `ask` or `OS.ReadKey` from several at once.
  - (c, as planned) The program's side: `user.threads` (`Threads`, the same calls) on PHI OS, and
    the host runtimes: a thread is `clone` on Linux (no C library) and `CreateThread` on
    Windows. What the runtimes keep in one place for everyone (the line `log` is building,
    scratch for system calls) becomes the thread's own or takes a lock, and the program's
    heap (`memory.program_heap`, which assumed it ran alone) takes one.
  - [x] (d) The class-variable warning (S9) for the methods a program's threads run: it
    already finds them (by `Threads.Start`, which `user.threads` has too); a unit test
    says so.
  - [x] (e) Tests on all five systems (`threads_program`, `kernel32_program_threads`): threads summing their parts, atomic and locked
    across them, the heap from several threads, catching errors in each.
- [x] (3) PHI's memory model in `docs/language.md` (2026-11-02): what a `locked` block
  sees (everything the lock's last holder wrote), what an `atomic` step orders, what
  plain reads and writes of class variables give (whole when aligned, each thread's in
  its order, nothing more), wider values, and `volatile`; the same on every system and
  kept so on a weaker one later. Every class variable now starts on a word in 32- and
  64-bit code, so that holds (and atomic steps don't straddle cache lines).

#### Phase H6: The runtime in PHI

Goal: what each system's runtime does that is logic rather than machine detail is written
once, in PHI, so a feature that reaches outside a program (files, the network, threads,
and next windows, sound and the GPU in H7) costs one PHI module, not an assembly file
for each system.

Why now: today every call a program makes of its system is hand-written assembly in each
host's folder (`lib/x86_32_linux/`, `lib/x86_64_linux/`, `lib/x86_32_windows/`,
`lib/x86_64_windows/`, and `lib/x86_32_user/` for PHI OS). H5's sockets were about 15
routines for each of the four hosts, and its threads five versions of one job, each with
its own registers and rules, and mistakes that only show when they run. H7 adds windows,
sound and the GPU, and macOS (H4) a fifth host, so the cost is about to multiply. And H7
needs half of this anyway: calling Vulkan, Direct3D or a window system is calling an
outside function, best built once as a general piece (good foundations first). No C is
involved: PHI makes the system calls, and calls other libraries' functions the way they
expect, itself. It's also the first half of C compatibility (calling C functions), without
starting that phase.

0. **Seeing where a run stopped** (done 2026-11-02, first, because moving the runtime out of
   assembly will make exactly the hangs and crashes that were hardest to find in H5, which
   showed only "timed out after 10s"). A test that runs out of time now says where each
   thread was and the calls that led there, as PHI lines and library routines:
   ```
   where it was when it was stopped:
     thread 1: OS_Sleep (system.asm), in system call 162 (nanosleep)
         called from Threads.Wait, lib/phi/user/threads.phi:48: call OS.Sleep: 1;
         called from HangThreads (class body), hang_threads.phi:11: call Threads.Wait: t;
     thread 2: HangThreads.Waiter, hang_threads.phi:15: locked guard
   ```
   On PHI OS it's each CPU (read through a QEMU monitor), kernel or program; on Windows
   each thread (stopped and read with `GetThreadContext`); on Linux each thread (stopped
   with SIGSTOP and read through `/proc`). The calls are the values on the thread's stack
   that are where one of the program's calls returns to (from NASM's listing), so they're
   found through assembly and system code too. A method written out in its caller is
   named as such, with its own file. A test that fails runs once more, and one that passes
   then is listed at the end: the computer was busy, or a race is worth a look
   (`--no-retry` turns it off). The first full run with it showed what H5's flaky Windows
   timeouts were: nothing was running from the `.exe` when time ran out, so it hadn't
   started (Windows checks each new `.exe` first), and a timeout like that now says so. Not yet: a PHI OS program's threads that aren't on a CPU
   at that moment (it would mean reading the kernel's task table), and 16-bit programs'
   calls.

1. **System calls in the language** (done 2026-11-03: `sys.Name` declarations and the
   system words `:Linux`, `:Linux32`, `:Linux64`, `:Windows`, `:PhiOS`, as decided below;
   test `sys_calls_program` on both Linuxes, and `SystemModuleTests`). As planned: A call that takes a system call's number and up to
   six arguments and gives its result, which the code generator writes for the target:
   `int 0x80` with ebx, ecx, edx, esi, edi, ebp (PHI OS, 32-bit Linux), or `syscall` with
   rdi, rsi, rdx, r10, r8, r9 (64-bit Linux, macOS later). Linux's answer comes back as it
   is (-errno when it fails). Only in programs (a kernel has no one to ask). First users:
   the Linux runtimes' simplest calls (time, sleep, files). (Not yet: moving those needs
   `OS.Sleep` and the rest answered by a PHI module rather than an assembly routine,
   which is step 3's to build; step 1 is the language and its tests.)
2. **Outside functions** (done 2026-11-03, on Windows: `use 'kernel32.dll' as Kernel32;`
   and `Kernel32.Name: type name ...: result;`, as decided below, with the result type the
   user chose for both, `: type` at the end, as method types write it; test
   `outside_functions_program` on 32- and 64-bit Windows, including user32.dll, six values
   and a pointer back, and `SystemModuleTests`. Not yet: floats, and 64-bit numbers in a
   32-bit program). As planned: A declaration of a function in another library (on Windows, a
   DLL's: `CreateThread` in kernel32.dll, `connect` in ws2_32.dll), with its arguments;
   the compiler adds it to the program's import table and calls it as that system's
   functions are called (stdcall in 32 bits; in 64, the first four in rcx, rdx, r8 and
   r9, 32 bytes of room, the stack aligned). The Windows runtimes move onto it. On Linux
   and macOS a library's functions need the program to be linked against it at load
   time (an ELF interpreter, or the macOS loader): that part waits for H7, when a window
   system or the GPU first needs it.
3. **The runtimes' logic in PHI.** (Under way. Time is done, 2026-11-03: `OS.Sleep`,
   `OS.GetTicks`, `OS.Now` and `OS.Yield` in a Linux or Windows program are answered by
   `lib/phi/host/time_linux32.phi`, `time_linux64.phi` and `time_windows.phi`, through
   their own system calls and Windows' functions; a built-in names the method that does it
   on a host (`OnHost = "HostTime.Sleep"`), as `InKernel` does for a kernel, and the
   compiler gives every host program those modules, first, each system keeping its own.
   The four routines are gone from the hosts' assembly (about 220 lines), with `phi_now`,
   the start time and four Windows imports; test `time_program`, and the mmo world under
   `phi load` holds its tick on both. Files are done too, 2026-11-03: `OS.ReadFile`,
   `ReadFileAt`, `WriteFile`, `AppendFile`, `FileSize`, `DeleteFile`, `MakeFolder`,
   `DeleteFolder` and `Rename` are `files_linux.phi` (one module for both widths, on
   `linux32.phi`'s and `linux64.phi`'s numbers and the one layout that differs, stat's)
   and `files_windows.phi`, whose UTF-16 paths are on each call's own stack: H5's gap,
   Windows' file calls from several threads at once, is closed (test
   `files_threads_program`: four threads at once on all four hosts). About 860 more lines
   of assembly gone, with seven Windows imports. A system call or outside function may be
   declared by two modules if they declare it the same way (a program's own and
   lib/phi/host's); differently is an error. And a program test that builds for no system
   now fails, saying why, rather than passing by running nowhere (that hid a clash).
   The network is done too, 2026-11-03: `OS.NetAddress` and `OS.UdpOpen` to
   `OS.TcpStopListening` are `net.phi` (what the systems share: the slots, the kinds and
   the states of a connection, the addresses, a lock around the slots that the assembly
   didn't have) on `net_linux.phi` and `net_windows.phi` (a `NetSystem` of a call or two
   each); a socket number on Linux is a slot now, as it was on Windows. The four
   `sockets.asm` are gone (about 2,500 lines), with ws2_32.dll's list in the import
   table. `sockets_program` on all four, and `phi load` holds on both systems: 500 TLS
   logins, 300 players with none late. A program gets only the parts it uses (a built-in it
   calls brings its part's modules, as `new` brings the heap), so one that has no network
   doesn't import or start Winsock. Threads are done too, 2026-11-03: `OS.ThreadStart`,
   `ThreadDone` and `ThreadFree` are `threads.phi` (a thread's number, under a lock the
   assembly didn't have, and the frame its first instructions find) on `threads_linux.phi`
   and `threads_windows.phi`. Each `threads.asm` keeps what has to be assembly: the block's
   setup, a thread's first instructions, and on Linux `clone` itself (`OS.ThreadClone`: the
   new thread comes back from it on another stack), on Windows only where those
   instructions are (`OS.ThreadEntry`, for `CreateThread`). Test
   `threads_starting_program`: threads starting threads at once, on all four hosts.) A module for each part (the network, threads, files,
   time) holding what every system shares (checking a socket's kind, keeping thread
   slots, the waiting and retrying), on top of a small module per system of constants and
   calls (Linux's numbers, Windows' functions). Moved a part at a time, the assembly
   version staying until the PHI one passes the same tests on every system. Windows' file
   calls from several threads at once (H5's gap) are fixed on the way, once for all.
4. **What stays assembly,** a few dozen lines for each system: where a program starts
   (before any PHI code can run), a new thread's first instructions (on its new stack),
   the handlers that turn a CPU fault into a throw (they change the stopped code's
   registers), loading the thread's block (`gs`, `fs`, the TLS slot), and `throw`'s jump
   back to its catch.

Along the way, smaller things that make building PHI easier:
- **Errors that say what to write instead** for the mistakes that cost a build each in H5:
  `(asm.X)` as a value (write `call x is asm.X`), several values for one text without
  parentheses (write `('W' me '.LOG')`), as a keyword used as a name already does.
- **`phi check` for every system at once,** so a change that breaks one system's module
  (step 3) shows in seconds, not after a whole test run.
- **A warning when `phi` is older than `lib/`** (the library is built into it, so a
  change there needs `dotnet build` first, and a stale one tests the old library).
- **`docs/language.md` in a file for each part** (threads, text, errors...), with an index:
  at 2,700 lines it's read in pieces, so a rule in another piece can be missed.

**Done when:** the hosts' sockets, threads and file calls are PHI modules shared by Linux
and Windows (32 and 64 bits), with assembly only for the pieces in (4); every test passes
on all five systems as before; and a new call a program makes of its system can be added
in PHI alone.

**Status: done (2026-11-03).** System calls and outside functions are in the language, and
time, files, the network and threads on the hosts are PHI modules in `lib/phi/host/`, about
4,000 lines of assembly lighter: 639 tests on all five systems, and `phi load` holds on
Linux and Windows. The network and threads are one module for both systems over a small
one for each; files are a module for each system (one for both widths of each), since Linux
and Windows share almost nothing there beyond what a call means. A new call can be added in
PHI alone (`sys_calls_program`, `outside_functions_program` do).
- Still assembly, beyond (4), and could move when something needs it: `OS.CurrentTask`,
  `OS.Grow` (under every program's heap), `OS.TotalMemory` and `OS.FreeMemory`; and what's
  tied to assembly the code generator calls directly: `log`'s buffer (`phi_print`,
  `phi_flush`), reading lines and keys (`ask` and `OS.ReadKey` share a buffer), and
  `OS.ClearScreen`, which flushes the log first. PHI OS programs keep their assembly: their
  calls are the kernel's, one instruction each.
- Not yet: floats, and 64-bit numbers in a 32-bit program, to and from outside functions;
  and libraries on Linux and macOS, loaded with the program. H7 needs these. (Callbacks and
  C's struct layout came first in H7: `addr foreign`, `struct.Name foreign`.)
- Open: `sockets_program` on 64-bit Windows ended with -1 once in a full run (2026-11-03,
  before the network moved to PHI) and couldn't be made to again; a test that passes only
  on its second run now keeps its first run's output (`NAME.first.actual`).
- A pointer and a number in 64-bit code now warn (the user's call, 2026-11-03): a pointer in
  a 32-bit number, or a number that isn't constant in a pointer, unless `as` says it's meant.
  Its first sweep found `memory.pool` keeping addresses in u32s, and the lobby too. And the
  lobby on 64-bit Windows, whose heap is past 4 GB on purpose, found a compiler bug no warning
  could: an array in a struct reached through a pointer and indexed by a variable lost its
  address's top half (`add ebx, eax`). Test `high_addresses_program`. 64-bit Linux's heap is
  low (brk), which hides such bugs; worth moving past 4 GB too, as Windows' is.

Decided (2026-11-02): **a module names its system where it names where it runs.** The
word after the colon already says that (`:Kernel` only in kernels, `:Program` only in
programs, `:Library` anywhere); the systems are narrower kinds of `:Program`:

```phi
phi.Sockets:Linux    { ... }     # built only for Linux programs, 32 and 64 bits
phi.Sockets:Windows  { ... }     # built only for Windows programs, 32 and 64 bits
```

- The words: `:Linux`, `:Windows`, `:PhiOS` (PHI OS programs only), `:MacOS` when it
  comes; `:Linux32` and `:Linux64` for one width only (Linux's system call numbers differ
  completely between them; Windows' functions don't, so it has no width words).
- One name, a version per system, each in its own file. Callers write `Sockets.Send: ...`
  and never say which system; the compiler builds the version for the target and skips
  the rest. A name can't have both a `:Linux` and a `:Linux64` version (which to build
  would be unclear); that's an error.
- Using a name with no version for the target is an error where it's used ("Sockets has
  no version for macOS"), when the program is built, never a missing piece when it runs.
- A system's word implies a program: nothing PHI builds runs as a Linux or Windows
  kernel, so the module never says both.
- Raw system calls are allowed only in `:Linux`, `:Linux32`, `:Linux64`, `:PhiOS` (and
  later `:MacOS`) modules, and outside functions only in `:Windows` ones (and later where
  H7 loads libraries), so the code that is one system's alone stays in the files marked
  for it, and everything else is the same everywhere.
- H7's class for a window on the screen is `Window` (singular), not to be confused with
  `:Windows`.

Decided (2026-11-02): **a system call is a `sys.Name` declared once with its number, and
used by name,** as `asm.Name` blocks are:

```phi
phi.Sockets:Linux64
{
	[Open: ...
		call fd is sys.Socket: 2 1 0;      # used by name, like asm.Name
	;]
}

sys.Socket: 41  int domain int type int protocol;   # declared once, with its number
sys.Close:  3   int fd;
```

- `sys` becomes a reserved word, beside `asm`, `x64` and `arm` (no `.phi` file uses it).
- The word after the dot is the programmer's name for the call, as after `asm.`; the
  number is written only in the declaration, so a `:Linux32` and a `:Linux64` version of
  a module differ in their declarations and not in the code that uses them.
- The declaration lists the arguments' types, and the compiler checks every use against
  them; the answer comes back as the system gives it (on Linux, -errno when it fails).
- Allowed only in the modules for systems with system calls (see above); `sys.Name` in a
  `:Windows`, `:Program` or `:Library` module is an error.

Decided (2026-11-02): **an outside library is brought in with `use`, under a class-like
name, and each function used is declared once with its arguments:**

```phi
phi.Threads:Windows
{
	[Start: ...
		call h is Kernel32.CreateThread: 0 0 work value 0 0;
	;]
}

use 'kernel32.dll' as Kernel32;
Kernel32.CreateThread: ptr<u8> attributes u32 stack ptr<u8> start ptr<u8> value u32 flags ptr<u32> id;
Kernel32.CloseHandle:  ptr<u8> handle;
```

- `use`, PHI's word for bringing code in, with the file's name quoted (`use kernel32.dll`
  would be read as a PHI file, `kernel32/dll.phi`); `as` is already a reserved word.
- The name after `as` is capitalized and reads as a class does (`Kernel32.CreateThread:`
  like `OS.Now` or `Sockets.Send:`); a lowercase name would look like a variable's field.
- Each function is declared once, as a `sys.Name` is but without a number, because a
  library lists only its functions' names: the compiler needs the arguments to call it
  correctly (in 32 bits the function removes its own arguments, so a wrong count breaks
  the stack; in 64, floats go in other registers than integers), and checks every use
  against them. The compiler adds the library and its functions to the program's import
  table.
- Allowed only in `:Windows` modules for now; Linux and macOS libraries use the same
  form when H7 first loads one.

#### Phase H7: Windows and graphics

What it needed of the language first, done 2026-11-03 (the user's word, `foreign`, chosen
because `from` is a name on 168 lines today and reserved words stay reserved):
- [x] `addr foreign Name`: where outside code calls a PHI method (test `foreign_program`:
  Windows' `EnumWindows` calling PHI, stopping early, in 32 and 64 bits).
- [x] `struct.Name foreign`: C's layout, in 32 and 64 bits (a real `MSG` and `SYSTEM_INFO`
  read back from Windows). PHI's own structs stay packed.
- [ ] Floats to and from outside functions (the GPU's); libraries on Linux and macOS.
  (macOS: done 2026-11-18, floats and all, in `:MacOS` modules, with `...` for a function
  that takes any number of values and `Name = 'symbol':` for one C function under several
  names. Windows' floats and Linux's libraries are what's left.)

1. **A window, drawing and input** behind the calls `gui.*` and `gfx.*` already use: Win32 on
   Windows, Wayland or X11 on Linux, Cocoa on macOS, or one library that covers all three
   (that needs C compatibility, or H6's outside functions).
   - [x] Windows, 32 and 64 bits (2026-11-03): `lib/phi/host/window_windows.phi` answers
     `OS.SurfaceOpen`, `SurfacePresent`, `NextEvent`, `CopyFont`, `SetWindowTitle`,
     `SetResizable`, `WindowFocused` and `IsKeyDown`. `samples/desktop.rootfs/`'s `sketch`,
     `notes`, `form` and `clock` build unchanged. `form` (64-bit) and `notes` (32-bit) have
     been run in real windows and looked at, with real keystrokes in `notes` and the close
     button on both; `sketch` and `clock` only built so far, and the mouse only through the
     test's posted messages. The font is Windows'
     Consolas at 8x16, not smoothed, for code page 437, drawn into `Font.glyphs` when a window
     opens (PHI OS copies the VGA card's; no font data to carry). Test `window_program`: a
     hidden window, with messages posted to it and its pixels read back, so nothing pops up.
     Not yet: `OS.OpenWindow` gives -1 (starting a program by a path on its disk is PHI OS's
     way), and a window's messages come only to the thread that made it.
   - [x] Linux, 32 and 64 bits (2026-11-03): `lib/phi/host/window_linux.phi` answers the same
     calls by speaking X11's protocol over its socket (`/tmp/.X11-unix/X0`), so it needs no
     library, on `sys.` calls alone. Pixels go to a pixmap the server keeps, copied to the
     window when they change or it needs painting, in pieces as long as the server takes. X
     has no double click (two presses close enough are one) and says a held key came up and
     went down again as it repeats (passed over, so a game sees it held). The font is the
     server's own, drawn a character at a time and read back; only ASCII, since its other
     codes aren't code page 437's. No authentication yet (a server that wants a cookie
     refuses). `window_program` runs on all four hosts, hidden, on `WindowTest` (a small module
     for each system that plays the user), so on Linux it needs an X server (WSLg has one);
     without one it fails. All the samples build for Linux; `paddles` has been played on it
     (WSLg, 64 bits), by the user.
   - [x] A game on `gui.app`: `samples/desktop.rootfs/paddles.phi` (held keys, 60 frames a
     second), the same program on PHI OS's desktop, Windows and Linux. It builds for all
     five, and the user has played it on 64-bit Windows and Linux (2026-11-03). That found
     what the hidden test couldn't: making a window fixed-size hid it on Windows, as its
     style and whether it's showing are one word. `window_program` now shows its window off
     the screen to check. Not played yet: the 32-bit builds, and PHI OS's desktop.
   - [x] macOS (2026-11-18): `window_macos.phi`, AppKit through the Objective-C runtime,
     the program's pixels drawn with CoreGraphics; several windows, dialogs, menus; sound
     through an audio queue (`sound_macos.phi`); `--app` makes a `.app`. Seen on screen by
     the user (sketch.app).
2. **Sound** behind `audio.*`'s calls: done (2026-11-03), with nothing new to learn: programs
   already had `OS.SoundWrite`, `SoundRate`, `SoundQueued`, `SoundStop` and `SoundVolume`.
   - [x] `Sound` is a library on those calls, so it works in any program, not only a kernel.
     (A kernel's calls go to `Ac97` and `Fat`, which it names with `use`.)
   - [x] Windows: winmm's `waveOut` (`lib/phi/host/sound_windows.phi`).
   - [x] Linux: PulseAudio's native protocol over its socket, with no library, 32 and 64 bits
     (`sound_linux.phi`). Tried against WSLg's PulseAudio only: not yet a desktop's, or
     PipeWire's stand-in for it, nor a server that wants its cookie.
   - [x] `sound_program` runs the same program at volume 0 on all four and they print the same;
     `sound_library` runs `Sound` in a PHI OS program. It's how long sound takes that they
     check, not how it sounds. `paddles` makes sounds now, for ears to check; not yet heard.
   - What's "still to play" on Linux is counted by the clock from when the server starts on
     it, as the server reads well ahead of what's heard, and WSLg's output misreports what it
     holds. A sound that's about to end can be up to the output's real latency early.
   - Not done: a machine with no sound device fails `sound_program` rather than skipping it,
     the same gap as `window_program` has with no X server; sound from another machine (PULSE_SERVER as
     `tcp:`); recording.
3. **The GPU, on hold** until everything else is done (the user's choice, 2026-11-03; ask them
   again then). A game needs it: Vulkan, Direct3D 12 or Metal. Large, and depends on
   calling C functions (H6's outside functions, and on Linux, loading a library).

**Done when:** a PHI game runs in a window on Windows and Linux. (The arcade sample is a
16-bit program that writes to the VGA card, so it isn't the one; `paddles` is, and step 1 is
done: played on both, 2026-11-03.) Sound is built too, and the rest of H7, the GPU, is on hold.

#### Phase H8: Tools for a host

1. **Debug information** (DWARF on Linux, PDB on Windows), so a debugger steps through PHI
   lines and shows variables, not only the generated assembly.
   - [x] Windows, 32 and 64 bits (2026-11-03): `--debug` writes a `.pdb`, by phi itself as
     there's no linker (`Compiler/Phi.Cli/Pdb.cs`). Breakpoints on lines, stepping, the stack
     (64-bit code has a table of its methods for that, which only `--debug` builds carry),
     variables by name and type, structs through pointers, text as text. Such a build keeps
     variables in memory, writes every method out and gives each a frame, and its variables
     are in a section of their own, as `dbghelp` takes a variable in the code's section for
     a piece of that code. `tests/debugger.cdb` drives Microsoft's `cdb`, and `phi test
     --debug-builds` runs every Windows program test built that way. Only `cdb` has been
     tried: not WinDbg, Visual Studio or VS Code.
   - [ ] Enums by name (they show as numbers), and the growing arrays' counts (a `T x[]` shows
     as a pointer to its first element).
   - [ ] Linux: DWARF. WSL has no `gdb` or `readelf` here to check it with.
2. **A language server** for editors such as VS Code: errors as you type, going to a
   definition, completion.
   - [x] `phi lsp` (2026-11-03), with no packages, which the VS Code extension
     ([PHI-VSCODE](https://github.com/BrandonHilde/PHI-VSCODE), its 0.2.0) runs. Errors as you type, from unsaved text and in
     every file the open programs are made of; F12 to what a name is, through `a.b:i.c`,
     across files, to the file of a `use` and into the standard library; completion of what's
     in sight, and after a dot, including in code that doesn't parse yet. It answers from the
     tokens around the place and what's declared, so half-written code works. The extension
     asks it first for definitions and completions, and adds what its own scanner knows (hover,
     references, rename, documents on completions). Tried in VS Code (that repository's
     `test:integration`, inside a real one, against this repository); no other editor yet.
   - [x] `SourceChecker`, which `phi check` uses too: a module is checked in a smallest program
     around it, its system's whole runtime or a program here that uses it, and only the errors in
     it are reported. Before, `phi check` said 144 of this repository's files had errors they
     didn't have (a module not being a program, the class Machine); it's 1 now,
     `samples/code.phi`, which is a real one. What the test tools make when they run is there
     too: a load client's network, Machine and LoadSettings, and the TestWeb of a test with a
     NAME.web folder.
   - [x] One build shows every mistake: with a syntax error, `phi build` and `phi check` used
     to stop at the syntax errors, so the type errors and unknown names only showed once those
     were fixed. Now the rest of the program is checked too, and its errors are shown beside
     them, but never one a line the parser gave up on could have caused: an error on or next
     to such a line, one that names something such a line names (and then what that error's
     own line and method name, and so on), an "unknown" one whose name is written elsewhere
     in the file, and nothing at all when the line was a heading, a block's start or end, a
     `use`, a constant or in a struct. Measured by spoiling one line at a time in the tests
     and samples that build by themselves: 721 spoiled lines, and no error that wasn't
     there but for one line replaced whole by nonsense. An editor still gets the syntax
     errors alone while code is half written. Tests `ErrorsTogetherTests`.
   - [ ] In the server too, so other editors get them and they come from the compiler: hover,
     finding every use of a name, renaming (the extension's scanner does these for now), and a
     program's other systems: a program is checked for one system (PHI OS unless what it uses
     says otherwise).
3. **A formatter,** and a way to share and depend on modules (packages).

**Done when:** a PHI program on Windows is stepped through by line in a debugger, and an
editor shows its errors as it's written.

#### Phase H9: Compiled libraries

**Status: done (2026-11-05).** A project compiles into one file, and another project includes
that file without having the first one's source (the user's goal: a codebase of libraries that
extend PHI and are reused). The library's code goes inside the program, so there is nothing
extra to ship, and PHI OS needs no library system. See
[Compiled libraries](docs/language.md#compiled-libraries) and
[docs/architecture.md](docs/architecture.md#compiled-libraries).

```
phi build physics.phi --library     # makes physics.philib
use physics;                        # finds physics.phi or physics.philib
```

Chosen by the user: the file holds machine code, not assembly text; a library exposes everything
it declares (marking what's public can come later); `--library`, `.philib` and `use` finding
either; and `[Area: : int]` for what an interface's method returns.

- [x] Interface slots as labels (`phi_slot_Shape`), with no change to what programs do. Class
  variables' labels are always `VALUE_Class_name`, and an import slot's says its library by name.
  Checked over 31 builds of 10 programs: the machine code stayed byte-identical.
- [x] An interface can say what a method returns. Pointers and `chr`s now stay what they are
  through an interface: a pointer used to be cut to an `int`, which lost its top half on 64-bit
  Windows, whose heap is above 4 GB.
- [x] Methods bound from their headers alone, and each file's interface written as PHI.
- [x] `--library`, for every system: an ELF object from NASM, and no linker. The final build
  writes the bytes as source, with `dd label` at each address, in its usual `-f bin` run.
- [x] Libraries that use libraries, a version check, and two libraries with interfaces of their
  own in one program.
- [x] A program gets only the methods it reaches: each method is a section of the object.

**Tests:** `library_use_program` (Linux and Windows, 32 and 64-bit), `library_use` (a kernel),
`library_disk` (a program on a PHI OS disk), `library_chain_program`, `library_errors`,
`interface_results_program`, `interface_results_errors`. By hand: the same program gave the same output from
source and from the library on all four host systems, and all of `lib/phi/crypto` as one 1.2 MB
library passed every crypto test run against it (40 runs, with RSA, P-384 and X.509). A
program using only SHA-256 from it kept 7 of its sections, with no RSA.

**Not done, and not needed yet:**

- A library's class variables and text always go in, reached or not: only methods are left out.
- A program can't call a library's `asm.` blocks directly, and a debugger steps over its code.
- Calls into a library aren't written out in place, as a small method's can be. A program with a
  library always keeps the records that catching errors needs. (Speed: for the optimising phase.)
- Not tried: going to a definition in a library from an editor, whose file isn't text.
- `library_use_program (windows)` failed once and passed on its retry, the first run after a
  compiler rebuild (2026-11-05); 26 runs in a row with no retries then passed, some with the
  library built fresh. Its failure wasn't saved. The full suite (764 of 764) had one retry of
  the same kind, `interfaces_program (windows64)`, whose `.exe` never started while Windows checked
  it, which may be what this was too. If it comes back with its program running, look there.

**Not in this phase:** DLLs and `.so` files, loading a library while a program runs, and C code
calling PHI. Reading C's object files could use the same route, and stays with C compatibility.

### Order

As of 2026-11-05. H1-H3, H5 and H6 are done, and 64-bit Linux and Windows programs work (H4,
with S10). H7's windows and sound are done on Windows and Linux, and H8's debugger on Windows
and language server are built. H9's compiled libraries are done.

Waiting, each for something:

- **macOS** (H4, H7, H8's parts of it): done 2026-11-18 as native ARM programs
  ([MacPlan.md](MacPlan.md)); of H8, lldb stops on PHI's lines and shows the calls, not
  variables by name yet.
- **The GPU** (H7): on hold until everything else is done, then to be asked about again.
- **C compatibility:** on hold until the other features are done. H6's outside functions are the
  first half of it. (Self-hosting was too, until 2026-12-22: it's PHI 1.5, in
  [SelfHostPlan.md](SelfHostPlan.md).)
- **A real cloud machine, and 64-bit kernels:** no boot on one until there's a release, and
  kernels stay 32-bit until that needs them.
- **`phi fuzz` and optimising:** in the phase before a release, in an environment of their own.
- **Showing characters beyond ASCII:** text holds them now (below), but PHI OS's fonts have
  256 characters (a larger font loaded from a file is the next part), a Windows console shows
  them only when it's set to UTF-8 (the runtime doesn't set it, and reads its arguments with
  `GetCommandLineA`), a key typed on Windows past 255 is dropped, and `Text.Upper` and
  `Text.Lower` change ASCII letters only. None of it has been run on Windows.

**Text past ASCII (2026-11-14).** As C has it, by the user's choice, with C compatibility in
mind: a `str` is bytes in UTF-8 and a `chr` is one byte, so nothing is laid out differently
and a library's version stays 1.0. A 4-byte `chr` was looked at and dropped: about 45 loops in
the libraries, PHI OS and the code library copy text a byte at a time with `out++ p:i as chr`,
which carries UTF-8 across whole today and would have written each byte above 127 as a
character of its own. A whole character is an `int`; there's no type for one (one can be added
without changing any of this, if `log (Utf8.Of: c)` proves too much to write).

- A string literal holds any character, typed as it is or by its number as C writes it
  (`\u00E9`, `\U0001F600`), as its UTF-8. `\xNN` is still one byte as it is. A file that
  isn't UTF-8, half of a UTF-16 pair and a number past 10FFFF are errors.
- One character where a number goes is its number (`int e: 'é';` is 233). Into a `chr` or a
  `u8`, or compared with one (`name:3 is 'é'`), it's an error: it would be cut to another
  character, or never equal, with nothing to say so.
- `user.utf8` (`Utf8.Count`, `Valid`, `At`, `Size`, `Before`, `Write`, `Of`, `Widen`), in PHI,
  for any kind of program. Bytes that aren't a character are each U+FFFD.
- Windows paths and window titles are made UTF-16 by `Utf8.Widen` (each byte was taken for a
  character). Built for both Windows targets, not run.
- Tests `utf8` (16-bit, kernel, Linux in 32 and 64 bits), `utf8_program`, `utf8_errors`.

**Fixed limits lifted (2026-11-14).** Three of the sizes that sent large programs to
workarounds. None changes how anything is laid out, so a library's version stays 1.0.

- **A `str` that grows: while there's memory** (it stopped at 65,535). Its room was always
  30 bits; the stop was a number. Out of memory, text that doesn't fit is `ErrorKind.TEXT`,
  as it was at the old stop, and the `str` is what it was.
- **An array or `str` in place: 16,777,216 elements, 1 GB in all** (16,384; still that in
  16-bit code). A class's variable is in the program's file, zeros and all, so a big one
  there makes a big file: zeros kept out of the file is a backend part, on hold.
- **A method's variables: 1 MB in a program on Linux or Windows, 32 KB on PHI OS** (4,096
  bytes; still that in kernels and 16-bit code, whose stacks are small and have nothing
  under them). A frame of more than a page is reached a page at a time, each touched, so
  the page under a stack is always what stops it. Without that, a 30,000-byte frame near
  the end of a thread's stack went past the two pages kept under it and wrote over the
  heap (tests `big_frame_program` and `kernel32_program_frames` fail that way with it off).
- Tests `big_arrays`, `big_frame_program`, `kernel32_program_frames`; `text_fits`,
  `str_grow`, `text_new_fields` and `str_length_kept_program` for the `str`.

**The length kept in a `str` itself: measured, and not done.** It would speed up adding to a
long `str` that's a field, an element or a class's variable (a method's own already
remembers its length). Three million appends, 64-bit: at 160 bytes 0.15 s against a method's
own 0.23, at 1,600 bytes 0.24 against 0.20, at 16,000 bytes 0.91 against 0.23. So it only
matters for text of many thousands of bytes built in a field, and weblib, the heaviest user
of text, builds its text in a buffer of its own with a length (`WlBuf`): it has four `str`s.
It would cost a slot in every `str`, every library built again, and care wherever text is
written through a pointer. To look at again if a program shows up that needs it.

Still fixed: a program's stack size, which a program should be able to state (64 KB on PHI
OS, the system's elsewhere).

**`exists`, and no type for a value that may not be there (2026-11-14, the user's choice).**
`maybe int` (a value or nothing, which the compiler makes a caller check) was written up and
turned down: a find gives a place, a place is never less than zero, so -1 is always free to
say "not there"; `Map.Get` takes what to give when the key isn't there; an object can be
`empty`; and what must not be missed can `throw`. What was wanted is the question in a
word: `if place exists` is `place >= 0` for a whole number that can be negative, `is not
empty` for an object and `is not 0` for a pointer, and an error for what can't be less than
zero. `not x exists` is about the whole of it. Tests `exists`, `exists_errors`,
`exists_name_errors`. A `when` that leaves out a case stays as it was: a warning for an
enum's values, and an `else` says the others are known.

**Making PHI faster, stage 0 (2026-11-14).** The plan is `PerformanceStrategy.md` beside this
repository: match C# on `bench/` with an optimiser of PHI's own, 64-bit programs first,
checks kept. What stage 0 found by profiling, and fixed where it was small:
- **A lock in a program with one thread** was taken with `xchg`, a full barrier of about 20
  cycles, twice for each object made and freed (the heap's `locked heap_lock`): 47% of
  `lists`. Each program's runtime has `phi_threads_many`, set by the thread that starts a
  second one before it exists (`HostThreads.ThreadStart` on Linux and Windows,
  `OS_ThreadStart` on PHI OS); until then `locked` takes its lock with a plain store. A
  lock held that way when a thread starts is seen as held. Kernels keep `xchg` and `cli`.
  `lists` 0.458 s to 0.345 s in 64-bit code, 0.375 to 0.27 in 32-bit.
- **Text copied a byte at a time** (`lodsb`/`stosb`) and its end found a byte at a time:
  `phi_strcpy` and `phi_str_end` measure with `phi_strlen` (16 bytes at a time in 64-bit
  code, 4 in 32) and copy with `rep movsb` from 32 bytes, leaving every register as the
  generated code expects. Copying a text of 20,000 characters 20,000 times: 0.23 s to
  0.025 s. **Numbers as text** divide by 10 with a multiply by its reciprocal, not `div`.
  Test `text_copy_edges_program` (lengths around the 32-byte switch, an exact fit, cuts, and
  numbers at their limits). `strings` didn't move: its time is the number of calls, about
  25 short pieces measured each time round, and a literal's length is known when it's
  built, which the generator doesn't use yet (stage 2).
- `lists` is still 2.2 times C#'s: the rest is the heap's own work and `takes`, whose
  line takes a third of what's left; its fields' alignment was tried and isn't it.
- `phi compare --check FILE [--tolerance N]` fails a benchmark whose time over gcc -O2's
  or C#'s is more than N percent (10) over the same ratio in a file `--save` wrote: ratios,
  so it means something on another computer.

**Making PHI faster: cheaper objects (2026-11-14).** The heap's own methods go through
the intermediate form now, which needed it to take, as the generator has them:
- **locked**: a plain store while the program has one thread, xchg after; given back at the
  end and before a return, break or continue out of it; what catches errors kept and none
  caught inside, as the generator does. A loop with a locked block (or an atomic step)
  holds no class variable in a register: one written back before the lock would be written
  outside it, over another thread's (`ir_locked_program`, two threads, found it: 151 of
  200,000 increments lost).
- **unsafe** (its checks were already left out); **a call of an assembly block**, which may
  change any register, so every value lives in the frame across it; **p:i.field**, a field
  of a struct element through a pointer, as the heap reads its blocks; **sizeof**.
- Two numbers worked out when it's built, as the instruction would (32 bits wrap, a
  shift's count cut, a division by 0 left to the CPU): `~7` isn't worked out on every Alloc.
- `Heap.Free`'s report of memory it wasn't given is a method of its own, `Heap.Corrupt`, so
  Free is only what it does each time. A small block's zeroing stays the assembly routine:
  a PHI loop was no faster through the form and slower through the generator.
- The generator: `takes` into an empty target (a list's next one) calls no free.
- lists, 64-bit: 0.345 s to 0.33 (generator) and 0.25 (`PHI_IR=1`); gcc -O2 0.21, C# 0.164.
- Checked: with `PHI_IR=1`, 180 of 180 64-bit Linux tests (4,348 methods through it) and
  2,400 phi fuzz programs; without, 763 of 763, 620 unit tests and 300 object programs.

**Making PHI faster, stage 1 continued: f64s, arrays, when, class variables in registers.**
`PHI_IR=1` now takes, as well:
- **f64s** in xmm registers (`f32` and `f16` stay the generator's), its contract kept: an f64
  goes to a method as 8 bytes pushed and comes back in st0, taken off it when unused.
  Comparisons as IEEE has them (not a number fails all but `!=`), conversions as the
  generator's (`as int` is the 64-bit value toward zero, cut); constants read from the
  generator's table, made once per method; `movaps` between registers, as `movsd` waits
  for whatever last wrote the destination (that alone halved mandelbrot).
- **A class's arrays of a size**, each index checked as the generator checks it (not when
  it's a mask smaller than the array, `x & 0xFF` of 256), `addr list:i`.
- **when** on numbers and enums: a table of jumps for four or more values close together,
  otherwise a compare for each.
- **The class variables a loop changes, in registers through it**, by the generator's own
  rule (`EmitLoopHolding`: not volatile, nothing reaching them by address, an atomic step,
  assembly or an interrupt handler): read before the loop, written back after it, before an
  error it stops with, and around a statement that needs them in memory (a call, a return,
  a division that may stop), read again after. Not in a loop where such a statement has a
  break or continue. phi fuzz found two mistakes on the way: a loop inside one holding them
  let them go, and a call deep in the loop's body wasn't seen (the generator's NeedsMemory
  asks of one statement, not what's inside it). Test `ir_held_program`.
- `n * 3 + 1` as one `lea`; `(n & 1) is 0` as one `test`; if/else laid out then, else,
  after. `PHI_IR_SKIP=A.B,...` leaves methods to the generator, to find which one differs.
- 64-bit, best of five, PHI_IR=1 over C#: sort 0.77, interp 0.87 (0.69 s to 0.53), crc 0.92,
  fib 0.96, matrix 0.97 (0.41 to 0.14), sieve 0.99, mandelbrot 1.05 (0.30 to 0.12), collatz
  1.11, strings 1.30, lists 2.10: 1.06 together (it was 1.53).
- Checked: every 64-bit Linux test with it (178, 2,869 methods through it), 2,400 phi fuzz
  programs with nothing wrong; `ir_floats_program`, `ir_arrays_program` and
  `ir_held_program` give the generator's output.

**Making PHI faster, stage 1: an intermediate form, a method at a time (2026-11-14).**
`PHI_IR=1` builds a 64-bit program's methods through a form of PHI's own (`CodeGen/Ir/`),
each with its values in registers, where it takes every statement and expression in the
method; any other method is the generator's, as before. Both keep one contract (arguments
pushed first to last, 8 bytes each; the frame on rbp; the result in eax, a 64-bit number in
edx:eax, a pointer in rax; r12 to r15 kept), so either calls the other, and the form grows
a kind of thing at a time, each proven by the suite run through it.
- What it takes: whole numbers of every size, bln, chr, enums; pointers, `p:i`, `p + n`,
  `new` and `free`; fields of self, through a pointer, through a borrowed struct parameter
  and of a class's struct; struct methods; a class's variables; the int and u32 check; if,
  while, break, continue, return and calls. Division by a number is the generator's own
  shift or multiply.
- How: lowering refuses what it doesn't know exactly (`PHI_IR_TRACE=1` says why), a
  peephole pass (jumps through empty blocks, dead values, a temporary copied into a
  variable), liveness, and linear-scan registers weighed by loop depth (a value across a
  call gets r12 to r15). Loops are tested at the bottom. Each return gives its value where
  it is. A line's mark waits for its first instruction, so a line whose code was taken out
  doesn't take the next one's place in an error (found: library_use_program said line 128).
- **An operator's right side is worked out before its left**, as the generator does (it
  keeps the right on the stack), which a program sees when both sides call methods that
  change what the other reads; a call's arguments go first to last. The reference doesn't
  say: found by `ir_pointers_program`, left for the user to decide. (Decided 2026-11-15:
  left first, in both; see "Left to right" below.)
- 64-bit, best of five: fib 0.41 s to 0.31 (C# 0.33), collatz 0.53 to 0.40 (C# 0.31),
  sieve 0.36 to 0.34 (C# 0.35), sort 0.28 to 0.27 (C# 0.36).
- Checked: every 64-bit Linux test passes with it (176, 2,500 methods through it), 900
  `phi fuzz` programs with nothing wrong, and `ir_integers_program` and
  `ir_pointers_program` give the generator's output.
- Not yet: arrays and their checks, text, objects a method owns, floating point (stage 3),
  catching, `when`, `log`; 32-bit code and kernels. Off unless `PHI_IR=1`.

**Version 0.1.0 (2026-11-14, the user's choice): the first with a number, a preview.**
- The number is in `Compiler/Directory.Build.props`; `phi --version` says it with the
  commit it was built from, and which compiled libraries it loads (`PhiCompiler.Version`).
- `docs/releases/0.1.0.md`: what the language has, what it runs on, how it was checked, what
  it doesn't do. No built downloads: it's built from its source.
- **A number written there that its type can't hold is an error** (`u8 small: 300;`, the
  user's choice over a warning): for a u8, i8, chr, u16 or i16, in a declaration, an
  assignment or an argument. What fits the bits either way goes in (-1 and 0xFF are both a
  u8's, as `~0x0F` is), and `as` says a cut is meant. A value worked out as the program
  runs still keeps its low bytes, as C's does. Test `number_fit_errors`.
- Two errors of syntax said the wrong thing: a line with no `;` was "expected a value but
  found the keyword 'int'" at the next line, and is "expected ';' at the end of this line"
  now; `if count = 5` was the rule about an if on one line, and says to write `is` or `==`
  (after a `while` too). Tests `no_semicolon_errors`, `equals_compare_errors`.
- `samples/code.phi`, a sketch of syntax that was never a program, is `Syntax/code.phi`
  (where the ideas are); the unit test that reads it follows.

**No power operator in an expression (2026-11-14, the user's choice).** `^` stays bitwise
exclusive or, as C has it and every `^` in the library means. The other ways were each a
compromise: a word (`2 power 10`) would be the one arithmetic operation that's a word,
asking for `add` and `multiply` beside it; `^^` in an expression would compute where
every other doubled operator assigns; `^` for power with `xor` for the bits would change
what existing code means without a word, and `xor` would look like one of `and` and `or`,
which it isn't. The statement is there, `x^^ 3;`, and now takes 64-bit and floating point
numbers: the binder writes it out as that many multiplications (`Binder.MostPower`, 64), so
there the power is a whole number known when the program is built; below 0 it's 1 over
it in a float and 0 in whole numbers, as an int's is. Tests `power_wide_program`,
`power_wide_errors`.

**Arrays of more than one size (2026-11-14, the user's choice).** `int table[3][4];`,
`table:r:c`, any number of sizes. A row is a struct the binder makes the first time a size
is used (`Binder.RowsOf`: `int[4]`, one field, its cells), and the table is an array of
them, so everything is what an array of structs and a struct's array field already were:
the layout, each index checked against its own size, 64-bit code, a struct's field
(`u8 squares[3][3];`). Where a row is used as an array (indexed, gone through, measured,
handed to `int items[]`) the binder reads it as its cells (`Binder.Cells`); copied or
compared whole, it's the struct. Numbers, pointers and plain structs only; zeros to start
with; every size a number known when built (a struct's field's a number written there,
as its one size already had to be). Tests `tables` (kernel, Linux in 32 and 64 bits),
`tables_program` (the checks, when it runs), `tables_errors`, `tables_misuse`.

**Text in order (2026-11-14, the user's choice).** `<`, `>`, `<=`, `>=` and their words
between two strs, which were an error ("strings can only be compared with is"): a byte at a
time, as C's `strcmp`, so it's the bytes' order and no alphabet's. A routine of its own,
`phi_strorder` (-1, 0 or 1), in each target's library, beside `phi_strcmp`, which is left
giving 0 or 1 as compiled libraries' code and the object routines expect: no library's
version changes. Found by trying it: `List<str>.Sort` was said to work and didn't; it does
now. Test `text_order` (16-bit, kernel, Linux in 32 and 64 bits).

**A character of a call's text is checked (2026-11-14).** `(Name):i` had no check at all:
an index of any size read whatever was there. It's checked against the room the method's
result has, as `word:i` is against the variable's (`Binder.CheckResultIndexes`, once every
method's result is known): when the program is built for an index that's a number, when it
runs for any other. The room is what's checked, not the text's length, as for every str:
256 bytes for text that grows, so `(Name):7` of 'phi' is still in its room. Tests
`str_result_index_program` and `str_result_index_errors`.

**`while each c in text`, and `as` (2026-11-14, the user's design).** A str is gone through
a character at a time, each as text (`c is 'é'`); `while each c in text as [type]` says
another way: `as int` is each character's number, `as u8` and `as chr` each byte, `as str`
the same as nothing said (the user: with no `as`, the default). `as` is the word a cast
has, with its meaning: given as this type. A `chr` stays one byte, as C's is, so `as chr` is
by byte; the reference says so where it's described.
- The parser reads `text as int` as the cast it looks like and takes it apart
  (`VarDecl.EachAs`): no array or text is made another type whole, and none of the 77
  `while each` loops in PHI, PHI OS and the libraries had one.
- The binder writes the loop as the statements it stands for (`Binder.BindTextLoop`): the
  loop's own count of bytes, the character fetched and the count moved on before the loop's
  statements (so `continue` goes on to the next), UTF-8 read in place with no library
  module. Bytes that aren't a character come one at a time; nothing reads past the zero at
  the end. The generator needed nothing.
- The text is a variable, a field or an element (or a `ptr<u8>`): the loop indexes it more
  than once, so a call's text is stored first, and so is text written there (indexing
  that isn't in 64-bit programs).
- Not for `if text has c when ...`, which still looks through arrays only.
- Tests `each_text` (kernel, Linux in 32 and 64 bits) and `each_text_errors`.

**`if list has x when ...` (2026-11-14, the user's design).** Is there an element the
condition holds for, and if so, that element: `if players has p when p.score is 0 ... ;;
else ... ;;`. `p` is a new name of whatever the list holds, the first such element inside
the `if`, and the `else` is for none. `when` for "for which" over a new word (`where`): it
reads as logic is said ("when a condition is met"), where `where` is a place; mid-line
after `has name` it can't be taken for the statement.
- The parser writes it as the statements it stands for (`Parser.FindFirst`): a `bln` nobody
  can name, a `while each` that sets it and breaks at the first element the condition holds
  for, then the `if` on the `bln` with the statements as written, in a block of their own.
  The `if`'s statements come after the loop, so a `break` or `continue` among them is
  about the loop the whole `if` is in. The loop's element stays in sight after it
  (`WhileEachStmt.Finds`). The binder and the generator needed nothing else.
- Only an `if`'s (or `elif`'s) whole condition: part of one, in parentheses, a `while`'s
  or a value to keep are errors, said once, with the rest read on.
- Tests `has_when` (kernel, Linux in 32 and 64 bits), `has_when_errors`, `has_when_misuse`.

**Left to right (2026-11-15, the user's choice).** An operator works out its left side
before its right, as C#, Java and Rust do (C doesn't say), and as a method's arguments and
`and`/`or` already went: `(Bump) - (Bump)` is 1 - 2, and `next - (Bump)` reads `next`
first. Before, both compilers did the right side first and the reference didn't say. A
store is the one the other way, also the user's choice: its value first, then where it goes
(`cells:(Pick) is (Make);` calls `Make` first, as Python does and PHI always did), so
`x++ (Bump);` reads `x` before `Bump` runs.
- The generator keeps its quicker right-first code wherever nobody can tell: only when one
  side calls something (or makes an object, swaps in one step, reads a port) and the other
  reads something that could change, or can stop the program, does it take the left first
  (`EvaluationOrder.LeftFirst`; a method's own number it never takes the address of can't
  change). Several of its shortcuts read the right side after a call on the left on
  purpose to keep right-first; those read it after now, which is what the rule says.
- The intermediate form works the left out first always; a field store's pointer was read
  before its value there, and is after it now, as the generator does.
- `phi fuzz code`: half its functions change class variables now (they changed only their
  own before), and its own working out reads `x` first in `x++ v` and a store's value before
  its index. Put back to right first, it found 4 programs wrong in 100.
- Four tests had right-first answers and have left-first ones now (`float_paths`,
  `int64_products`, `int64_whole`, `ir_pointers_program`, each checked by hand). Test
  `evaluation_order_program`: whole numbers, 64-bit, floats, pointers, text, shifts and a
  store, each in a method of its own so the intermediate form takes it.
- Not changed: two texts (or objects) compared, with a variable on the left and a call on
  the right that changes it, compare what the variable holds after the call: the left's
  address is taken first only when the left itself calls something
  (`X86Generator.LeftAddressFirst`). Taking it first anyway read the text after the call had
  freed it (found by trying it; the test has the case now).

**Making PHI faster: a method's own objects in the intermediate form (2026-11-15).** A
method with `new T x` variables went to the generator ("a variable it doesn't take"), and
`lists`' `Round` was one. Now the form takes them:
- Each of the method's own objects has a home at the top of the frame (`IrFunction.Homes`),
  never a register, zeroed at the start, so the end of the method and a throw going past can
  always find it. The values with no register come after the homes.
- `new T x: values` is the generator's `phi_renew_T` with the home's address, then the
  fields; `new T x: empty` and `x is empty` free what was there; `takes` between homes and
  fields (of an object, through a pointer, of self, on a path) is the generator's
  `EmitTakes`. A field that holds an object is read as its address. The routines are calls
  (`ObjCallI`), so what lives across them is in r12 to r15.
- Before each return the objects are freed (the generator's `EmitTidyUp`), the result worked
  out first. In a program that catches errors the method goes on the list a throw looks at
  (its own record in three homes, and a `_unwind` routine that frees them), and off it before
  it returns.
- What's known of its own objects within a block: a home it just stored to holds that, and
  an object just made has empty object fields until something may write them (a call, or a
  store through a pointer that isn't one of them). So `node.next takes head` after
  `new Node node: i` neither reads `node.next` nor checks whether to free it, and
  `head takes node` after it knows `head` is empty. Reading `node.next` there was the
  busiest line in `lists` (36% of its samples): 8 bytes at offset 4 of a node just zeroed
  16 bytes at a time, which the CPU waits for.
- Not yet: arrays of objects, an object given or returned, a copy (`x is y`), a call's new
  object kept, `takes` where the target may be inside the source.
- `lists`, 64-bit, best of seven: 0.230 s to 0.204 (gcc -O2 0.20 to 0.21, C# 0.16): 1.30
  times C#, at the bar. What's left is the heap's own Alloc and Free.
- Test `ir_objects_program` (each part checks the heap is back where it was; with the
  unwind routine broken on purpose it says so). Checked: every 64-bit test through the form
  (182), all 767 tests without it, 600 `phi fuzz objects` and 500 code and number programs.
  Little else in the tests reaches it (only `dialogs_program` has another method with
  objects the form takes; most also log or use text), so `phi fuzz objects` makes some
  methods plain now (`Frame.Plain`, two in five): their own objects made, emptied and taken
  between them and the fields of what they were lent, and numbers, with no text, arrays,
  copies or log, which the form takes. 600 programs through it, nothing wrong; with takes
  made to keep what the target had, 23 of 100 came out wrong.

**Making PHI faster: text measured once (2026-11-15).** `strings` spent 57% of its time in
`phi_strlen` and 22% in `phi_strcpy`: each part added to a text that grows was measured
before it was copied, again inside the copy, and what was added once more after it, every
part of a few bytes, each a call. Now:
- After a store or an append the text's length (for a str that keeps it) is where the copy
  ended less where the text starts: `phi_strcpy` leaves edi at the zero it wrote, and the
  numbers' routines end with it.
- The copy is given the length measured before it (`phi_strcpy_n`, beside `phi_strcpy` in
  the 32- and 64-bit libraries), and a number's digits are counted where they're written.
- A text written in the program isn't measured: its length is known when it's built
  (`KnownLength`, to its first zero).
- The text a value like `'[' line ']'` is built in on the side keeps its length, as a
  method's own str does.
- The old text is freed only when the room moved it (a call to `Heap.Free` with 0 each time
  before).
- 64-bit: 4 to 32 bytes are copied as two moves that may overlap (16, 8 or 4 at a time),
  1 to 3 a byte at a time, more with rep movsb.
- `strings`, 64-bit: 0.435 s to 0.27 (C# 0.335, gcc -O2 0.317): 0.81 times C#. Test
  `text_lengths_program`: every length from 0 to 70 copied, added and built on the side,
  each character checked, and a method's own str that keeps its length.

**The intermediate form on by default, for 64-bit programs (2026-11-15, the user's choice).**
Linux and Windows both: on Windows its first run is the user's own before 0.1.0 is tagged
(the user's choice, over keeping Windows on the generator until then). All 74 of the tests
that are programs for Windows build for 64-bit Windows with it; nothing here runs them.
`PHI_IR=0` leaves every method to the generator, and both are tested: the 64-bit tests and
`phi fuzz` run both ways (tests/README.md). 32-bit code, kernels and debug builds are the
generator's, as before.

**Locked words aligned (2026-11-15).** `phi fuzz objects` found a 32-bit Linux program that
printed right and took 20 s where it had taken 0.02: its log lock, `phi_log_owner`, was
declared after the code with no alignment, and a few bytes more code (the text change above)
put it across a 64-byte cache line. A `lock cmpxchg` there is a split lock, which Linux
traps and makes the program wait for (`x86/split lock detection: #AC ... took a split_lock
trap` in the kernel's log): no CPU time, no system time, just wall time, on every log. Each
word a locked instruction or xchg touches in the library is aligned now: the log lock (all
three), `phi_clock_lock` and the kernel's ticket lock. A class's variables were already
(`align 4` before each).
- Still open: a struct's fields have no padding, so `atomic` on a field at an odd offset can
  be a split lock in the same way. Rare (an atomic field is usually an int first, or after
  other ints), but nothing stops it; an error, or padding for such a field, is to decide.

**`++` takes a whole array (2026-11-15, the user's choice, after the freeze).** `list++ other;`
adds each element of another array of the same kind (or of itself: how many it has is read
first, so `list++ list;` doubles it), as `++` adds each one, structs, objects and text as
copies; mixed with single values in the order they're written (`list++ 0 other 9;`); into an
array that grows, an `atmost` one (an index error when it hasn't room, as for one element)
or a struct's field. Asked for after `Map`'s table growth had to add its zeros one at a time.
- The binder writes it as the statements it stands for (`Binder.AppendWholeArrays`): a block
  with each array's count kept first, then a loop adding each element, so both compilers
  build it as they build those, and every kind of element is copied as `++` copies it. The
  variables it needs have `#` in their names, which nothing can write, declared and given
  their places while binding (`DeclareHidden`). Only a variable, field or element is taken
  as a whole array; anything else is one element.
- Elements that are their bytes (numbers, pointers, method values, structs) are added in one
  copy (`AppendArrayStmt`, `X86Generator.EmitAppendArray`): room made once (an `atmost`
  array: an index error unless all of it fits), the addresses taken after that (the elements
  may move), one `rep movsb` to the end, the count added. Objects and text keep the loop, a
  copy of each. 400,000 numbers added 200 times: 0.14 s to 0.02, in 32 and 64 bits.
  `Map`'s table now grows by doubling its zeros onto their own end (`places++ places;`):
  100,000 sets 55.9M instructions to 46.3M.
- `++` on an array with a size says so now ("'fixed' always has 3 elements, so ++ can't add
  to it: declare it fixed[atmost 3] ... or fixed[] ..."), not "can't assign a whole array".
- Tests `append_arrays_program` (numbers, structs, objects, text, atmost, a struct's field,
  from itself, in a class's code and in a method; 32 and 64 bits, through the intermediate
  form and not), `append_arrays_errors`.

**`vec<T>`: the design (2026-11-15, the user's idea; parts to decide).** Several numbers
worked on by one instruction, without tying code to a width. The user's idea, after the
three ways other languages do it (types of a fixed width, the optimiser alone, intrinsics):
the optimiser vectorises simple loops by itself, and one type, `vec<T>`, says it where it
can't, with `T` the element and the width the build's. C#'s `Vector<T>` (and Java's Vector
API, Google's Highway, ISPC) do the same; Zig and Rust make the code say the width. It adds
one word, in the `<...>` form `ptr<T>` and `Map<Key Value>` already have.

*What it is.*
- `vec<T>` for `T` a whole number (`i8` to `u64`, `int`) or `f32`/`f64`: as many of them as
  a vector register holds, 128 bits on x86 today (16 `u8`s, 8 `i16`s, 4 `f32`s, 2 `f64`s).
  A value, copied whole, 16 bytes, on a multiple of 16 by the one layout rule; a variable,
  field, array element, parameter or result like any number.
- It's a short array of lanes, so it reads as one: `v:i` is lane `i` (`v:2 is 5.0;`),
  `v.len` is how many there are (and `vec<f32>.len` without a value), `while each x in v`
  goes through them.
  unchanged.
- Made from one value, every lane that (`vec<f32> s: 2.0;`), from as many as it has
  (`vec<f32> v: 1.0 2.0 3.0 4.0;`, which is an error where it has another number of lanes),
  or zeros.

*What it does.*
- `+ - *` lane by lane, and `/` for `f32` and `f64` (whole numbers: the CPU has no divide
  for them, and it's an error that says so); `& | ^ ~` on whole numbers; `<< >>` by one
  number for every lane; `-v`. A number with a vector is that number in every lane:
  `v * 2.0`. Whole numbers wrap, as PHI's do.
- `a is b` is true when every lane is the same, as two arrays compare.
- Methods, built in: lane by lane `Min: other`, `Max: other`, `Abs`, `Sqrt` (floats),
  `AddSat: other` and `SubSat: other` (8- and 16-bit: stopping at the ends, as pixels need),
  `Average: other` (u8, u16); across the lanes `Sum`, `Smallest`, `Largest`.
- Comparing lane by lane gives a mask, a `vec` of the same kind with every bit of a lane set
  where it holds: `Less: other`, `Equal: other`, `Greater: other`. A mask picks
  (`mask.Pick: then otherwise`), and asks `Any` and `All` (blns).
- Between kinds: `v as vec<f32>` for the same number of lanes (`vec<i32>` and `vec<f32>`);
  `Widen` gives the low half's lanes twice as wide and `WidenHigh` the high half's (u8 to
  u16, for pixel math); `Narrow: other` packs two back, stopping at the ends.
- Memory: through a pointer, `ptr<vec<u8>> blocks: p as ptr<vec<u8>>; blocks:i`, as PHI
  reaches memory anywhere (the view `p as u8[n]` is only for passing to a method, so it isn't
  this); and arrays of vectors. A loop over an array does whole vectors, then what's left one at a
  time.
- Not in the first: moving lanes about (a shuffle depends on the width); 256-bit vectors
  (AVX isn't on every x86-64 CPU: a build option later, as `--stack` is).

*Where.* 64-bit code first, through the intermediate form, which keeps f64s in xmm
registers already; 32-bit code and kernels after, as the optimiser went. Then the optimiser
vectorising simple loops by itself, with `PHI_IR_TRACE` saying which it did and why not the
others, built on the same operations.

*An example: brightening pixels, the case kept in assembly today (BlendRect).*

```phi
[Brighten: ptr<u8> pixels: 0; u32 bytes: 0; u8 amount: 0;]
    vec<u8> add: amount;
    u32 whole: bytes / add.len;
    while u32 i: 0; i < whole; i++;
        vec<u8> block: (pixels as vec<u8>[whole]):i;
        (pixels as vec<u8>[whole]):i is (block.AddSat: add);
    ;;
    while u32 i: whole * add.len; i < bytes; i++;      # what's left, a byte at a time
        int sum: pixels:i + amount;
        if sum > 255
            sum is 255;
        ;;
        pixels:i is sum as u8;
    ;;
[end]
```

*Decided (2026-11-15).*
1. Comparisons are methods giving masks (`a.Less: b`); `<` keeps its one meaning, a bln (the
   user's choice).
2. The CPU: SSE2, which every x86-64 has (the user's choice). PHI used only SSE2 already, in
   the generator and every .asm, so a PHI program runs on any x86-64 CPU; the cases `vec`
   is for (pixels, `matrix`) are all SSE2. Later, a build option (`--x86-64-v2`, the user's
   name) for the one-instruction forms of 32-bit multiply, whole-number min and max, `Abs`
   and `Pick`, and wider still (AVX2, 256 bits) after: the same source either way.
3. One compiler (the user: "we really just want one compiler"): `vec` is the intermediate
   form's alone, not the old generator's; what the intermediate form doesn't take yet in a
   method using `vec` is an error naming it, and taking it is work towards the old
   generator going.
4. The names (left to me): as above, matching `Math.Min`, `Math.Max`, `Math.Abs`,
   `Math.Sqrt` and an array's `.len`.

*Built (2026-11-15).* In 64-bit programs, through the intermediate form: the type, its lanes,
operators, methods, `as`, `log`, class variables and arrays, struct fields, pointers, and
given to methods and back (16 bytes pushed, xmm0 back). SSE2 for all of it; what SSE2 has no
instruction for (a 64-bit lane's multiply, min, max and comparisons; u32 and 64-bit lanes to
and from floats) a lane at a time. For it the intermediate form took three things it hadn't:
`log`, f32 values (an f64 in a register, rounded where an f32 is kept) and calls that leave
out arguments with defaults. A method that uses a vec is always the intermediate form's
(PHI_IR=0 too); what it doesn't take there yet is an error naming it. Not yet, each an error
saying so: a class's own statements (they're the generator's), catching in a method that
uses one, a method value of one that takes or gives one. Brightening 64 MB 10 times: 217 ms a
byte at a time, 36 ms a vec at a time. Tests vec_lanes_program (every operation on every
kind of lane, the expected output worked out by tests/support/vec_lanes.py), vec_program,
VecTests. Found on the way, and fixed: Windows' PHI_CALL changed r12, which the intermediate
form keeps values in across calls (a heap that grew, debug, ask).

*Finished (2026-11-15, the user: "lets finish up whats left for vec").*
- `--x86-64-v2`: pmulld, pmin/pmax of every width, pabs, pcmpgtq and pcmpeqq, packusdw,
  pmovsx/zx, pextr/pinsr for a lane known when built (pextrw and pinsrw are SSE2's, used
  always); a CPU without it is told so at the start (cpuid), exit code 1. Not Pick's
  pblendvb, whose mask is xmm0 in its SSE form (it would take a register from the allocator).
  Test vec_lanes_v2_program (vec_lanes_program built with it; NAME.build gives a test options).
- Catching in the intermediate form, for any method: a catch record in the frame (CatchI),
  the call, the record off again; a throw comes to a block (TryT's Caught) where nothing is in
  a register (the allocator keeps what's needed there in the frame), and err is a struct in
  the frame. Method values: called through (call r11 after the arguments, as the generator
  does), and addr Method.
- A class's own statements that use a vec: each one made a method of its own, written by the
  intermediate form, and called where it was.
- `vec<f32>.len` (parsed as sizeof is, with Lanes), `while each x in v` (made a while, as text's is).
- Loops made vector code by the optimiser (IrBuilder.Loops.cs), for any 64-bit program: the
  simple loops of elements at the counter, the same answers (what lanes can't do the same is
  left as written: >> after +, a shift by a variable, f32s of more than one operation, a
  64-bit multiply). Checked when it runs: nothing written overlaps anything read but itself,
  and a class's array holds the range; otherwise the loop as written. PHI_IR_TRACE says what
  it did with each loop and why not; PHI_VECTORIZE=0 leaves them. 4 million bytes, 20 times
  (p:i is q:i * 3 + k): 36 ms as written, 5 ms; brightening (vec<u8>, by hand): 217 to 36 ms.
  Test vec_loops_program: 100 loops each against itself written so it isn't (in an if), every
  element, from 0 and 3, in place and overlapping.

**One compiler (2026-11-16, the user's next step: the intermediate form to be PHI's only code
generator).** Of the 64-bit methods in tests/ and bench/ it refused 515 that morning; then 435.
What it took that day, each checked by the whole suite: addresses of places (a field through
objects, self or a pointer, a class's struct, an element), so addr of them and the counts
kept beside an array (an [atmost N] one's, an unsized field's .len and .max); a method's own
arrays, kept in its frame as its structs are; elements of arrays kept in a struct and of a
struct's unsized array (a container's), checked against how many it has when it runs; the
library's built-in routines (OS.Grow and the rest). And two things it got wrong, each with a
test: a method calling an assembly block, or catching, keeps all of r12 to r15 for its caller
(asm_registers_program, catch_registers_program); a frame of more than a page is reached a page
at a time, and one past the stack's limit is an error, as the generator's are. What it refuses
most now: text (str values, parameters, text that grows, building it: about 150 methods),
then system calls, copying and moving objects, giving an object, ++ on arrays, atomic.
PHI_IR_TRACE says, for each, what it met (a NameExpr, and which kind).

Then (the same day, "keep working on the one compiler"), to 288: text with a size (a str
parameter copied into the method's own buffer when it starts, too long an error; a method's
own str with a size; a class's; a struct's field, in place or on the heap) passed on, put in a
str with a size, measured, compared and put in order, a character read; a str parameter that's
the caller's own text (str target;) when the method only reads it; ++ on arrays of numbers,
[atmost N] ones and those that grow (phi_array_grow), and their length set; system calls;
atomic steps; objects copied (set, assign), handed over and given back (a method's own handed
over, any other cloned). Test ir_text_program. What's left most: text that grows (a method's
own, and building text), str results, a while each, a comparison of objects, ++ of a whole array.

Then, to 157: text that grows (a method's own str without a size and such a parameter, each in a
slot of its frame, freed at its end and by a throw going past); text built from values (s is 'n '
n;, s++ ...) into a str that grows or one with a size, and where it's used ('a' n, in 256 bytes of
the frame, or with a heap a slot that grows, as the generator's GrowResults); throw; methods that
give str (copied where the caller says: a slot that grows with a heap, else a buffer); a str
parameter with no default (str x;) given any text, as the generator's PushTextRef, and its .max;
a character's address (addr s:i) and writing one; a ptr<u8> put in text; while each; objects
compared (the struct's equal routine, or empty); a path from a class's variable (ec.limbs);
list++ other; for arrays of numbers; a class's arrays that grow and [atmost N] ones. Found on
the way by str_length_kept_program: text built where it's used, in a program with a heap, must
grow as the generator's does, not stop at 256 bytes. Tests ir_text_grows, ir_text_results,
ir_text_chars, ir_text_ref and ir_arrays_added (each against PHI_IR=0's output). What's left
most: arrays of objects and of text (++, their length set, an element read, kept or its address),
a method's own arrays that grow, array parameters of str.

Then, to 39: structs kept in arrays (their fields, list:i.x and p:i.x, and addresses) and objects
held in them (read as their addresses); ++ of a struct (copied from where it is, found again when
it was in the array as it moved) and of an object (cloned, a call's new one taken, none a zeroed
one); an object array's length set (the dropped ones freed); array parameters (int list[]: a view
the caller pushes, its count and most together then its elements), text arrays among them; arrays
of str without a size (a table of where each text is): read, written and grown through their
rooms .max slots on, ++ (phi_text_array_grow), their length set (dropped texts freed); addr of a
method's own variable (a pinned value: its own slot of the frame the whole method, which the
peephole leaves alone); a method's own arrays that grow (a view in its frame, freed at its end
and by a throw going past); exit in a method; an interface's method; when on text. Tests
ir_struct_elements, ir_array_params, ir_text_arrays, ir_addr_locals and ir_local_arrays. What's
left (39) is scattered: a method's own arrays of objects and of text, structs that own things,
text built from its own elements, takes, an assembly block's result.

Then, to almost none (the same day): arrays of texts kept in place; atomic steps on a method's own
variable (pinned, as addr makes it); a struct added with no value (zeros); a call's result kept
anywhere an assignment puts one; a while each over structs (the element is the struct where it is,
a borrowed object: what's written to it is the array's); a method's own arrays of objects (in its
frame, each object one of the method's own) and its arrays that grow holding objects or texts (those
freed, then the room, at its end; the unwind routine does the same, in loops of its own); has; an
assembly block's result; str through method values and interfaces, objects given to them; objects
kept in a class's variable or an element (by address, read each time: a call may change a class's);
arrays copied (b is a: bytes, objects set one by one, texts grown into; when one may be inside the
other, the copies made first, by the generator's array routines or into the frame) and compared;
interfaces' arrays (their routines go to each object's own); text built from its own elements (built
aside when they're the same element, in a slot that grows when there's a heap); takes where the
target may be inside the source (an error then, StopI). Tests ir_texts_in_place, ir_each_structs,
ir_own_object_arrays, ir_own_views, ir_array_copies.

Every 64-bit method in tests/ and bench/ then went through it (commit 7776ad7). Then the code
libraries' 64-bit programs, which it refused 39 of: the FPU's own functions (Float.Floor, Ceil,
Round, Trunc, Abs, Sqrt, Sin, Cos) and % on floats, by the same x87 instructions the generator
uses (so the same answers, edges and all); a method's own tables of texts (each element in its own
buffer in the frame, growing onto the heap, freed at the end when it did); a path from a struct
kept in memory (JsLex.tok.text.bytes: the first address at the root's place + BaseOffset). Tests
ir_fpu and ir_local_tables.

*32-bit through the intermediate form (the user's choice, 2026-11-16: "teach it 32-bit").* So that
32-bit programs and kernels have one compiler too (16-bit, the OS stage, stays the generator's for
now). It goes as 64-bit did, a method at a time: what the form can't take yet stays the
generator's, so each step is checked by the whole suite. The generator's 32-bit convention, which
the form's methods must keep to be called by and call the generator's: the arguments at ebp + 8, 4
bytes each (8 for an i64 or f64, 12 for an array: the most, how many, the elements); the result in
eax, edx:eax or st0; esi and edi the caller's (a method that uses them for its variables keeps
them: push esi, push edi), the rest anyone's. The steps:
1. The builder made target-neutral: pointer-sized loads and stores (MemKind.Q64 for an address is
   4 bytes there), the arguments' places, a view's layout (count at 4, most at 8), 64-bit values
   (i64, u64) in pairs. With 64-bit's output unchanged.
2. A 32-bit register allocator: ebx anyone's, esi and edi the caller's (eax, ecx, edx the emitter's
   own); an i64 in the frame; floats in xmm registers (SSE2, as vec has it) or the FPU's.
3. A 32-bit emitter: numbers, control flow and calls first (everything else refused), then text,
   objects, arrays, floats, each checked by the suite and the code libraries.
4. Kernels: after 32-bit programs, with interrupts and the FPU's state to look after.

Steps 1 to 3 begun (2026-11-16). The builder's values as wide as an address (NewAddress, IndexType,
Ptr, IsAddress where "an address" was meant by Is64); the allocator's 32-bit registers (ebx, and esi
and edi kept for the caller); the emitter writing 32-bit code from what it writes for 64-bit (each
64-bit register its 32-bit one, r11 edx, a qword a dword; anything else 64-bit-only stops the build),
for methods whose values are all 32 bits and whose instructions are among the first it knows
(numbers, reads and writes, calls of methods, index checks, control flow). On with PHI_IR32=1 while
it learns: then 660 of the tests' and bench's 32-bit methods go through it, and the 208 32-bit Linux
tests and the three fuzzers pass so; 64-bit code is unchanged (every test program's assembly). Most
of the rest have an i64, a float or a vec (358), then text (81).
Then, to 1148 of them (541 left): text, objects, arrays that grow, the library's routines, prints,
throws, a str result, atomic steps, the switch's table (dd and *4 there), floats (SSE2: xmm0 to xmm3
the allocator's, the emitter's xmm12 to xmm15 its xmm4 to xmm7; an f64 pushed as 8 bytes, given back
in st0 as the generator's; an f64's qword left as it is), array arguments as the generator's 32-bit
code pushes them (the most, how many, the elements). One thing 32-bit code has that 64-bit doesn't:
a library routine takes its arguments in esi and edi, the registers values are kept in across calls,
so anything other than a method's call is as an assembly block for the allocator (what's needed
after it is in the frame). Left: an i64 (363), a method a throw goes past with things to give back
(72: its record is the generator's EmitBlockField, in 64-bit terms), system calls (48: int 0x80
there), locks (39), catching (12).
Then, to 1519 (173 left, 159 of them a vec): i64s and u64s as two halves in the frame (the
allocator gives them no register; the emitter's Wide32 works each as the generator's EmitWide does,
the library's phi_mul64, phi_div64 and the rest for multiplying and dividing, compared high half
first), catching, a throw going past with things to give back, locks (the generator's
EmitBlockField given 32-bit text, records a word to a field), system calls (int 0x80). Found on the
way: a few values the builder made address-wide had to stay 64 bits (an i64 widened from an int,
a u32 made a float, a big constant), and the emitter's xmm12 to xmm15 are xmm4 to xmm7. Test
ir_wide_program.
Then to 1654 (38 left): loops made vector code, as in 64-bit code (SSE2 is 32-bit code's too), but
for lanes of i64s and a u32 made a float or back, which 64-bit code works in 64-bit registers
(the translation would make those 32 bits without a word: refused instead). The code libraries'
7 test runs pass with PHI_IR32=1 too.
A PHI OS program has no SSE (its kernel doesn't turn it on: exception 6, found by the whole suite
with PHI_IR32=1), so there a method with a float or a vec stays the generator's, whose floats are
the FPU's. With that, all 820 tests pass with PHI_IR32=1 and without it, and PHI-OS's.

**On by default for 32-bit programs too (2026-11-16, the user's choice: "on now", before 0.1.0,
so their Windows run tests 32-bit Windows through it as it does 64-bit).** PHI_IR32=0 leaves
32-bit programs to the generator (PHI_IR=0, every program). Kernels, 16-bit code and debug builds
stay the generator's. Checked: the 820 tests, the 209 32-bit ones with PHI_IR32=0 and the 211
64-bit ones with PHI_IR=0, phi fuzz code, numbers and objects, the code libraries' 7 test runs
and PHI-OS's. tests/README.md says how to run both ways.

*A text that grows remembers its length again (2026-11-16, found by `phi compare`).* Once the
intermediate form took text that grows, `strings` took 4.8 times as long in 64-bit code (1.35 s
from 0.28) and 15 in 32-bit: each `s++` measured the whole text, where the generator keeps a method's
own str's length beside it (RemembersLength, lengthOf) and a text built where it's used's. The form
keeps it too now (GrowStoreI.Length, the same rule for which strs). No test could see it: every one
passed. In 32-bit code, too: a value made by an instruction may have the register of one it reads
for the last time (three registers there), and base + n read once as where a load or store is goes
into its offset (FoldOffsets). bench/RESULTS.md: 64-bit together 0.75 times C#'s time; 32-bit faster
than the generator's everywhere but `maps` (0.26 s from 0.24) and `sort` (0.34 from 0.31), where its
three registers hold the loop's variables and what's worked out in between waits in the frame.

*A store's order, in the generator (2026-11-16).* `phi fuzz code` (seed 3625713) found the
generator storing a plain value after working out where it goes, when that called something:
`marks:((Bump) & 3) is next;` stored next as Bump left it, not as it was (a store works out its
value first, language.md). Its shortcut for a simple value into a computed place now isn't
taken when the place calls anything. It was in every 32-bit program, kernel and class's own
statements since the shortcut was written; the intermediate form had it right. Test
evaluation_order_program ("element:", a class's statement and a method's).

*Sums (2026-11-16).* gcc -O2's matrix turned out not to be a sum made vector code but two
neighbouring cells at once, each summed in order, which is exact. So: a whole number's sum in
the simple loops, a part in each lane added in after (the same, as they wrap); a float's left
as written (another order is another answer); and a loop whose body is a sum's start, a loop
adding to it and an element at its counter given it (IrBuilder.Outer.cs), a lane for each of
its steps, the element written being memory the method made with new and doesn't change (so
nothing read can overlap it, with no check when it runs). bench/matrix: 0.17 s to 0.085 s
(gcc -O2 0.045). vec_loops_program: sums and a matrix's product on every kind of lane, at
sizes 7, 9 and 19, each against itself as written.

*Left (the user may want them):* 32-bit programs (the generator would need vectors, or the
intermediate form 32-bit code: the user wants one compiler); a loop with an if in it (masks),
or a sum (a float's sum in another order is another answer); 256-bit vectors (AVX2), a build
option after --x86-64-v2.

**Stack sizes (2026-11-15, the user's choice).** As other languages do it: a thread's size
where it's made (C#'s `new Thread(work, size)`, Rust's `Builder::stack_size`), and a
program's first stack by the build (C, Rust, Zig: the linker or the build, never the
source). With names, the user's idea: `lang.stack`'s `enum.StackSize`, `SMALL` 16 KB,
`NORMAL` 64 KB, `LARGE` 1 MB, `HUGE` 8 MB, and another size said on purpose with `as`.
- `Threads.Start` and `StartWith` take it last, in programs (`NORMAL` unless they say, their
  64 KB before) and kernels (`SMALL`, their 16 KB before); less than 4 KB doesn't start. A
  program thread's stack is that much and 24 KB more below it for the error running out
  becomes, which it catches. Tests `threads_stack_program` (400 KB deep: out of room in
  `NORMAL`, finished in `LARGE` and in 3 MB) and a line of `kernel32_threads`.
- `phi build --stack normal|large|huge|bytes`: what a Windows program reserves (1 MB unless
  it says), in its `.exe`'s header. Linux gives a program's first stack the system's (`ulimit
  -s`), as for C, and says so; `small` is refused for a first stack (Windows commits 64 KB).
- PHI OS gives a program 64 KB in its kernel (in four places) out of a 4 MB space; left as
  it is (the user: PHI OS "will change lots before its release"), and `--stack` says so.

**No two results from a method (2026-11-15, the user's choice).** Asked for after the
freeze, and tried against what PHI has: "a value, or it failed" is `throw` and
`if call ... throws err` (what Go and C use two results for); two real values (a quotient
and remainder, a smallest and largest) are a struct parameter the method writes into,
`[DivMod: int a: 0; int b: 0; QR result;]` then `call DivMod: 17 5 got;`, which borrows
the caller's struct: no copy, no heap, no call in the method. Two results would only spare
declaring a small struct for a one-off pair, and be a second way to do what struct
parameters do: left out.
- Worth doing instead: the reference showing that pattern where it says how a method gives
  back several values; and returning a struct (`[DivMod: ... : QR]`), which makes a new
  object on the heap for each call today (`phi_clone_QR`), could go straight into the
  caller's variable when the struct is small: compiler work, nothing new to write.

**No position in `while each` (2026-11-15, the user's choice).** Asked for after the freeze:
`while each` giving the element's place as well as the element. Tried against the loop with
a counter, it would only save writing `scores:i` and the bound: the counter loop is checked
already, and the compiler proves its index in range from its own condition, so it has no
index checks at all (the `while each` loop had one, which is worth a look on its own). A
second way to write the same loop, and either a new word or two names that read awkwardly,
for that: left out. A loop that needs the place uses the counter, as now.

**One way to handle a failure: `throws` on a method's answer (2026-11-17, the user's choice).**
A call that failed answered 0, -1 or `false`, or threw, by the part of the library it was in,
and a failing answer could be dropped with nothing said. Asked: "can we have throws work with
all of them so that can be the universal way to handle errors?" It can, by a method saying
which of its answers mean it failed, on its end line (the user's choice of where):
`[end: count throws below 0]`, `[end: done throws false]`. Then `if call ... throws err`
catches such an answer as it catches a throw: the error's kind is `ErrorKind.ANSWER`, its
text what answered what, the call's target has the answer. A call that isn't guarded gets
the answer as before, so nothing that calls the library changes; a failing answer dropped
(`call Fat.MakeFolder: 'SYS';`) is a warning (also the user's choice).
- Tried first and left: a flag a failing method sets for the guard to find. A method that
  handles what it calls (reads a file that isn't there yet, and carries on) would trip the
  guard around it. The guard has to know which answer of the one call it guards fails.
- How it's built: nothing new in either code generator but one line each. The binder puts
  the call's answer in a variable of the guard's own and, after the call and inside the
  guard, an ordinary `if answer below 0` with an ordinary `throw` (of kind ANSWER).
- Numbers that read as what they are stay numbers (`below 0`, the user: "reads fine"); an
  answer that's opaque gets a label, an enum (the user: "would need labels"): where the
  answers are an enum's, the error says the label, `Disk.Write answered Written.REFUSED`.
- What it costs when nothing's wrong: the guard, as for any guarded call (1 to 2 ns), and
  one comparison. A failing answer caught is a throw (about 60 ns), so an answer tested by
  hand is still the way in a loop that expects it.
- Says theirs so far: the file calls (`Fat`'s, a PHI OS program's `OS.` ones, Linux's and
  Windows'); the network's, a kernel's and a program's alike (`Net.Start`, `Dns.Resolve`,
  `Udp.Open`, `Tcp.Connect`, `Listen`, `Read`, `Write`, `Send`); `Sound.PlayFile` and
  `StartFile`;
  `Threads.Start` and `StartWith`; `OS.Spawn` and `OS.Run`. Not the answers that mean
  nothing's there yet and aren't failures (`Tcp.Accept`'s -1, `Udp.Receive`'s false), and
  not `Udp.SendTo`, whose false most callers have no use for (17 of them drop it, and would
  each be warned), nor `Sound.StartSong` and `PlaySong` for the same reason (said at first:
  `samples/desktop.rootfs/paddles.phi` got five warnings for its blips, and a game with no
  sound card should just be quiet). Tests `throws_answers_program`, `throws_answers_errors`,
  `throws_answers_library_program` (a compiled library's interface carries it) and
  `kernel32_throws_files` (a kernel and a program on its disk).
- What it changed that was there: a guard already around a call that now says which answers
  fail catches the answer as well as the throw it was written for. The library had two, both
  around `OS.FileSize` (which throws for a file of 2 GB or more and answers -1 for none):
  `Dialogs.Exists` took every file that isn't there to be there, and the full test run said
  so (`dialogs_program`). They ask `err.kind is ErrorKind.ANSWER` now. A program's own guards
  around the file calls change the same way: the release's notes say it.
  `throws_network_program` catches a taken port, a refused connection and a read from no
  connection.
- *Left:* the rest of the library saying theirs (`Web`, `Secure`, pictures, the savelog and
  streams); the caught error saying why where a module knows (`Sound.error` has it, and the
  error's text is only `Sound.PlayFile answered false`); an answer kept in a variable nothing reads
  (`bln made: (Fat.MakeFolder: 'SYS');`) says nothing, as there are no warnings for unread
  variables; a system call a kernel declares itself (`sys.Name: 200;`) can't say which of
  its answers fail yet.

**Moving development to a Mac (2026-11-17 the plan; done 2026-11-18, and a native macOS
target with it, merged into `main` at 7ff7c04).** [MacPlan.md](MacPlan.md):
what a Mac runs as the code is (the compiler, and the 618 of 830 test runs that are QEMU's),
what it can't (the 212 that are Linux programs, so all 64-bit code, the fuzzers, the code
library's tests), and the four stages that get there: the tools; a Linux machine on the Mac
with `qemu-user`, and `HostRunner.cs` taught to use it as it uses WSL; PHI OS's scripts;
real x86 from GitHub's machines on each push.

**The speed bar met (2026-11-15).** `phi compare --runs 5`, saved as `bench/RESULTS.md`:
64-bit PHI over C# 0.98 together (1.53 two days before), the most `lists` at 1.26 and
`collatz` at 1.12, `strings` 0.85, `sort` 0.75; over gcc -O2 1.34 together. Every test
passes through the form and with `PHI_IR=0`, `phi fuzz` is clean both ways, and building
takes no longer (`web_program` 4.5 s to 4.3, `dialogs_program` 1.27 to 0.92: less
assembly). PHI's 32-bit code is about gcc -O0's, as it was.
- Where code lands moves a tight loop's time a lot on this CPU (Core Ultra 9 185H):
  `interp` was 0.53 s on 2026-11-14 and is 0.645 now, with `Run`'s code the same but 4
  bytes further on. Moved by hand so its `when`'s cases start on a 64-byte line it's 0.53
  again, on a 32-byte one 0.60, a 16-byte one 0.65. No simple rule brings it back
  (aligning each case to 16 made it 0.72; the method or the loop's head to 64, nothing), so
  none is in: a rule fitted to one loop on one CPU isn't one. A benchmark's time can move
  by about a fifth with code it doesn't run.

**Atomics and struct layout: the plan (2026-11-15, with the user).** An `atomic` step is a
locked instruction, and one on a word that crosses a 64-byte cache line is a split lock:
Linux traps it and makes the program wait (tens of milliseconds a time; a kernel set to
`split_lock_detect=fatal` kills it), and on PHI OS it holds every core's memory bus while it
runs. The runtime's own lock words are aligned now (cb6ffb5). Tried with programs, three
places can still give `atomic` a word that isn't aligned:
- **A struct's field.** Structs are packed, so in `struct.Counter { u8 kind; int hits; }`
  `atomic c.hits++;` is `lock add dword [c + 1]`, with no message.
- **A method's own variable.** The frame is laid out four bytes at a time, so a pointer can
  be at `[rbp - 12]`: `atomic p is q;` is `xchg qword [rbp - 12]`, aligned to 4, not 8.
- **An object of a struct that has an interface.** Its type table's word is just before it,
  so the object starts four bytes into an 8-byte word: `(addr b) % 8` is 4, and its first
  8-byte field, used with `atomic`, is never aligned, whatever the struct's layout.

The user's principle for the answer: a struct's shape (its fields' places, and any padding)
comes from its declaration alone, by a rule that's written down, so every party that
builds or reads it (the compiler, a compiled library, the debugger, a program reading data
back) works out the same shape. No variable the compiler or the editor adds to the source,
and nothing elsewhere in the program (an `atomic` line) changes it.

*Before the release (the freeze allows it: nothing new to write).*
1. **A method's variables:** each on a multiple of its own size in the frame (an 8-byte
   one on 8), in the generator's `LayOutFrame`. It costs a few bytes of stack.
2. **Objects:** an object starts on 8 in 64-bit code (4 in 32-bit). For a struct with a
   type table, the block is allocated 4 bytes bigger and the object put 8 bytes in, with
   the table's word still just before it, so everything that reads `[object - 4]` stays as
   it is; only making and freeing such objects change (and the heap's `HEADER` keeps the
   block itself on 8).
3. **An error for a field that isn't aligned:** `atomic` on a field whose place in its
   struct isn't a multiple of its size, or on an element of an array of structs whose size
   isn't (so not every element's field is), is an error that says how to fix it:
   `atomic needs 'hits' on a multiple of 4 bytes, and Counter has it at 1 (put it first,
   or make Counter foreign for C's layout)`. What a pointer points at (`p:i` of numbers)
   isn't known when it's built and isn't checked: memory from `new` is aligned.
4. **The reference** says it, in the atomic section, beside the memory model's paragraph on
   aligned fields.
5. **Tests:** `atomic_alignment_errors` (each case the error is for, and one each it isn't);
   `atomic_alignment_program` (the address of each kind of place `atomic` can be used on,
   checked as the program runs to be a multiple of its size: class variables, a method's
   variables of each size, fields of objects with and without a type table, elements).

*After the freeze (what a struct means changes).*
1. **Aligned by default, by C's rule:** each field on a multiple of its alignment, padding
   before it if it needs some, and the struct's size rounded up to its largest alignment so
   each element of an array is aligned too. Alignment: a number, `bln`, `chr`, pointer,
   object or method value its own size; a `str` in place 1; a `str` that grows, a view
   (`int list[]`) or an array that grows, a pointer's; an array its element's; a struct its
   own. The binder already does this for `foreign` structs (`Binder.cs`, around
   `ForeignAlignment`), for C's kinds only.
2. **A word for a struct that must stay byte for byte as written**, for formats set outside
   PHI: `FatBootSector` (FAT puts a `u16` at offset 11), the FAT directory entry, any
   network header or hardware table written as a struct. The word is the user's to choose
   (one word, one meaning). `foreign` stays: C's layout, and only what C holds. The error
   of step 3 above stays, for these.
3. **The shape known to every party:** the rule in the reference; the `.philib` format's
   version goes up (library structs change shape), and its interface keeps each struct's
   size and fields' places, which a program checks against its own working-out when it
   loads one (a difference is an error, not wrong data); `phi lsp`'s hover says a struct's
   size and each field's place, padding included; and a command to print a file's
   structs' shapes.
4. **Moving over:** the compiler lists every struct whose shape changes. Measured from the
   source (64-bit pointers): of the 222 structs in PHI, PHI-OS and the code libraries that
   aren't foreign, 169 hold only plain fields; 127 of those keep their shape and 42 change
   (mostly ones only a program uses: `CssTok`, `JsNode`, `ImgPng`, `HeapBlock`, which is
   read by name and `sizeof`); the 53 with structs or arrays in them weren't counted. The
   byte-exact ones are marked first; every library is built again; data a program wrote
   whole with an older build doesn't read back (said in that version's release notes).
5. **Measured before and after:** struct sizes and the heap the tests and benchmarks use,
   and `bench/`.

*To decide:* the word for a byte-exact struct; whether a struct with a type table taking 4
more bytes for each object is fine (it's what keeps its fields aligned).

*Decided, 2026-11-15 (the user):* all of it before the release, and no word for a
byte-exact struct. Every struct has the one rule, so every struct's bytes are known from
its declaration; a field a format puts where the rule wouldn't (only `FatBootSector`'s five
`u16`s at 11, 14, 17, 19 and 22, in PHI, PHI-OS and the code libraries) is written as bytes
(`u8 bytes_per_sector[2];`, which nothing pads) and read with a library helper, as portable
C does (its `packed` is a compiler's extension). `foreign` becomes the same as any struct.
With every field aligned, the `atomic` error of the first step isn't needed. The 4 more
bytes for an object with a type table are fine. A layout isn't a keyword, an operator, a
statement or a type, so the freeze allows it; before 0.1.0 is when it costs least, with no
one's data or compiled library made by an older layout yet.

*How it's done (2026-11-15; the principles above unchanged).* What can go wrong is what the
compiler can't see: code that knows a struct's offsets without asking it (assembly that
reads a PHI struct at a number, the kernel's hand-over, PHI-OS's own `.asm`) keeps the old
ones and reads the wrong field, silently. So the layout moves under measurement:
1. **The rule, with a switch for the old one** (`PHI_LAYOUT=packed`, as `PHI_IR=0` is for
   the intermediate form), for the move only: the tests and `phi fuzz` run both ways, and
   any output that differs is something that knew the old offsets. The switch goes when the
   move is done; one rule is what's released.
2. **The audit:** the compiler lists every struct whose shape changes, exactly (the count
   from the source, 42 of 169, left out the 53 with structs or arrays in them), and every
   assembly file and kernel structure that uses an offset by number is checked against it.
   `HeapBlock` (by name and `sizeof`) and `BootInfo` (32-bit only, already aligned) are
   known to be fine.
3. **`FatBootSector`'s** odd-offset `u16`s as bytes, and the library's helper that reads
   them (a `u16` and `u32` from any address, little-endian; `audio/wav.phi`'s own `Read16`
   moves to it).
4. **A method's variables** on multiples of their size, and **objects with a type table**
   starting on 8.
5. **The `.philib` format's version up, and each library's struct shapes kept in it,**
   checked by the program that loads it: a difference is an error naming the struct, not
   wrong data. (This can't wait for after the release; the hover and a command to print
   shapes can.)
6. **The reference's** layout section, `foreign` as the same as any struct, the memory
   model's paragraph on aligned fields, and the release notes. **Tests:** each kind of
   field's place and each struct's size in 32 and 64 bits, and the address of every kind
   of place `atomic` can be used on checked as the program runs.
7. **Everything built again:** the code libraries, PHI-OS and its test, the tests and fuzzing
   both ways, `bench/` (struct sizes and the heap the tests and benchmarks use, before and
   after).
8. **The switch removed.**

Still not checked, and said in the reference: `atomic` through a pointer to memory a
program laid out itself (memory from `new` is aligned).

*Done, 2026-11-15:*
- The rule in the binder (`Binder.Layout`'s `Place`, `PhiType.Alignment`): every struct,
  `foreign` or not, and an `atmost` array's count on a multiple of 4. `PHI_LAYOUT=packed`
  gives the old layout while the move goes on.
- What knew the old places, found by running the tests under the rule: the runtime's
  `Error` (its size 713 to 716, which the compiler's own check caught: "the Error struct is
  716 bytes, and the runtime's is 713"; `ErrorSize` now follows the rule), and
  `FatBootSector`, which every PHI OS test that reads its disk failed on. Only three of its
  `u16`s are at odd offsets (11, 17, 19; the ones at 14 and 22 are where the rule puts them),
  and they're bytes now, read with `data.bytes` (new: `Bytes.U16`, `Bytes.U32`), which
  `audio/wav.phi`'s own readers moved to. No assembly in PHI, PHI-OS or the code libraries
  reads a struct's field by number but `Error`'s (`throw.asm`). The other tests that failed
  printed sizes the rule changes, each checked against its struct.
- A method's variables on multiples of their size (up to 8 in 64-bit code), and an object
  with a type table starting on 8 there (`ObjectHeader`: 8 bytes before it, the table's word
  last, so `[object - 4]` is still the table).
- `CompiledLibrary.AbiVersion` 1.2, with `LibraryLayoutTests`' saved layouts. Not done, and
  not needed: a record of each struct's shape in a `.philib`. A library built by an older
  rule has an older version and is refused when it's loaded, and the test fails if a layout
  moves without the version, so the two already agree on every shape.
- Tests `struct_layout_program` (sizes, and 21 places atomic can use, each checked to be
  aligned as it runs: all 21 with the rule, 7 with the old layout; and `data.bytes`).
- The reference: how a struct is laid out, `foreign`, the atomic section and the memory
  model's paragraph; `data.bytes` in the library table; the release notes.
- Checked: 771 tests on every system, the 64-bit ones with `PHI_IR=0` too, 750 `phi fuzz`
  programs both ways, 620 unit tests; the code libraries built again (all 7 of their test
  runs) and PHI-OS's test.
- Measured, 64-bit, the old layout against the rule, best of three: every benchmark the same
  but `lists`, 0.20 s to 0.21 and 4.5 MB to 5.3: its node, a `u32` and a pointer, is 16
  bytes now (12 packed), as gcc's own version of it is. The rest the same to 0.01 s and
  within 12 KB.
- `PHI_LAYOUT=packed` removed: one rule is what's released.

From the assessment written after building weblib (November 2026), done: an uncaught CPU error
always prints, with its line; the stack running out is an error (`ErrorKind.STACK`), caught on
any thread of a program; f64 math is exact to
the f64 on every system (the x87 set to double precision); `[Make: : ptr<Node>]`, with a
pointer cut to 32 bits now an error; `(F: x).field` and `(F: x):0`; `not` on an object's method;
an operator can start a line inside parentheses; `(p as u8[n])`, a checked array from a pointer;
a `.philib` keeps files by their path; `X509.MAX_ROOTS` is 4,096 in a table that grows; and
`tests/c_programmers.phi` holds that page to what PHI does; and text that doesn't fit in a `str`
is an error (`ErrorKind.TEXT`), with `Cut.Into` for when losing the rest is meant (the user's
choice, 2026-11-06; a literal is an error when it's built, and `ask` and a `throw`'s own text
still cut). Still to do, each for something:

- **`phi fuzz` and optimising, to add to the list above:** a jump table for a dense `when`
  (interpreters and parsers; weblib nested `when`s by hand); SSE2 for floating point; register
  allocation; making `NASMENV=-O1` the default for development builds. A string test weblib ran
  took 92 s with the program heap and 1 s with its own slab allocator: the heap has had size
  lists since S2, so `FindFree` walks only one list, but that's the case to look at (blocks of
  nearly one size). The same sieve took 642 ms in PHI and 353 ms in C#.
- **Method values that carry data: no language change (the user's choice, 2026-11-06, from
  examples: it reads best).** A callback with data of its own is an interface, which is checked and
  already there; `Threads.StartWith` gives a thread a pointer to its data, which an int couldn't
  carry in 64-bit code. No closures: they'd allocate where nothing says so.
- **Left to the developer, by the user's choice (2026-11-06):** watching a kernel's own stack
  (`tests/kernel32_stack_check.phi`) and a checked heap (`samples/own_heap`). The language has
  what they take, and adds nothing to every call or every program for them.

H8's formatter is built: `phi fmt`, and in `phi lsp` for an editor. It changes only a file's layout,
and adds parentheses around an expression in a call with several arguments, rather than the
language taking commas, which would make two ways to write a call. The library hasn't been run
through it (about 470 lines would gain parentheses): not until the rest is working, the user's choice. `FormatterTests` compiles programs both ways
and compares the code; `PHI_FMT_ALL=1 dotnet test` does it for every test, after changing it.

Left in H8: hover, finding uses and renaming in `phi lsp` itself, DWARF for Linux, and packages. Everything in the list above called "The parts most worth doing next" is done up
to its last item, the [Later](#later) list.

**Version 1.0 (2026-11-19, the user's choice: "we are far enough along to label it as 1.0").**
- The number is 1.0.0 in `Compiler/Directory.Build.props`, and the notes are
  `docs/releases/1.0.0.md` (0.1.0 was never released: its notes became these).
- **C libraries** came between the two, which the release waited for: any C library called
  from a Windows, macOS or 64-bit Linux program (floats, 64-bit numbers, structs by value,
  callbacks on any thread, `lng`/`ulng`, `isz`/`usz`), with no linker still: a 64-bit Linux
  program that calls one names Linux's loader. Tests `tests/clib`.
- **The vendor folder** (the user's choice, after Odin's: "the full set of useful tools to be
  shipped with it and for them to be fully functional"): raylib, SDL3, Vulkan, SQLite, Lua,
  zlib, stb, miniaudio and C's own library, each whole from `use vendor.NAME;`. The modules are
  written from the libraries' headers (`vendor/bindgen.py`), the libraries fetched or built
  from their makers' source (`vendor/fetch.py`), and neither script is in a release. For it,
  the language took a struct-giving C call as a value, `struct.A is B;`, and a negative
  number as an address whole. A struct value written in place was left out (the user's
  choice: a helper method is the way, and values written into calls are poor code anyway).
- **Another pass of the optimiser** (values share registers, nothing worked out or read twice
  in a row, arithmetic out of loops): 1.09 times faster than before it over the benchmarks on the
  user's Windows PC, with each step behind `PHI_OPT_OFF`.
- **A release is three zips** (`release/pack.py`: Windows x64, Linux x64, macOS on Apple
  Silicon), each `phi` as one file that needs no .NET, the vendor folder, the documents as
  HTML, the library's source and the samples. A program's build folder holds the program and
  its libraries, with the assembler's files in `obj`.
- Checked on three computers before it: the user's Windows PC and Linux PC, and the Mac
  the work is done on (`docs/releases/1.0.0.md`, "How it was checked").

## References

- OSDev Wiki: https://wiki.osdev.org (Bare Bones, GDT, IDT, 8259 PIC, PS/2, ATA PIO, Paging)
- *Writing a Simple Operating System from Scratch*, Nick Blundell (free PDF), for the
  16-bit → 32-bit boot process
- Intel® 64 and IA-32 Architectures Software Developer's Manual, Volume 3 (system programming)
- *Crafting Interpreters*, Robert Nystrom (free online), for the lexer, parser and AST
  design in Phase 1
- xv6 (MIT), a small, readable teaching OS to compare against in Phases 5–7
