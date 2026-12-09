# relay: PHI beside hand-written assembly

An evaluation of PHI's code (December 2026): one program written three times, to see where
PHI's time goes and what would make the language faster or better.

- [relay.phi](relay.phi): a game server's packet work in five parts, written as a PHI
  programmer would write it (arrays with their checks, small methods, a `str` built from
  words and numbers).
- [relay.s](relay.s): the same by hand in ARM64 assembly for macOS, using only what the
  program's own code shows (an index that can be seen to be in range isn't checked; nothing
  about the input is assumed).
- [relay.c](relay.c): the same in C, for what clang `-O2` makes of it.

All three print the same five checksums. `relay N` runs part N alone.

```
phi build relay.phi --target macos -o build/phi
clang -O2 -ffp-contract=off -o build/c/relay relay.c
clang -o build/asm/relay relay.s
python3 time.py asm c phi           # the best of 15, each build in turn
```

| Part | What it leans on |
|---|---|
| 1 pack | 100,000 messages of 12 bytes written a byte at a time, high byte first (500 times) |
| 2 unpack | reading them back, and a table CRC-32 over each (50 times) |
| 3 sessions | 10,000,000 lookups in an open-addressing table, keyed by a random u32 |
| 4 world | 2,000 entities moved, put in a grid, and each one's neighbours counted (1,000 ticks) |
| 5 text | 500,000 status lines built as a `str` from words and numbers, and hashed |

## The times

M1 Mac, milliseconds, the best of 15 runs, each build run in turn. "PHI before" is PHI 1.2's
compiler at the start of this work (8cdfc86), "PHI now" with the changes below.

| Part | assembly | clang -O2 | PHI before | PHI now |
|---|---:|---:|---:|---:|
| 1 pack | 52.3 | 88.3 | 226.5 | 226.9 |
| 2 unpack | 36.8 | 32.0 | 74.6 | 74.7 |
| 3 sessions | 114.5 | 111.8 | 191.2 | 138.9 |
| 4 world | 86.6 | 77.2 | 125.7 | 123.1 |
| 5 text | 27.8 | 27.5 | 401.4 | 86.9 |
| together | 318.0 | 336.9 | 1019.4 | 650.5 |

Each over the assembly's time (1.00 is as fast as it):

| Part | clang -O2 | PHI before | PHI now |
|---|---:|---:|---:|
| 1 pack | 1.69 | 4.33 | 4.34 |
| 2 unpack | 0.87 | 2.03 | 2.03 |
| 3 sessions | 0.98 | 1.67 | 1.21 |
| 4 world | 0.89 | 1.45 | 1.42 |
| 5 text | 0.99 | 14.43 | 3.12 |
| together | 1.06 | 3.21 | 2.05 |

PHI now is 1.57 times faster than PHI before on this program: text 4.6 times faster,
sessions 1.38 times. Hand-written assembly is no better than clang here, except where it
wrote a message with two stores instead of twelve (pack): what's left between PHI and both
is PHI's, not the machine's.

