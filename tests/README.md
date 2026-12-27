# PHI tests

There are two kinds of tests.

**Programs that run in QEMU** (this folder). Each test is a `.phi` program plus a
`.expected` file containing the serial output it must produce. `phi test` builds each
program, boots it headless in QEMU and compares the output (line endings and trailing
whitespace are ignored). `log` and `debug` both write to the COM1 serial port, which is
what the tests read.

What's here tests PHI itself: that a program is turned into the right assembly and machine code
and then does what it says, and that a wrong one gets the right error. The parts of the standard
library that aren't the language's have their tests in **`tests/stdlib/`**: the network, the web
and TLS, cryptography, sound, windows and drawing. `phi test` leaves those out; run them after a
change to that part of `lib/`. A test in either needs nothing from outside this computer: no web
site, no other project, and no program whose answers differ from one computer to another.

```
phi test                 # everything in tests/: the language and the compiler
phi test tests/stdlib    # the standard library's network, cryptography, sound and windows
phi test -f loop         # only tests whose name contains "loop"
phi test samples/x.phi   # a single file
phi test tests/stdlib -f menu --input scenarios/open-files.input   # a different input script
phi test os.phi --input a.input --contains a.contains  # ... and what its output must contain
phi test tests/stdlib -f menu --keep-output            # save NAME.actual even when it passes
```

On a mismatch (or always, with `--keep-output`) the real output is saved as `NAME.actual`. To add a test, write
`NAME.phi`, run `phi test -f NAME`, check `NAME.actual`, and rename it to `NAME.expected`.

A test of a compiled library says what to build first with a comment line, `# library:
FILE.phi` (putting `FILE.philib` next to the test) or `# library: FILE.phi FOLDER`, one for each
in the order they're needed; each is built once in a run (see `library_use_program.phi`). The
source goes in `library_src/`, away from the test, so that `use` finds the compiled file.

Each test gets 10 seconds (`--timeout <sec>` changes that), or more if it says so with a
comment line `# takes up to N seconds: why` (see `kernel32_shell.phi`). A failure says
why the run stopped: `timed out after 10s` (with the input script's line, if one was
running), or `QEMU stopped by itself` when the program never reached `exit` or its expected
output, which is usually a triple fault (`phi run --debug` logs interrupts and resets).

A test that times out also says where it was: each CPU (in QEMU) or each thread (a Linux
or Windows program), as the PHI line or library routine it was in and the calls that led
there, found on its stack (a macOS program's isn't reported yet):

```
FAIL hang_threads (linux)
     output did not match (timed out after 3s)
     where it was when it was stopped:
       thread 1: OS_Sleep (system.asm), in system call 162 (nanosleep)
           called from Threads.Wait, lib/phi/user/threads.phi:48: call OS.Sleep: 1;
           called from HangThreads (class body), hang_threads.phi:11: call Threads.Wait: t;
       thread 2: HangThreads.Waiter, hang_threads.phi:15: locked guard
           called from phi_host_thread_main (threads.asm)
```

A call is a value on the stack that is where one of the program's calls returns to, so
once in a while one a finished call left behind shows up too. On PHI OS only what is on a
CPU at that moment is seen (a program's thread that is waiting isn't), and `(in NAME)`
says which program's code it is. Each build keeps NASM's listings (`build/NAME/*.lst`),
which the addresses are looked up in.

A test that fails runs once more. One that passes then is shown in yellow and listed at the
end: the computer was busy, or the test has a race between threads worth a look.
`--no-retry` runs each test once.

Two optional files change what a test does:

