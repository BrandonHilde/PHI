# Comparing PHI's ARM assembler and Mac linker with Apple's

Build it first: `phi build Compiler/phi/armasm.phi --target macos -o build/port/armasm`. What the scripts make goes in
`build/port/arm`.

- `objs.py FILE.s ...` (or a `.txt` with a list of them): whole object files, byte for byte.
- `oracle.py N SEED [gen] [raw] [keep]`: N random words, those the disassembler knows written as text and assembled by both.
  `gen` writes vectors ARM's way (`add v0.4s, ...`) and not Apple's (`add.4s v0, ...`), `raw` writes no aliases, `keep`
  keeps some of each kind of instruction found, for later runs to change a little.
- `bent.py N SEED FILE ...`: lines of the `tNc.s` files `oracle.py` leaves, changed at a place or two: which each refuses, and
  the words of the rest.
- `rows.py N SEED`: lines made from every row of `assemble/table.phi`.
- `links.py [LIST.txt | FILE.o ...]`: whole programs, from the same object files, byte for byte; `links.py --bad N [SEED]`: what
  the linker does with damaged ones. Build it first too: `phi build Compiler/phi/maclink.phi --target macos -o
  build/port/maclink`.

What's known to differ: clang takes a few forms ARM doesn't define (`ldp x1, x1, [x2], #16`; `mov wzr, #0x2beb00000000`,
`scvtf d17, w6, #504` and `ext v0.16b, v1.16b, v2.16b, #63` as other numbers than those), and `rmif` with nothing after it.