**Without bounds checks** (the hot methods' bodies in `unsafe`, measured once, not kept):
pack 226 to 120 ms, the whole program 647 to 529. Checks are about half of pack's time and
an eighth of the whole.

## What PHI's code does, part by part

Counted from `build/phi/obj/program.s` (instructions in the loop's body, each time round):

| Loop | assembly | PHI |
|---|---:|---:|
| one message written (pack) | 20 | 125, 60 of them the 12 checks |
| one byte of the CRC (unpack) | 4 | 15 |
| one neighbour looked at (world) | 13 | 38 |

1. **A bounds check is 5 instructions on ARM**, and the limit is made again for each one:
   `sxtw`, `movz`, `movk` (1,200,000 doesn't fit an instruction), `cmp`, `b.hs`. Twelve stores
   at `pos` to `pos + 11` are twelve checks where one of `pos + 11` would do.
2. **What doesn't change in a loop is worked out each time round.** An array's address
   (`adrp`, `add`) is made again after each method written out in place, the CRC loop's
   limit `pos + count` is added each time, and `world:i.x` is read (and `i` checked) for
   every neighbour of `i`.
3. **A byte stored is narrowed first** (`uxtb` before `strb`, and `and #0xff; uxtb`), which
   `strb` does by itself.
4. **A method's arguments go through memory** (`Crc`'s are stored by the caller and loaded
   back), and one with a loop isn't written out where it's called.
5. **A class's variable is kept in memory**, read and written for each statement (`seed`,
   three times in `Random`).

## Changed in this work

Each with all tests on every system: 1181/1183 on PHI OS, macOS and Linux (the two known
`vec_lanes` failures on 32-bit Linux), 245/247 and 243/247 on 64- and 32-bit Windows (the VM's
known ones: no desktop or sound, x87's last digits); PHI OS's tests, its libraries' 16 test runs,
PHI OS and both browsers built; the unit tests (684/684); and the fuzzers (200 code and 200
number programs on macOS, 0 wrong). relay prints the same on macOS and 32- and 64-bit Linux.

| Change | Where | What it did here |
|---|---|---|
| `s.len` of a method's own `str` reads the length the method keeps, measured only when it isn't known; reading `s:i` and `s.len` no longer stops a `str` keeping it | IrBuilder.Text, RememberedLengths | text 4.6 times faster: `while int k: 0; k < line.len; k++;` measured the whole line each time round |
| ARM divides by a constant with a shift or a multiply, as x86 does; 32-bit x86's new path does too (it had been left out) | A64Generator.Emit, X86Generator.Ir | `% 1000`, `% 60`, `/ 64`: no `sdiv` |
| A division by a value that's only ever one number (a method's parameter, once it's written out in place) is a division by that number | IrOptimiser.ConstDivisors | `Random: 1500` divides by 1500 with a multiply, with no test for 0 |
| A class's variable just written is that value when it's read again in the same block | IrOptimiser.Same | `Random` reads `seed` once, not four times (sessions 1.38 times faster with the two above) |
| An int and a u32 compared in an `if` in 32-bit code: the int's sign, then one 32-bit compare, not two 64-bit numbers | X86Generator, IrBuilder | QEMU's count for "find the session for 10000 packets" 6.0% lower, back where 1.1 had it |

Two things the language did wrong, found on the way and fixed:

- **An i8 or an i16 with a u32 was still worked out as a u32** (PHI 1.1's rule), so
  `i8 x: -1;` and `u32 y: 4294967295;` were equal. PHI 1.2's rule covered `int` only. Now any
  signed number with a u32 follows it, as `sbyte` and `uint` do in C#. One test had relied on
  it (`heap_lists`: a u32 total plus an i16 now says `as u32`).
- **`total++ v + x;` with an i64 on the right said "the right side is an int, and this is an
  i64"**: now "'total' is a u32, and this is an i64 ... write `as u32`", as a declaration says.

## Found, not changed: yours to decide

Ranked by what they'd give, measured or counted here. The first four were left out of the
optimiser on purpose in November, so they're listed, not done.

1. **Bounds checks proved away.** Half of pack's time. The binder now knows ranges
   (`ValueRange`, built for 1.2's number rule): `keys:slot` with `slot` from `x >> 20` or
   `(slot + 1) & 4095` can't be out of range, nor can `heads:c` in `while int c: 0; c < 4096;`.
   32-bit code already drops a counted loop's checks; the new path (ARM, x64) doesn't. Where a
   check is still needed, adjacent ones (`pos` to `pos + 11`) could be one check of the last.
   The cost: a proof that's wrong once is a write past an array with nothing to say so.
2. **What a loop reads that it doesn't write, read once before it** (`world:i.x` in `Near`).
   Left out because a loop waiting on another thread's variable would never see it change. A
   read that the loop's test doesn't depend on (`world:i.x` isn't in `while j >= 0`) can't
   keep a loop waiting, so that's where it could start.
3. **Arguments in registers** (`Crc`). Left out because `.philib` files and assembly blocks
   expect them in memory; it would be a change of calling convention for PHI's own methods.
4. **A method with a small loop written out where it's called** (`Crc` is 12 bytes a call).
   The cost is a bigger program, which in November's measuring wasn't faster in 64-bit code.
5. **The three stores of `seed` in `Random` as one.** The first two can only be seen by another
   thread reading `seed` at that moment, which would be a race in the program anyway.
6. **Smaller things in the code generator**, none a change of rule, not done in this round: a
   byte stored without narrowing it first; a limit that doesn't fit an instruction kept in a
   register for the loop; `y * 64` as a shift; `world:j` as `j * 24` with an `add` and a
   shift, not `mul`.
7. **32-bit code runs none of the optimiser's steps** (its three registers), so the read of
   `seed` used again (above) is 64-bit and ARM only.

And in the language:

- **`x++ v`, `x-- v`, `x** v`, `x// v` and `x%% v` skipped 1.2's number rule** (the right side
  was made an int and the two worked out as 1.1 did: with `u32 x: 10;` and `int d: -2;`,
  `x// d;` left 0). Done after this evaluation, at the user's go-ahead: all five follow C#, so
  where the sum is an `i64` that may not fit back, it's an error saying what to write. It
  changed 39 lines in PHI (37 an `as` on a count already checked, such as `done++ taken as u32;`
  after `if taken < 0 return -1;`, and the synth's two envelope steps made `int`s) and 2 in
  netlib's TLS; none in PHI OS's own code. No line used `//` or `%%` with mixed signs.
- **Ranges that follow an `if`.** Nearly every one of those lines came just after a test that
  rules out the bad value (`if taken < 0 return -1;`, `if got > 0`). A compiler that knows a
  variable's range inside an `if` on it, and after a guard that leaves (as Kotlin and
  TypeScript narrow a type), would have needed none of them, and would make the rest of 1.2's
  rule quieter in the same places.
- **A CRC-32 in the library on the CPU's own instruction.** ARM's `crc32b/w/x` compute this
  exact CRC (IEEE, `0xEDB88320`): 12 bytes in 2 instructions, not 48. x86's `crc32` is the
  other polynomial (Castagnoli), so x86 keeps the table.
- **`str line: 'tick ' t ': ' ...;` is an array of 9 strs** unless the values are in
  parentheses. The error says exactly that and how to write it, so it cost a minute; it's
  the one thing in writing relay.phi that surprised.

## Bounds checks made cheaper (2026-12-08)

Plan step 5, done after the parser fuzzer: checks made cheaper, never left out. On ARM a check
against a length `cmp` can't take as it is (more than 4095, and not a multiple of 4096 below
16 MB: most arrays) now reads the length from a register, given it once at the method's start
(`IrOptimiser.Limits`, after inlining, so `Put32`'s four checks written into `Fill`'s loop
share it): `sxtw`, `cmp`, `b.hs`, where it was `sxtw`, `movz`, `movk`, `cmp`, `b.hs`. The
`sxtw` is the address's own. `Fill` went from 136 instructions to 117, and the same program,
the same output:

| ms | before | after |
|---|---:|---:|
| pack | 238.5 | 193.7 |
| unpack | 77.8 | 69.4 |
| sessions | 146.2 | 146.4 |
| world | 130.3 | 129.0 |
| text | 92.0 | 89.6 |
| together | 684.8 | 628.1 |

pack is 1.23 times faster, unpack 1.12 times, the whole program 1.09 times (best of 15, the two
builds alternating, with a Linux VM busy beside them).

**Not merged.** One check of `pos + 11` for the twelve stores at `pos` to `pos + 11` would
leave out eleven more, but when it fails it fails before the eleven stores before it, and with
its own line, not the one of the store that's out of range: a caught error would see the array
as it wasn't, and an uncaught one would name the wrong line. C# keeps an index error exact (the
JIT leaves a check out only where it proves it can't fail), and so does PHI. Doing it exactly
means a second copy of the code (one with the checks, taken when the one test fails), as Java's
JIT does; not done. What PHI already does exactly: a check that's the same as one just made
(the same index, the same length) isn't made again (`IrOptimiser.Same`).

Tested: `opt_limits_program` (four bytes at a time through a method put in a loop, an index
one past the end stopping at its own line after the three stores before it, five lengths in
one method so one is checked as before, the index past each in turn; the same output from the
compiler before; it fails with the length given one too big), the whole suite, and the
fuzzers.


## Where the text part's time goes (2026-12-08, 1.2's "Faster code" step 1)

relay's text part was still 3.07 times the assembly's time (85.6 ms against 27.9) after the 4.6
times of 2026-12-07. Read from `phi build relay.phi --target macos` (`obj/program.s`,
`M_Relay_Text`), the 500,000 lines of about 45 bytes each:

1. **The hash loop is 25 instructions a byte; C's is about 5.** For `hash is (hash ^ line:k) *
   16777619` inside `while int k: 0; k < line.len; k++;`, each time round:
   - the index check: `line`'s room read from the stack and masked (`ldr`, `and`), `cmp`, `b.hs`,
     and its data pointer read again (`ldr`): 6, though `k < line.len` and a str's length is never
     more than its room, so it can't fail (plan step 2: a check left out where it's proved);
   - the loop's test: `line.len` worked out again (its data pointer read, `csel` against the empty
     text, the kept length read, a branch for "not known"): 11, though nothing in the loop changes
     `line`, a variable of this method's own whose address isn't taken;
   - 16777619 made again (`movz`, `movk`): 2 (step 3's "a value kept in a register for the loop").
   Without those: `ldrb`, `eor`, `mul`, `add`, `cmp`, `b.lt`, as C.
2. **The line is built, then copied.** `str line: ('tick ' t ...)` builds the text in a
   temporary (nine `phi_grow_store` calls, each number written as it goes), then copies it into
   `line` with a tenth. The two blocks are kept from line to line (freed once, after the loop), so
   it's a copy, not an allocation, each time: 45 bytes. A declaration given a new text could take
   the temporary's block instead.
3. **The length is lost in that copy.** The temporary's length is kept as it's built, but `line`'s
   kept length is set to 0 ("not known") after the copy, so the first `line.len` measures the
   whole line (`phi_strlen`). Copying a str whose length is known could keep it.

**Measured, that was the wrong place.** With the loop's index check proved away (step 2 below),
the text part took the same time (86.3 ms against 86.7). Split in two, each in a method as relay
has it (500,000 lines): building the lines takes 60 ms, hashing their 22 million bytes 24 ms.
The hash is a chain, each byte's `eor` and `mul` waiting for the last (about 4 cycles a byte on the
M1, which C's and the assembly's 27.5 ms are too), and the M1 does the loop's other instructions
beside it, so they cost next to nothing here. What's left between PHI and C is building the
text: ten `phi_grow_store` calls a line, the numbers written by them, the copy into `line`, and
its length measured again (2 and 3 above). (Measured in the main code instead, `one` is a class
variable: its length isn't kept, and `phi_strlen` runs each time round the loop, 14 times slower.)

**Built straight into the str (2026-12-08).** `str line: ('tick ' t ...)` now puts its values into
`line` one by one (IrBuilder's growing str declaration, and `Flattened` for `line is (...)`), as a
text built where it's used is put into a slot of its own: not built aside and copied, and `line`
keeps how long it is, so `line.len` isn't measured. Only into a method's own str that keeps its
length and that no value names. relay's text part 1.40 times faster (89.5 ms to 63.9, best of 15,
the two builds alternating, a Linux machine busy beside them), the whole program 1.04 times.
Test: `text_declared_program` (numbers of each kind, an empty value, a float, a call's text, the
str added to after: the same as the compiler before).

**Built in one go (2026-12-08, the optimisation plan's step 1).** On ARM, a method's own str given
texts written in the program and whole numbers (`str line: ('tick ' t ...)`, `line is ...`,
`line++ ...`) gets its room made once (`phi_text_reserve`, objects.s), then each value written
where the last ended (`TextBytesI`: the bytes as they are; `TextIntI`: `phi_int_to_str` there),
then its zero and length (`TextEndI`): one call to make room, where there were nine calls that
each made room, copied or wrote, and measured. relay's text part 1.69 times faster (60.6 ms to
35.9), the whole program 1.04 times (571.7 to 547.6); the text part is now 1.30 times the
assembly's time. Not for a value that's a str of unknown length, a str with a size (`str line:
[80]`), an i64 or a float: `phi compare`'s strings builds those, so it's as it was.
Since then (the same day): a str by name among the values too (`all++ line ';'`): measured first,
what they come to added to the room made, their bytes copied there. `phi compare`'s strings 1.06
times faster (0.530 s to 0.500, best of 10); a str with a size (`str line: [80]`) is still built
a value at a time.
