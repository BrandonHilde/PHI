// relay.phi written by hand in ARM64 assembly, for macOS (Apple's arm64 calling convention).
// The same work as relay.phi and relay.c, with the same checksums: what a person who knows the
// machine would write, using only what's true of this program's own code (a value the code
// shows can't be below 0 is treated as such; nothing about the input is assumed). Where it
// does something PHI could do too, or couldn't, a comment says so; NOTES.md has the totals.
//
//   clang -o relay relay.s
//
// Divisions by a constant are a multiply and a shift (each constant checked against every
// 32-bit value). Nothing checks an index: each one here can be seen to be in range.

        .section __TEXT,__text,regular,pure_instructions

.macro LOADADDR reg, sym
        adrp    \reg, \sym@PAGE
        add     \reg, \reg, \sym@PAGEOFF
.endm

// the next random number, in place (xorshift: the same numbers as relay.phi's Random)
.macro XORSHIFT s
        eor     \s, \s, \s, lsl #13
        eor     \s, \s, \s, lsr #17
        eor     \s, \s, \s, lsl #5
.endm

// q = x / d for every u32 x, from the multiplier m (in a register) and the shift
.macro UDIVK q, x, m, shift
        umull   \q, \x, \m
        lsr     \q, \q, #\shift
.endm

// x / 64 for an int, toward 0 (as PHI and C divide)
.macro SDIV64 r, t
        add     \t, \r, #63
        cmp     \r, #0
        csel    \r, \t, \r, lt
        asr     \r, \r, #6
.endm

// ---------------------------------------------------------------- main

        .globl  _main
        .p2align 2