- **`NAME.input`** types keys and moves the mouse, through the QEMU monitor. One command
  per line:

  | Line | Meaning |
  |---|---|
  | `expect TEXT` | wait until the output contains TEXT (up to 10 s) |
  | `expect next TEXT` | the same, but only in the output after what the last `expect` saw, so a scenario that logs in twice waits for the second login |
  | `wait MS` | pause |
  | `type TEXT` | press the keys for TEXT |
  | `pixel X Y RRGGBB` | check the color on the screen at (X, Y), in hex |
  | `screenshot NAME` | save the screen as `build/TEST/NAME.png` |
  | `mouse_to X Y` | move the mouse pointer to (X, Y) on the screen |
  | `reboot` | restart the machine on the same disk, so what the kernel saved is still there (its output carries on); with one in the script, a kernel's own `OS.Reboot` restarts it too |
  | `tls PORT HOST ROOT TEXT` | connect to the guest's TCP `PORT` with the host's own TLS 1.3 client (.NET's, Windows' SChannel on Windows), check its certificate is for `HOST` and goes back to `ROOT` (a root certificate's DER, in hex), send `TEXT` and a newline and expect them back; QEMU forwards the port from the start (see `tls_host_client`) |
  | `click X Y` | move there and click the left button |
  | `dclick X Y` | move there and double-click |
  | `drag X1 Y1 X2 Y2` | press the left button at (X1, Y1), move to (X2, Y2) and let go |
  | anything else | a QEMU monitor command, e.g. `sendkey ret`, `sendkey shift-tab`, `mouse_move 10 -5`, `mouse_button 1` (`2` is the right button, `4` the middle) |

  QEMU only moves the mouse by amounts, so the first `mouse_to`, `click`, `dclick` or `drag`
  pushes the pointer into the top left corner, where a driver stops it at (0, 0) (the
  `drivers.input` driver does); from then on the script keeps track of where it is,
  including through `mouse_move` lines. `--input FILE` runs a different script in place of
  `NAME.input`, so one kernel can be tested with several scenarios.

- **`NAME.contains`** replaces `.expected` when the output changes from build to build
  (like addresses on a panic screen): each line must appear somewhere in the output.
  `--contains FILE` checks a different file of lines instead (of `NAME.expected` too), so
  `--input` and `--contains` together run one scenario of many against the same kernel:
  `phi test phios.phi --input tests/paint.input --contains tests/paint.contains`.

- **`NAME.errors`** means the program must *fail* to compile. Each line is text that must
  appear in one of the errors, such as `4:6: error: unknown name 'missing'`.

A test made only of `phi.Name:Library` classes runs twice, as a 16-bit program and as a
32-bit kernel (`numbers (16-bit)`, `numbers (32-bit)`), against the same `.expected` file.
Most language tests are written this way, so both code generators stay in step. One too big
for a 16-bit program (a 16-bit program's classes share 32 KB) says so with a comment line,
`# runs only in 32 and 64 bits: why`, and runs as a 32-bit kernel and on the other systems
(see `crypto_rsa.phi`).

Such a test also runs as a Linux and a Windows program (`numbers (linux)`, `numbers
(windows)`), where this computer can run them (Linux under WSL on Windows), so PHI OS and
the other systems give the same output. A test is left to PHI OS when it can't be built for
them (it uses a driver, say) or has an `.input`, `.web`, `.sound`, `.machines` or `.errors`
file. One that builds but needs a PHI OS machine (it writes to the screen's memory) says
so with a comment line, `# runs only on PHI OS: why`. A test that is a `phi.Name:Program`
runs only on the other systems (see `host_program.phi`). `phi test --target linux` (or
`windows`, or `macos`) runs just those, without QEMU, in a few seconds.

On a Mac with Apple Silicon, such a test runs as a native macOS program too (`numbers
(macos)`), wherever a macOS program can be built from it: everything in one goes through the
intermediate form, and a test that uses what the form doesn't take yet is left to the other
systems, so `phi test --target macos` says how many it ran (`222 of 448 tests run as macOS
programs`). Linux programs are x86, which a Mac runs in a Linux machine: with
`PHI_LINUX_RUN=lima` (or another command that runs a program there) they're run too, and
without it they're set aside and named. Windows programs run in a Windows machine by
`PHI_WINDOWS_RUN` (a command given the program's path and its arguments, which runs it
there), with `phi test --target windows64` or `windows`. What's meant to differ on macOS goes in
`NAME.macos.expected`. Tests of what only macOS has start with `macos_` (see
`macos_outside_program.phi`: its own libraries' functions called as C calls them). Tests of C
libraries called from one module on every system that has them start with `c_`
(`c_runtime_program.phi`, `c_sqlite_program.phi`: libraries the systems come with; a Linux
machine needs `libsqlite3.so.0`, which most have); they run as Windows, macOS and 64-bit
Linux programs. `tests/clib/` has more, of libraries that have to be built or fetched first, and `tests/vendor/` one for each library of the [vendor folder](../vendor/README.md) (`python3 vendor/fetch.py` once, then `phi test tests/vendor --target macos`, or another system): the library called from `use vendor.NAME;` alone, and every struct's size beside C's. A test whose
library isn't on the computer is set aside and named (`SKIP`), not failed.

A test of `phi` itself says so with a comment line, `# runs phi: why`. It's given the `phi` whose tests these are, as
the setting `PHI_TESTED`, and the folder it's in, as `PHI_TESTS`, and it runs only as a program of the computer's own.
`phi_itself_program.phi` is the one there is: it puts every case in `phi_itself/` to it. `messages.cases` has programs with
the messages `phi check` must have for each, `builds.cases` programs with what the assembly `phi build` writes for
each must have in it, or what it must say, `layout.cases` files with how `phi fmt` lays them out, and `server.cases`
conversations with `phi lsp`; it also checks that `phi fuzz` makes the same programs from a seed on every system. A new
message, or a mistake fixed in one, is a case there: each file says at its top how one is written.

A test with `NAME.cdb` is about a `--debug` build's `.pdb`: it runs in Microsoft's debugger, as
a 32-bit and a 64-bit Windows program, where `cdb` is installed. `NAME.cdb` is the commands, and
`NAME.expected` what `cdb` should say from its first `.echo ---- ` on, without the addresses and
registers that change from run to run (see `debugger.phi`). `phi test --debug-builds` builds
every Windows program test as `--debug` does, since such a build compiles differently, and
should still do the same.

They run as 64-bit Linux and Windows programs too (`numbers (linux64)`, `numbers
(windows64)`; `--target linux64`, `--target windows64`), where the generator can build
them: until 64-bit code can do everything (S10 in Plan.md), a test that uses what it can't
yet is left to the other systems. What's meant to differ in 64-bit code, such as `sizeof`
of a pointer, goes in `NAME.linux64.expected` and `NAME.windows64.expected` (any mode can
have one: `NAME.MODE.expected` is used before `NAME.expected`).

A folder `NAME.rootfs/` becomes the FAT16 disk of a 32-bit test (see
`kernel32_files.rootfs/`); `.phi` files in it are compiled into `.BIN` user programs (see
`kernel32_processes.rootfs/`). `NAME.rootfs` can also be a file holding the path of a folder to
use, which is how `kernel32_shell` runs the real userland in `samples/os.rootfs/`.

A folder `NAME.web/` is served over HTTP and HTTPS while a test runs, by a small server in
`phi test` (responses have no date, so the output is the same every time). The program gets
the addresses as `TestWeb.url` (`'http://10.0.2.2:PORT'`) and `TestWeb.secure_url`
(`'https://10.0.2.2:PORT'`, TLS 1.3 with a self-signed certificate): QEMU's user network
reaches the host's `127.0.0.1` through the gateway, 10.0.2.2. See `net_http.web/`.
`phi serve folder [--https]` runs the same server by hand.

A file `NAME.machines` puts the test on a network with other kernels, which boot at the
same time. Each line names a `.phi` file next to the test and how many copies of it run:

```
# net_udp.machines: four clients for the server in net_udp.phi
net_udp_client.phi 4
```

The machines are connected by a hub in `phi test` instead of QEMU's user network, so there's
no DHCP server and no internet. Each machine gets a class `Machine` telling it who it is:
`Machine.number` (1 for the test, then 2, 3, ... in the order listed), `Machine.count`
(how many), `Machine.address` (`10.0.3.N`, for `Net.Start: Machine.address`) and
`Machine.first` (machine 1's address). Each machine is checked like a test of its own,
against its own file's `.expected` or `.contains`, with its own `.input` script if it has
one (copies of one file share them); a mismatch is saved as `NAME.actual` for the test and
`FILE.N.actual` for machine N. A file listed in a `.machines` file isn't run as a test of
its own. See `net_udp.phi`, and `samples/mmo/` for one with input scripts and a restart.
`phi run` boots the same machines, each in a window (see the README). A line `lose 1 in 40`
in the `.machines` file makes the hub lose every 40th frame, so a test sees what happens
when frames go missing (see `net_tcp.machines`). Like some clouds' networks, a line `mtu
1400` makes it drop every frame whose IP packet is bigger than that, and a line `dhcp` makes
it answer DHCP itself, giving machine N 10.0.3.N (its `Machine.address`) and the MTU, so
the machines can `Net.Start` by DHCP (see `net_mtu.machines`). The machines are joined
by a switch that learns where each Ethernet address is, so a frame goes only to its
destination (or to everyone, for a broadcast). Every network test runs twice, once with
each network card (`net_tcp (rtl8139)`, `net_tcp (virtio)`), unless its `.machines` file
has a line `card virtio` (or `card rtl8139`) or `phi test` is given `--nic`.

In the same way, a kernel test that uses the disk itself (`use fs.fat16`, `drivers.disk` or
`drivers.block`) runs once on each kind of disk: `kernel32_files (ide)`, `(virtio)` and
`(nvme)`, against the same `.expected` file, unless `phi test` is given `--disk`, which
gives every test that disk (see `disk_block.phi`).

A sample is a test too when it has a `.expected`, `.contains` or `.machines` file: plain
`phi test` runs those after `tests/`, named by their folder (`mmo/server`, so `-f mmo`
picks it).

A file `NAME.sound` checks what the sound card played. Every machine has an AC'97 card;
with `NAME.sound`, QEMU records its output to `build/NAME/NAME.wav` (otherwise the sound
goes nowhere), and once the output matches, the recording is checked line by line:

| Line | Meaning |
|---|---|
| `sound at least SECONDS` | at least this much of it wasn't silent (`sound at most` too) |
| `tones HZ HZ ...` | the steady pitches heard, in order, each within 3% (a pitch heard again straight after itself counts once) |

The program should end with `exit`, so QEMU finishes the recording; see `sound_tones.phi`.

`tests/support/` (and `tests/stdlib/support/`) holds files that tests load with `use`; they aren't
tests themselves.

## Tests run together

All testing is combined suites (2026-11-30): `phi test` on a folder builds the tests that can
share a program as one for each system (a kernel for QEMU, a program for each of Linux,
Windows and macOS), 40 at most in each, where every test was a build and a start of its own.
What each prints is found between two lines the suite prints around it, and compared with its
own `.expected`, as when it runs alone. No file in this folder changes for it.

**Nothing is taken on trust from running together.** A test passes that way, or it runs alone
straight afterwards exactly as before, and what's reported for it is that run. So a test that
only fails in company (something left behind by the one before, a name the suite couldn't
keep apart) passes or fails on its own account. The first line of a run says how many passed
together, and the last where the time went:

```
together: 342 of 1141 runs passed as 11 programs and kernels; the other 799 run alone below
...
1150/1150 passed
1016 s: 42 s finding which systems each test builds for, 54 s for 342 runs together, 919 s for 808 alone; the longest: web_program (linux) 36.5 s, ...
```

**How a test becomes one of many** (`Compiler/Phi.Cli/TestRunner.Together.cs`): it's copied
under its own file name into `build/together/`, and the suite `use`s the copies in turn. A
class's own statements run when the program starts, in the order the files are used, so the
tests run one after another with a file between each pair that prints the two lines. In its
copy a `Kernel` or `Program` class is a `Library`, the `exit 0;` that ends a program's code
is blanked, and a struct, enum or class another test of the suite also has (`struct.Point`
is in 42 of these files) is renamed in both, wherever that file names it. No line moves, so
an error's line number is the test's own. Tests that catch errors, and ones with a `volatile`,
are kept among themselves: a program with either is built another way all through.

**What stays a test of its own:** one with files beside it (`.errors`, `.input`, `.rootfs`,
`.contains`, `.machines`, `.web`, `.sound`, `.bench`, `.build`); one that says how it must be
run (`# runs only on ...`, `# takes up to ...`, `# needs ...`, `# library:`, or `# runs alone:
why`, for one that prints what other tests change, as `crypto_roots` counts the roots in a
store the other certificate tests add to); a 16-bit
program; one that uses a file beside it, assembly, a system call or a C library; one whose
output is an error nothing caught; and one that touches what the others would see or that
ends the program: the heap's counts (`Heap.used_blocks`, in about 50), the system's calls
(`OS.`), threads, ports, `free`, an `exit` that isn't its last line. About 190 of the 489
join; the rest are the ones that test exactly those things.

`phi test --apart` builds and runs every test alone. `PHI_TEST_WHY=1` says, on standard
error, why a suite didn't build as it was (it's then tried as two halves, down to the test
that can't share), and which tests printed something else in a suite or stopped it; what
each suite printed is kept in its folder (`build/together/NAME/printed.txt`).

A new test that can share a program should: no `exit` but a program's last `exit 0;`,
nothing of the heap's counts or the system's in what it prints, and nothing left running.

## Benchmarks

A test named `bench_NAME.phi` is a benchmark. It times pieces of code with `test.bench`
and writes a `bench WHAT COUNT` line to COM1 for each:

```phi
use test.bench;

call Bench.Start;
call Sha256.Hash: addr data 4096 addr digest;
call Bench.Stop: 'sha256 4 KB';      # bench sha256 4 KB 984895
```

A plain `phi test` runs it like any other test, leaving the `bench` lines out when it
compares the output with `NAME.expected`. So a benchmark should also print what it worked
out (a hash, a checksum of pixels), which shows a change that makes it faster by breaking it.

`phi test --bench` runs only the benchmarks, under QEMU's `-icount`. There the timestamp
counter goes up with the instructions the CPU runs, so a count is the same on every run and
every computer. Each count is compared with the one saved in `NAME.bench`:

```
phi test --bench                      # every benchmark, against its saved counts
phi test tests/stdlib --bench         # the standard library's: cryptography, messages, sound, drawing
phi test --bench --save-bench         # keep the latest counts as the new baseline
phi test --bench --tolerance 5        # allow 5% (the default is 2%)
```

A count more than the tolerance above its baseline fails the test (`SLOWER`), and so does
one that's no longer written. A count well below says `faster`, and `--save-bench` keeps
it. The first run of a new benchmark saves its counts. Commit the `.bench` files: they're
the baseline everyone compares with.

The benchmarks cover the kinds of data a game server handles (world state, network
messages, text, player records, NPC logic, memory and cryptography); the table under
Scenario 1 in [Plan.md](../Plan.md#scenario-1-an-operating-system-that-is-an-mmorpg-server)
says what each measures and what it costs.

A count is instructions, not time. It doesn't see what makes real hardware slower or faster
(caches, memory speed), and time spent waiting is skipped, but it's exact, which is what
noticing a change needs.

## Profiling

`phi profile file.phi` boots a kernel (or a 16-bit program) in QEMU and reads the CPU's
registers through QEMU's monitor about a thousand times a second. When it ends, it lists
the PHI lines, methods and library routines where the samples landed:

```
phi profile samples/web.phi                         # with a window, until you close it
phi profile samples/web.phi --input fetch.input     # headless, until the script ends
phi profile tests/stdlib/bench_crypto.phi --seconds 20     # headless, for 20 s (or until it exits)
```

The report is also saved as `build/NAME/profile.txt`. Samples taken while the CPU waited
in `hlt` are counted separately, and a kernel waiting for a key shows time in the interrupt
handler and the keyboard routine. Time in user programs is shown as a total, without a
breakdown yet. The program runs more slowly while it's sampled (by about a third), but
each line's share of the time comes out about the same.

**A Linux program** is profiled with `--target`, on Linux, and runs here as `phi run
--target` would run it, to its end:

```
phi profile game.phi --target linux64               # or linux, for a 32-bit program
phi profile bench.phi --target linux64 --top 30 -- run    # what follows -- is the program's own
```

It's built with one more module (`lib/phi/test/profile_linux64.phi`, or `profile_linux32.phi`),
which has Linux send the program a signal for every millisecond of CPU time it uses; the
handler writes where the program was to `phi-profile.samples`, which `phi profile` reads
and removes when the program ends. Nothing in the program says it's profiled, and it runs
about 5% slower. The report is the same, saved as `build/NAME.linux64.profile/profile.txt`:

```
phi profile: 11,420 samples, one for each millisecond of CPU time, in 11.5 s

Busiest lines (share of the 11,420 busy samples)
     8.2%  js/vm.phi:593                         JsVm.Run: sp:0 is bp:(ins >> 8);
     4.8%  js/vm.phi:589                         JsVm.Run: op is ins & 0xFF;
     ...
Busiest methods and routines
    49.3%  JsVm.Run  (js/vm.phi)
     9.6%  JsObjs.Find  (js/jsobject.phi)
```

Only time the program is busy is sampled: while it sleeps, or waits for a file, the
network or a key, it uses no CPU time, and the report says how much of the run that was.
A sample taken inside Linux's own code (on the way into or out of a system call) is
counted as outside the program. Every thread is sampled. Not yet on Windows.

**Compiler unit tests** (`Compiler/Phi.Compiler.Tests`) check the lexer, parser and error
messages without QEMU, and that the programs in `samples/` compile. Run them with
`dotnet test PHI.sln`.

## Load testing

`phi load` boots a server together with load-client kernels (`lib/phi/test/load.phi`, up
to 100 connections each) on one network, and checks what the server does under that many
connections:

```
phi load samples/mmo/server.phi --connections 500 --seconds 60 --root samples/mmo/certs/root.der --host lobby.mmo.phi.test
phi load samples/mmo/server.phi --connections 100 --profile --root samples/mmo/certs/root.der --host lobby.mmo.phi.test
```

Each connection logs in (`login NAME PASSWORD`, answered `welcome NAME`), says a numbered
line once a second (`say ...`, answered `said ...`) and finally `quit` (answered `bye`),
the protocol of the mmo sample's lobby (`samples/mmo/server.rootfs/lobby.phi`, a user program). With
`--root FILE --host NAME` every connection is TLS 1.3, checking the server's certificate is
for NAME and goes back to the root in FILE (DER); the lobby only takes TLS, with the
sample's certificate (`samples/mmo/certs/`). It passes when every connection's handshake
worked, it logged in and quit, and every answer came back, in order. Each machine's output
is saved in `build/NAME.load/`. The clients are PHI kernels rather than connections from
this computer because QEMU's user network on Windows keeps at most 64 connections from
outside (it waits on its sockets with `select`).

`--client FILE` boots another load-client kernel in place of the lobby's, such as the mmo
world's players:

```
phi load samples/mmo/server.phi --client samples/mmo/load_players.phi --connections 300 --seconds 60
```

It's built with the same `LoadSettings` (`connections`, `seconds`, `port`) and `Machine`
classes, and its last line is `load: NAME COUNT NAME COUNT ...`. `phi load` adds each count
up across the machines (and takes the largest of one whose name starts with `most`), and
the run passes when `problems` comes to 0. `load_players.phi` plays its share of the
players: each joins, steps four times a second, and counts the STATEs it's sent.

**The tick.** A server that writes `tick: N ticks in MS ms, L late, longest X ms, P players`
lines has its tick checked as well, whichever client is used; the mmo world writes one every
10 seconds. Leaving out the first (it has the start in it) and any before the players are
all in, no tick may be late. `phi load` also times when each report arrives here: a machine
that can't keep up can fall behind in its own time too, where its own ms wouldn't show it, so
a report that takes more than 5% longer here than it says fails the run.

```
  tick:       1,000 ticks in 50.0 s (20.0 a second) with 300 players, 0 late, longest 43 ms
  its clock:  50.0 s of the server's time took 50.0 s here
```

The tick's own work is a benchmark, `samples/mmo/bench_tick.phi`: 500 players' moves,
the creatures, the grid, and a STATE for each player, without the network, so the count is
the same on every run.

## Two ways to make a program's code: `PHI_IR=0`, `PHI_IR32=0`

A program's methods, 64-bit and 32-bit, are built through the compiler's intermediate form
(`CodeGen/Ir/`, see `PerformanceStrategy.md`) wherever it takes everything in them, and by
the code generator otherwise (kernels, 16-bit code and debug builds are the generator's).
`PHI_IR=0` leaves every method to the generator, and `PHI_IR32=0` only 32-bit programs', so
both stay tested: after a change to either, run the tests both ways, and fuzz both ways. In
32-bit code the form writes what it writes for 64-bit with each register its 32-bit one; a
change to the emitter must leave 64-bit code as it was.

A macOS program has only the form (there's no generator behind it), so its other way is
the other CPU: the same program with `--target linux64`. Right there and wrong on the Mac
is ARM's back end (`CodeGen/A64/`).

```
phi test --target linux64              # through the form where it can
PHI_IR=0 phi test --target linux64     # the generator only
phi test --target linux                # 32-bit, through the form where it can
PHI_IR32=0 phi test --target linux     # 32-bit, the generator only
PHI_IR_TRACE=1 phi build x.phi --target linux64   # which methods went through it, and why not the others
PHI_IR_SKIP=Class.Method phi run x.phi --target linux64   # one method left to the generator
PHI_IR_VERIFY=1 phi build x.phi --target macos    # says if two live values were given one register
PHI_OPT_OFF=same,hoist phi run x.phi --target linux64     # the optimiser's steps left out (docs/architecture.md lists them)
PHI_INLINE_TRACE=1 phi build x.phi --target macos # each method put in where it's called
```

## x86's code kept still: `PHI_ASM_SNAPSHOT`

A change meant for one back end shouldn't move the other. `AsmSnapshotTests` (in the
compiler's unit tests, only when asked for) builds every test and sample for every x86 system
and hashes the assembly, so a difference of one instruction anywhere shows:

```
PHI_ASM_SNAPSHOT=snap.txt PHI_ASM_SNAPSHOT_MODE=record dotnet test --filter AsmSnapshot   # before the change
PHI_ASM_SNAPSHOT=snap.txt dotnet test --filter AsmSnapshot                               # after: fails on any build that differs
```

`PHI_IR=0` and `PHI_IR32=0` are read once, so each needs a run and a file of its own. A
change that's meant to move x86's code is recorded again after it, with what changed
(which builds, and why) said in the commit.

## Every width of number: `number_widths`, `float_widths`

`tests/number_widths.phi` (and `_program`) is written by `python3 tools/widths/gen.py`:
each whole-number type from `i8` to `u64` against itself through every operator and
comparison, shifted, made every other type with `as`, and passed through a parameter, a
result, a method value, a struct's fields and an array, over the values at its edges
(0, 1, the most, the least, one from each). The numbers are in variables, so the program
does the work as it runs; a last part does the same with numbers written in place, which
the compiler works out, and prints both side by side. `tests/float_widths` does the like
for `f32` and `f64` by hand.

What they print isn't worked out by the script: it's what PHI printed, kept once six
builds agreed (macOS, 64- and 32-bit Linux, each through the optimiser and as plain code)
and a kernel in QEMU, and once every line of the whole-number one had been checked against
answers worked out apart from PHI. So a line that changes is a bug in the build it changed
in. The first run found two: a `u32` through a method value was an int, and an `f32`
variable whose address was taken was an `f64`'s 8 bytes through the optimiser.

## A Linux machine that gets a float comparison wrong (QEMU 11.0.3's `qemu-user`)

Found 2026-11-29, by `phi fuzz numbers` through Lima: 4 programs of its first 100 came out
wrong on 32- and 64-bit Linux and right on the Mac. The cause isn't PHI. The x86 emulator
in that Linux machine (Ubuntu 26.10's `qemu-user` 11.0.3) gets `sahf` wrong when the
instruction that last set the flags was an `imul`: ZF and PF keep what they were, so a
comparison of two floats read through `fnstsw ax` / `sahf` (what PHI's generator writes
for the x87: kernels, a class's own statements, any method the form doesn't take) says
"not equal" for two equal numbers when a multiply came just before it, such as an index
into an `f64` array. [tools/qemu/sahf.c](../tools/qemu/sahf.c) shows it with no PHI in it:

```
lima sh -c 'x86_64-linux-gnu-gcc -O1 -static -o /tmp/sahf tools/qemu/sahf.c && /tmp/sahf'
after add:  1
after imul: 0          # 1 on a real x86, and in QEMU 11.1.3 (the Mac's, which runs PHI OS)
```

Going one instruction at a time, that emulator gets it right:
`PHI_LINUX_RUN='lima env QEMU_ONE_INSN_PER_TB=1'` (tests take about 1.6 times as long).

The same instructions as a 32-bit kernel pass in the Mac's QEMU 11.1.3, and code that
compares floats with SSE (what the form writes for Linux and Windows programs) isn't
touched. So on such a machine: a wrong float comparison in generator-written code is the
emulator's until it's seen on a real x86, in a kernel under the Mac's QEMU, or one
instruction at a time; `phi fuzz numbers` is to be trusted there only that way; and `phi fuzz code` and `phi
fuzz objects`, which have no floats, are fine. `lima qemu-x86_64 --version` says which
QEMU a machine has.

## Random programs: `phi fuzz code`

`phi fuzz code` checks the code generator with programs nobody wrote. Each is made at random
from what the optimizer works on (ints and u32s in class variables, parameters and variables,
arrays by index and through pointers, math and division by every kind of constant, ifs, whens,
loops in loops, calls, methods as values (each method held in a `method<...>` variable and
called through it, two that take the same in a table a number picks from, and a pointer to
an array's element given back through one, read and written), names used again (a variable
declared in a block, `int ta: ...`, and the same name declared in another block that can't
see the first, each a variable of its own; a method's result reading the one at its own
level; a loop's counter declared again by a later loop, which shares it), and structs that take types:
a `Box<Item>` with fields, an array and
methods, used as `Box<int>` and `Box<u32>`; and, since 2026-12-25, an array of rows, variables
of 8 bits, one changed through its address in the middle of an expression, one copied into
another as it is, loops simple enough to be done several elements at a time, and elements
worked out of others that may be the same ones), and the fuzzer works out what it prints as it writes it, with 32-bit
math that wraps as PHI's does. It then builds the program for each system this computer runs
(32- and 64-bit Linux; macOS on a Mac) and compares. A difference is a bug in the compiler, or in the
fuzzer's idea of the language (`Compiler/Phi.Cli/CodeFuzzer.cs`).

Each program is built two ways for each system: as PHI builds it, and as the plainest code
it writes (the generator alone on x86, as `PHI_IR=0` asks for; the optimiser's steps left out
on ARM, as `PHI_OPT_OFF=all`). So one run checks the generator, the form and the optimiser,
and a program wrong only one way says which is at fault. `--one-way` builds it the first
way only, for a quicker run. On a Mac, set `PHI_LINUX_RUN` for the Linux systems too, to
`lima env QEMU_ONE_INSN_PER_TB=1` with the emulator above (the programs are then made under
`build/` in the folder it's run from, which the Linux machine can see).

```
phi fuzz code                          # 100 programs, from a seed it prints
phi fuzz code --count 3000 --seed 5000 # the same 3000 every time (about 15 a second)
phi fuzz code --target linux64         # one system only
phi fuzz code --one-way                # each program built once for a system, not twice
phi fuzz code --count 5 --keep         # keep every program, to read them
```

A program that comes out wrong is kept in `fuzz-failures/` (or `-o`'s folder) with its
`.expected`, and the report says the first line of output that differs. The programs never
do what PHI stops for (an index out of range, dividing by zero, a number that changes on its
way to another type), so they don't test those errors: the tests in this folder do.

Run it after any change to the code generator, with a `--count` of a few hundred or more:
without `--seed` each run writes new programs, and one bug in ARM's code was in a single
program of some thousands (kept as `far_slots_program.phi`). The `opt_*_program.phi` tests
are the optimisations by hand, one case of each (methods put in where they're called,
choices with no jump, a loop's class variables in registers, early returns, indexes and
masks), each shown to fail when its optimisation is broken. When adding an optimisation, break it on
purpose once and see that the fuzzer notices: if it doesn't, its programs don't reach the
new code yet, and `CodeFuzzer.Maker` needs to make some that do.

## Random programs of 64-bit and floating point numbers: `phi fuzz numbers`

The same, for what a code generator does differently for these numbers: `i64`s, `u64`s and
`f64`s in class variables, a struct's fields, arrays, parameters and results, math among them
and with ints and `u32`s, shifts, `as`, comparisons and calls, some of them kept where they
go (`call place is Method: ...;`) (`Compiler/Phi.Cli/NumberFuzzer.cs`). An `f64` is logged two ways: by its 64 bits, so every
bit of every result is compared, and as `log` writes one (`1e-4`, `2.5`, `inf`), which the
fuzzer works out by the steps `lib/*/float.asm` takes.

Its floats go to an `f64`'s edges: the largest, the smallest with all its bits, products that
pass both (so `inf` and 0 come up), and numbers where the text changes shape (10^12, 0.0001,
ones that six places round up to the next power of ten). What it still leaves out, because
PHI and C# needn't agree on them: "not a number" (its bits are one thing on x86 and another
on ARM), and numbers too small for an `f64`'s full 53 bits (the x87 rounds one twice).
Until 2026-11-29 it left out everything past 1e60 and under 1e-60 as well, and logged floats
only by their bits; so it never found that the x87 kept its own range (`float_range`) or
that `9.9999999e-5` was written `10e-5` (`float_print_carry`). With either fix undone it
now fails within its first 100 programs.

## Random programs of objects: `phi fuzz objects`

`phi fuzz objects` does the same for what PHI allocates and frees itself. Its programs are
made of what owns memory: objects, text that grows, arrays that grow (of numbers, texts,
structs in place and objects), structs that hold all of those, a struct that holds itself (a
chain and a tree), a `Line<Item>` written in the program, `data.map`'s `Map<Key Value>`, and
structs made of those. What they do is what moves ownership: `is`, `takes`, `is empty`,
comparing, `++` and `.len` on arrays, variables declared in methods, blocks and loops,
parameters that lend an object to a method, and results that hand one back. Where two names
in a statement can be the same thing, or one inside the other (`list++ list:0`,
`tree.kids:0 is tree`), they sometimes are.

And refs to those objects (`ref Leaf v13: g1 as ref;`): a method's own refs, set to objects
anywhere in what it can name (a variable, a field, an element, a map's value), set from each
other, emptied, written through, and shown. What a ref shows is the object if it's still
there, and nothing once it's been freed. The fuzzer knows which without knowing anything of
the heap: an object is there exactly while something holds it, down from the class's
variables and the variables of every method that's running (those of a block that has ended
are their method's until it ends). So whatever the copies, takes, emptyings and shortenings
before it did to the object, each ref's answer at each line is known. With the ref's question
to the heap taken out (`Live` giving the address whatever the count), the eighth program of
a run fails: `expected 'v3: -', got 'v3: LineOfLeaf( ['`.

A program is written a statement at a time, and the fuzzer does each statement itself as it
writes it, on values that are copied whole and owned once. So it knows what the program holds
at every line, never writes what PHI stops for (an empty object's fields, an index out of
range), and prints what's held every few statements, all the way down. Three checks come out
of one program:

- **What it prints**, on each system this computer runs: a copy that shares something with
  what it came from shows as soon as either changes.
- **The checking heap** (`samples/own_heap`, which comes with the compiler): the program is
  built and run a second time on it, where memory used after it's freed, or freed twice, stops
  the program at that line. The standard heap often can't tell: the old bytes are still there.
- **Nothing left behind:** the program does its work three times, and its last line is how
  many more blocks the heap has in use after the third than after the second, which is 0.

```
phi fuzz objects                          # 100 programs, from a seed it prints
phi fuzz objects --count 1000 --seed 5000 # the same 1000 every time (a few seconds each: four builds)
phi fuzz objects --seed 34 --count 1 --trace -o kept
                                          # that program again, printing every variable after every
                                          # statement: the first line that differs follows the one that went wrong
```

One thing it leaves alone, because the compiler refuses it: an object taking what it's
inside of. Another element of the same array isn't, and it writes that
(`list:0.left takes list:1;`), as it does a text among its own values (`s++ s;`,
`s is 'x' s 1 s;`) and an array copied into or from an array that one of its own elements
holds. Its indexes are all numbers; `tests/same_place_program.phi` has the ones only known
as the program runs.

Run it after any change to how objects, text or arrays are copied, freed or grown
(`Compiler/Phi.Cli/ObjectFuzzer.cs` is the fuzzer, and its idea of the language).
`tests/owned_everywhere_program.phi` is the same ground by hand, one case of each, and
`tests/append_from_itself.phi` holds what the fuzzer found on its first day.

## What others send: `phi fuzz parsers`

`phi fuzz parsers` checks PHI's own code that reads what comes from elsewhere, the code that
reads through pointers PHI never checks. Each program holds about 70 inputs, each a real one
with one to three things changed, and gives them to:

- `DnsMessage.Answer`: DNS answers, with names compressed and not, CNAMEs and addresses;
- `X509.Parse`, then `MatchesHost`, `Time`, `CheckSignature` (both ways, so a changed RSA or
  ECDSA key is used to check the real certificates) and `Chain`: crypto_x509's three certificates;
- a TLS 1.3 client and server (`net.tls13`): each handshake message where it would come
  (`Tls13.HandleMessage`, the real ones before it), and whole records (`Tls13.Received`);
- `net.web`: replies from a server on a thread, over 127.0.0.1, read into a block the size
  `Web.Read` is given: lengths, chunks, redirects, headers.

The real inputs are a handshake logged once (`Compiler/Phi.Cli/ParserSeeds.cs`) and answers
and replies made by the fuzzer. Most changes are where a parser has to check: the fuzzer finds
each format's lengths and counts (DER's, TLS's, DNS's) and sets one to 0, one less or one more
than what follows, or as large as it holds; for HTTP it changes `Content-Length` (past what a
number holds, or near the real length), chunk sizes, the status line, and adds long and
repeated headers. The rest are a byte or a bit changed, the input cut short, a piece taken
out or repeated.

Each input is put at the very end of a block of its own on the checking heap, whose next page
can't be touched: reading one byte past what a parser was given, or writing past any block,
stops the program at that line, as does anything PHI stops for (a number that doesn't fit
where it's put, an index out of range). What a parser should make of an input it hasn't seen
isn't known, so a program prints only which input it's on: the one that stopped it, or never
ended, is the one before the first line missing, and the report says that line.

**The checking heap gives freed pages back after a while** (since 2026-12-08). It used to keep
every freed block's pages untouchable for ever, each one a mapping the kernel holds. A run of
the libraries' release fuzzers on it (millions of blocks) grew macOS's kernel zone of VM objects
to 2.1 GB, and the Mac stopped answering its watchdog and restarted (the panic report:
`watchdog timeout: no checkins from watchdogd in 92 seconds`, `vm objects 2113M`); Linux would
have refused the program its 65531st mapping instead. Now it keeps the last 16384 freed blocks
(at most 256 MB) untouchable and then gives the oldest back, as AddressSanitizer's quarantine
does (`memory/checking_live.phi`, `Keep` and `GiveBack`). A use after free of a block freed
longer ago than that may no longer stop; a million blocks made and freed now hold about 16,700
mappings at once.

```
phi fuzz parsers                          # 100 programs, from a seed it prints (about 4 s each)
phi fuzz parsers --count 300 --seed 1000  # the same 300 every time
```

Run it after a change to any of those parsers. To see that its inputs reach a check, take the
check out on purpose (a copy of the file beside a kept program is used in its place) and run
the program kept with `--keep`. Not here, as they run in a kernel: net.dhcp and net.tcp's
options (`kernel32_net_options` gives them options that run past the end, with bytes after the
end that a reader going too far would take for the value), and fs.fat16 (below). On its first run it found a certificate whose date isn't digits: a
year of billions, which stopped the program as it went into an int (`crypto_x509`'s
`not a date`).

Disks are fuzzed in a kernel, by `kernel32_fat_fuzz` and `kernel32_fat32_fuzz`
(`support/fat_fuzz.phi`): a disk with files and folders, then 120 rounds that each put back
what the disk keeps (its boot sectors, the start of each table, its folders), change one to
three things there (the boot sector's numbers, the table's entries, a folder's entries: first
clusters, sizes, kinds and names) to what a disk from anywhere could say, mount it, and list,
read, write, add to, rename and delete. The rounds are the same each run; a round that never
ends or stops the kernel is the one after the last `round` line. Nothing checks reads past a
block in a kernel, so these find what stops or never ends. Their first run found a `WriteFile`
to a disk that wasn't mounted saving a table it never read, from address 0, and a second
`Mount` reading the new disk through the last one's cached table sector. To fuzz more, change
`seed` in `support/fat_fuzz.phi` or the rounds in the tests.