_main:
        stp     x29, x30, [sp, #-32]!
        mov     x29, sp
        stp     x19, x20, [sp, #16]
        mov     w19, #0                 // which part (0: all)
        cmp     w0, #2
        b.lt    1f
        ldr     x8, [x1, #8]
        ldrb    w8, [x8]
        sub     w8, w8, #'0'
        cmp     w8, #1
        b.lt    1f
        cmp     w8, #5
        b.gt    1f
        mov     w19, w8
1:

.macro PART n, fn, fmt
        cbz     w19, 10f
        cmp     w19, #\n
        b.ne    11f
10:     bl      \fn
        LOADADDR x1, \fmt
        bl      _show
11:
.endm

        PART    1, _Pack, Lpack
        PART    2, _Unpack, Lunpack
        PART    3, _Sessions, Lsessions
        PART    4, _World, Lworld
        PART    5, _Text, Ltext
        mov     w0, #0
        ldp     x19, x20, [sp, #16]
        ldp     x29, x30, [sp], #32
        ret

// printf(x1, w0): a variadic argument goes on the stack on Apple's arm64
        .p2align 2
_show:
        stp     x29, x30, [sp, #-16]!
        mov     x29, sp
        sub     sp, sp, #16
        mov     w8, w0
        str     x8, [sp]
        mov     x0, x1
        bl      _printf
        mov     sp, x29
        ldp     x29, x30, [sp], #16
        ret

// ---------------------------------------------------------------- 1: pack

// every message, for round w0. A message is two stores: its first 8 bytes made in a register
// (type, flags, the entity high byte first, x high byte first) and its last 4 (y, sequence).
// The five numbers in it are kept and stepped, not worked out from i each time.
        .p2align 2
_Fill:
        LOADADDR x1, _buffer
        mov     w2, w0                  // i + r (its low byte: the flags)
        mov     w3, #1000               // 1000 + i
        mov     w4, w0                  // i * 3 + r
        mov     w5, #0                  // i * 7
        mov     w6, #0                  // i
        movz    w7, #0x86A0             // MESSAGES (100000)
        movk    w7, #0x1, lsl #16
1:      ubfiz   w9, w2, #8, #8          // flags, in byte 1
        orr     w9, w9, #3              // MOVE, in byte 0
        rev     w10, w3                 // the entity, high byte first: bytes 2-5
        orr     x9, x9, x10, lsl #16
        rev16   w11, w4                 // x: bytes 6-7
        orr     x9, x9, x11, lsl #48
        str     x9, [x1]
        rev16   w12, w5                 // y: bytes 8-9
        rev16   w13, w6                 // the sequence: bytes 10-11
        bfi     w12, w13, #16, #16
        str     w12, [x1, #8]
        add     x1, x1, #12
        add     w2, w2, #1
        add     w3, w3, #1
        add     w4, w4, #3
        add     w5, w5, #7
        add     w6, w6, #1
        cmp     w6, w7
        b.lt    1b
        ret

        .p2align 2
_Pack:
        stp     x29, x30, [sp, #-48]!
        mov     x29, sp
        stp     x19, x20, [sp, #16]
        stp     x21, x22, [sp, #32]
        mov     w19, #0                 // sum
        mov     w20, #0                 // r
        mov     w22, #7                 // (r * 4999 + 7) % 1200000, kept as r goes up
        LOADADDR x21, _buffer
1:      mov     w0, w20
        bl      _Fill
        ldrb    w8, [x21, w22, uxtw]
        lsl     w9, w19, #5             // sum * 31
        sub     w19, w9, w19
        add     w19, w19, w8
        mov     w10, #4999
        add     w22, w22, w10
        movz    w11, #0x4F80            // 1200000
        movk    w11, #0x12, lsl #16
        subs    w12, w22, w11
        csel    w22, w12, w22, hs
        add     w20, w20, #1
        cmp     w20, #500
        b.lt    1b
        mov     w0, w19
        ldp     x21, x22, [sp, #32]
        ldp     x19, x20, [sp, #16]
        ldp     x29, x30, [sp], #48
        ret

// ---------------------------------------------------------------- 2: unpack

        .p2align 2
_MakeCrcTable:
        LOADADDR x1, _crc_table
        mov     w2, #0                  // n
        movz    w3, #0x8320             // 0xEDB88320
        movk    w3, #0xEDB8, lsl #16
1:      mov     w4, w2
        mov     w5, #8
2:      lsr     w6, w4, #1
        eor     w7, w6, w3
        tst     w4, #1
        csel    w4, w7, w6, ne
        subs    w5, w5, #1
        b.ne    2b
        str     w4, [x1, w2, uxtw #2]
        add     w2, w2, #1
        cmp     w2, #256
        b.lt    1b
        ret

// one byte of the CRC: c (w12) from the byte at bits shift of src
.macro CRCBYTE src, shift
        eor     x13, x12, \src, lsr #\shift
        and     w13, w13, #0xFF
        ldr     w13, [x2, w13, uxtw #2]
        eor     w12, w13, w12, lsr #8
.endm

// Each message is read as two loads (8 bytes and 4), and its fields and CRC come from those
// registers: no byte is read twice. The CRC's 12 steps are written out (SIZE is a constant).
        .p2align 2
_Unpack:
        stp     x29, x30, [sp, #-16]!
        mov     x29, sp
        mov     w0, #0
        bl      _Fill
        bl      _MakeCrcTable
        LOADADDR x1, _buffer
        LOADADDR x2, _crc_table
        movz    w15, #0x86A0            // MESSAGES
        movk    w15, #0x1, lsl #16
        mov     w0, #0                  // total
        mov     w3, #0                  // r
1:      mov     x4, x1
        mov     w5, #0                  // i
2:      ldr     x6, [x4]                // bytes 0-7
        ldr     w7, [x4, #8]            // bytes 8-11
        and     w8, w6, #0xFF
        cmp     w8, #3
        b.ne    3f
        lsr     x9, x6, #16
        rev     w9, w9                  // Get32: pos + 2
        lsr     x10, x6, #48
        rev16   w10, w10                // Get16: pos + 6
        and     w11, w7, #0xFFFF
        rev16   w11, w11                // Get16: pos + 8
        add     w0, w0, w9
        add     w0, w0, w10
        add     w0, w0, w11
        add     w0, w0, w3
        mov     w12, #-1
        CRCBYTE x6, 0
        CRCBYTE x6, 8
        CRCBYTE x6, 16
        CRCBYTE x6, 24
        CRCBYTE x6, 32
        CRCBYTE x6, 40
        CRCBYTE x6, 48
        CRCBYTE x6, 56
        CRCBYTE x7, 0
        CRCBYTE x7, 8
        CRCBYTE x7, 16
        CRCBYTE x7, 24
        mvn     w12, w12
        add     w0, w0, w12, lsr #16
3:      add     x4, x4, #12
        add     w5, w5, #1
        cmp     w5, w15
        b.lt    2b
        add     w3, w3, #1
        cmp     w3, #50
        b.lt    1b
        ldp     x29, x30, [sp], #16
        ret

// ---------------------------------------------------------------- 3: sessions

// w10 = the value kept for key k, or 0xFFFFFFFF (keys x20, values x21, w23 the hash's multiplier)
.macro FIND k
        mul     w11, \k, w23
        lsr     w11, w11, #20
10:     ldr     w12, [x20, w11, uxtw #2]
        cbz     w12, 11f
        cmp     w12, \k
        b.eq    12f
        add     w11, w11, #1
        and     w11, w11, #4095
        b       10b
11:     mov     w10, #-1
        b       13f
12:     ldr     w10, [x21, w11, uxtw #2]
13:
.endm

// The seed stays in a register for the whole part (PHI keeps a class's variable in memory),
// and Find is written out at both places. pick is below 1500, so it and the u32 Find gives
// compare as 32 bits.
        .p2align 2
_Sessions:
        stp     x29, x30, [sp, #-96]!
        mov     x29, sp
        stp     x19, x20, [sp, #16]
        stp     x21, x22, [sp, #32]
        stp     x23, x24, [sp, #48]
        stp     x25, x26, [sp, #64]
        stp     x27, x28, [sp, #80]
        movz    w19, #0x8CA2            // the seed: 2463534242
        movk    w19, #0x92D6, lsl #16
        LOADADDR x20, _keys
        LOADADDR x21, _values
        LOADADDR x22, _clients
        movz    w23, #0x79B1            // 2654435761
        movk    w23, #0x9E37, lsl #16
        mov     w24, #0                 // c
1:      XORSHIFT w19
        and     w8, w19, #0xFFFF
        XORSHIFT w19
        and     w9, w19, #0xFFFF
        orr     w8, w9, w8, lsl #16
        orr     w8, w8, #1              // the key
        str     w8, [x22, w24, uxtw #2]
        mul     w9, w8, w23             // Insert: key c
        lsr     w9, w9, #20
2:      ldr     w10, [x20, w9, uxtw #2]
        cbz     w10, 3f
        cmp     w10, w8
        b.eq    3f
        add     w9, w9, #1
        and     w9, w9, #4095
        b       2b
3:      str     w8, [x20, w9, uxtw #2]
        str     w24, [x21, w9, uxtw #2]
        add     w24, w24, #1
        cmp     w24, #1500
        b.lt    1b

        mov     w25, #0                 // found
        mov     w26, #0                 // strangers
        mov     w24, #0                 // i
        movz    w27, #0x9680            // LOOKUPS: 10000000
        movk    w27, #0x98, lsl #16
        movz    w28, #0x5BD1, lsl #16
        movz    w14, #0x19F1            // / 1500: * 0x057619F1 >> 37
        movk    w14, #0x0576, lsl #16
        mov     w15, #1500
4:      XORSHIFT w19
        UDIVK   x8, w19, w14, 37
        msub    w8, w8, w15, w19        // pick
        ldr     w9, [x22, w8, uxtw #2]
        FIND    w9
        cmp     w10, w8
        cinc    w25, w25, eq
        eor     w9, w9, w28
        FIND    w9
        cmn     w10, #1
        cinc    w26, w26, eq
        add     w24, w24, #1
        cmp     w24, w27
        b.lt    4b
        mov     w0, #7
        madd    w0, w25, w0, w26
        ldp     x27, x28, [sp, #80]
        ldp     x25, x26, [sp, #64]
        ldp     x23, x24, [sp, #48]
        ldp     x21, x22, [sp, #32]
        ldp     x19, x20, [sp, #16]
        ldp     x29, x30, [sp], #96
        ret

// ---------------------------------------------------------------- 4: world

// An Entity is 24 bytes: x 0, y 4, vx 8, vy 12, id 16, near 20.
        .p2align 2
_World:
        stp     x29, x30, [sp, #-80]!
        mov     x29, sp
        stp     x19, x20, [sp, #16]
        stp     x21, x22, [sp, #32]
        stp     x23, x24, [sp, #48]
        stp     x25, x26, [sp, #64]
        movz    w19, #0x8CA2            // the seed
        movk    w19, #0x92D6, lsl #16
        LOADADDR x20, _world
        LOADADDR x21, _heads
        LOADADDR x22, _next
        movz    w14, #0x83E1            // / 33: * 0x3E0F83E1 >> 35
        movk    w14, #0x3E0F, lsl #16
        mov     w15, #33
        mov     x8, x20
        mov     w9, #0                  // i
1:      XORSHIFT w19
        and     w10, w19, #4095
        XORSHIFT w19
        and     w11, w19, #4095
        stp     w10, w11, [x8]
        XORSHIFT w19
        UDIVK   x10, w19, w14, 35
        msub    w10, w10, w15, w19
        sub     w10, w10, #16
        XORSHIFT w19
        UDIVK   x11, w19, w14, 35
        msub    w11, w11, w15, w19
        sub     w11, w11, #16
        stp     w10, w11, [x8, #8]
        str     w9, [x8, #16]
        add     x8, x8, #24
        add     w9, w9, #1
        cmp     w9, #2000
        b.lt    1b

        mov     w24, #0                 // sum
        mov     w23, #0                 // t
        mov     w16, #8191              // 2 * WORLD - 1
Ltick:
        // Move: each entity's four numbers in two loads and two stores
        mov     x8, x20
        mov     w9, #2000
2:      ldp     w10, w11, [x8]
        ldp     w12, w13, [x8, #8]
        add     w10, w10, w12
        add     w11, w11, w13
        tbz     w10, #31, 3f
        neg     w10, w10
        neg     w12, w12
        b       4f
3:      cmp     w10, #4096
        b.lt    4f
        sub     w10, w16, w10
        neg     w12, w12
4:      tbz     w11, #31, 5f
        neg     w11, w11
        neg     w13, w13
        b       6f
5:      cmp     w11, #4096
        b.lt    6f
        sub     w11, w16, w11
        neg     w13, w13
6:      stp     w10, w11, [x8]
        stp     w12, w13, [x8, #8]
        add     x8, x8, #24
        subs    w9, w9, #1
        b.ne    2b

        // Grid: every head -1, 32 bytes a store, then each entity at the front of its cell's list
        movi    v0.2d, #0xFFFFFFFFFFFFFFFF
        mov     x8, x21
        mov     w9, #512
7:      stp     q0, q0, [x8], #32
        subs    w9, w9, #1
        b.ne    7b
        mov     x8, x20
        mov     w9, #0
8:      ldp     w10, w11, [x8]
        SDIV64  w10, w12
        SDIV64  w11, w13
        add     w10, w10, w11, lsl #6   // x / CELL + y / CELL * CELLS
        ldr     w12, [x21, w10, sxtw #2]
        str     w12, [x22, w9, uxtw #2]
        str     w9, [x21, w10, sxtw #2]
        add     x8, x8, #24
        add     w9, w9, #1
        cmp     w9, #2000
        b.lt    8b

        // Near, for each entity: the 3 x 3 cells around it cut to the grid first, rather than
        // each cell tested (the same cells)
        mov     x26, x20                // entity i
        mov     w25, #0                 // i
9:      ldp     w10, w11, [x26]         // its x and y
        mov     w12, w10
        SDIV64  w12, w0                 // cx
        mov     w13, w11
        SDIV64  w13, w0                 // cy
        mov     w17, #63
        subs    w1, w13, #1             // the first row: cy - 1, or 0
        csel    w1, wzr, w1, lt
        add     w2, w13, #1             // the last: cy + 1, or 63
        cmp     w2, #63
        csel    w2, w17, w2, gt
        subs    w3, w12, #1             // the first column
        csel    w3, wzr, w3, lt
        add     w4, w12, #1             // the last
        cmp     w4, #63
        csel    w4, w17, w4, gt
        mov     w0, #0                  // count
10:     mov     w5, w3                  // x
11:     add     w6, w5, w1, lsl #6
        ldr     w6, [x21, w6, uxtw #2]  // j
        tbnz    w6, #31, 13f
12:     cmp     w6, w25
        b.eq    14f
        add     w7, w6, w6, lsl #1      // j * 24
        add     x7, x20, w7, uxtw #3
        ldp     w7, w17, [x7]
        sub     w7, w7, w10
        sub     w17, w17, w11
        mul     w7, w7, w7
        madd    w7, w17, w17, w7
        cmp     w7, #2304               // RADIUS * RADIUS
        cinc    w0, w0, le
14:     ldr     w6, [x22, w6, uxtw #2]
        tbz     w6, #31, 12b
13:     add     w5, w5, #1
        cmp     w5, w4
        b.le    11b
        add     w1, w1, #1
        cmp     w1, w2
        b.le    10b
        str     w0, [x26, #20]
        lsl     w5, w24, #5             // sum * 31 + near
        sub     w24, w5, w24
        add     w24, w24, w0
        add     x26, x26, #24
        add     w25, w25, #1
        cmp     w25, #2000
        b.lt    9b

        add     w23, w23, #1
        cmp     w23, #1000
        b.lt    Ltick
        mov     w0, w24
        ldp     x25, x26, [sp, #64]
        ldp     x23, x24, [sp, #48]
        ldp     x21, x22, [sp, #32]
        ldp     x19, x20, [sp, #16]
        ldp     x29, x30, [sp], #80
        ret

// ---------------------------------------------------------------- 5: text

// w1 (not below 0) written in decimal at x0; x0 after it. Its digits counted first, then
// written from the last, each a multiply by 1/10 (* 0xCCCCCCCD >> 35).
        .p2align 2
_utoa:
        mov     w2, #1
        mov     w3, #10
1:      cmp     w1, w3
        b.lo    2f
        add     w2, w2, #1
        add     w3, w3, w3, lsl #2
        lsl     w3, w3, #1
        cmp     w2, #10
        b.lo    1b
2:      add     x0, x0, x2
        mov     x4, x0
        movz    w5, #0xCCCD
        movk    w5, #0xCCCC, lsl #16
        mov     w7, #10
3:      UDIVK   x6, w1, w5, 35
        msub    w8, w6, w7, w1
        add     w8, w8, #'0'
        strb    w8, [x4, #-1]!
        mov     w1, w6
        cbnz    w1, 3b
        ret

// The line is built in 64 bytes on the stack, the same one each time (PHI's grows on the heap):
// its words are stores of 2, 4 or 16 bytes, and its numbers written in place.
        .p2align 2
_Text:
        stp     x29, x30, [sp, #-128]!
        mov     x29, sp
        stp     x19, x20, [sp, #16]
        stp     x21, x22, [sp, #32]
        stp     x23, x24, [sp, #48]
        add     x24, sp, #64            // the line
        movz    w19, #0x9DC5            // hash: 2166136261
        movk    w19, #0x811C, lsl #16
        mov     w20, #0                 // length
        mov     w21, #0                 // t
        movz    w22, #0x0193            // 16777619
        movk    w22, #0x0100, lsl #16
        LOADADDR x23, Lplayers
1:      mov     x0, x24
        movz    w9, #0x6974             // "tick"
        movk    w9, #0x6B63, lsl #16
        str     w9, [x0]
        mov     w9, #' '
        strb    w9, [x0, #4]
        add     x0, x0, #5
        mov     w1, w21
        bl      _utoa
        mov     w9, #0x203A             // ": "
        strh    w9, [x0], #2
        mov     w9, #7                  // t * 7 % 1000
        mul     w10, w21, w9
        movz    w11, #0x4DD3            // / 1000: * 0x10624DD3 >> 38
        movk    w11, #0x1062, lsl #16
        UDIVK   x12, w10, w11, 38
        mov     w13, #1000
        msub    w1, w12, w13, w10
        bl      _utoa
        ldr     q0, [x23]               // " players, best " (15 bytes, and 1 that's written over)
        str     q0, [x0]
        add     x0, x0, #15
        mov     w9, #13
        mul     w1, w21, w9
        bl      _utoa
        movz    w9, #0x6120             // " at "
        movk    w9, #0x2074, lsl #16
        str     w9, [x0], #4
        movz    w11, #0x8889            // t % 60: * 0x88888889 >> 37
        movk    w11, #0x8888, lsl #16
        UDIVK   x12, w21, w11, 37
        mov     w13, #60
        msub    w1, w12, w13, w21
        bl      _utoa
        mov     w9, #'s'
        strb    w9, [x0], #1
        sub     x9, x0, x24             // its length
        add     w20, w20, w9
        mov     x9, x24
2:      ldrb    w10, [x9], #1           // FNV-1a over its bytes
        eor     w19, w19, w10
        mul     w19, w19, w22
        cmp     x9, x0
        b.lo    2b
        add     w21, w21, #1
        movz    w9, #0xA120             // LINES: 500000
        movk    w9, #0x7, lsl #16
        cmp     w21, w9
        b.lt    1b
        add     w0, w19, w20
        ldp     x23, x24, [sp, #48]
        ldp     x21, x22, [sp, #32]
        ldp     x19, x20, [sp, #16]
        ldp     x29, x30, [sp], #128
        ret

// ---------------------------------------------------------------- data

        .section __TEXT,__cstring,cstring_literals
Lpack:      .asciz "pack: %u\n"
Lunpack:    .asciz "unpack: %u\n"
Lsessions:  .asciz "sessions: %u\n"
Lworld:     .asciz "world: %u\n"
Ltext:      .asciz "text: %u\n"

        .section __TEXT,__const
        .p2align 4
Lplayers:   .ascii " players, best \0"

        .zerofill __DATA,__bss,_buffer,1200000,4
        .zerofill __DATA,__bss,_crc_table,1024,4
        .zerofill __DATA,__bss,_keys,16384,4
        .zerofill __DATA,__bss,_values,16384,4
        .zerofill __DATA,__bss,_clients,6000,4
        .zerofill __DATA,__bss,_world,48000,4
        .zerofill __DATA,__bss,_heads,16384,4
        .zerofill __DATA,__bss,_next,8000,4
