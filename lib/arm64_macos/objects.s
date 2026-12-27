; provides: phi_str_room phi_grow_store phi_text_reserve phi_array_grow phi_text_array_grow phi_ask_grows phi_lend_text phi_take_text_back
; requires: phi_out_of_memory phi_strlen phi_read_line phi_strcpy phi_strcpy_n phi_int_to_str phi_uint_to_str phi_copy_bytes
;
; What PHI allocates itself, for macOS programs, as the x86 generator's routines have it
; (X86Generator: EmitStrRoomRoutine, EmitGrowStoreAt, EmitArrayGrowRoutine,
; EmitTextArrayGrowRoutine; out_of_memory.asm): a str that grows, and arrays without a size.
; The heap is the program's own (memory.program_heap): phi_heap_alloc and phi_heap_free are
; the program's Heap.Alloc and Heap.Free, which the generator names so (PHI's methods: the
; argument at [sp], 8 bytes, x19-x29 kept).
;
; A str that grows is a slot: its text's address, then its room (a word; its top bit says the
; text is in the program's data, not the heap, and the bit under it that it's a caller's str
; with a size, whose text never moves). An array without a size is a view: its elements'
; address, how many it has (+8), its room (+12).
	.section __TEXT,__text,regular,pure_instructions
	.p2align 2

; x0 = where a str's text's address is, x1 = its room's word, w2 = the bytes wanted in it (with
; the zero) -> x0 = its text, with room for that many (or as many as the heap had), w1 = its
; room, x2 = its old text, to free once nothing reads from it (0 if it didn't move)
phi_str_room:
	stp x29, x30, [sp, #-64]!
	mov x29, sp
	stp x19, x20, [sp, #16]
	stp x21, x22, [sp, #32]
	str x23, [sp, #48]
	mov x19, x0
	mov x20, x1
	mov x22, #0                 ; nothing to free
	mov w9, #0x3FFFFFFF         ; never more than a str's max (and its zero)
	cmp w2, w9
	csel w2, w9, w2, hi
	ldr w10, [x20]
	tst w10, #0x40000000
	b.ne Lobj_room_fits         ; a caller's str with a size: it stays, and what doesn't fit is an error
	and w10, w10, #0x3FFFFFFF   ; its room
	cmp w2, w10
	b.ls Lobj_room_fits
	; the new room: twice the old, and at least what's wanted (and 16), up to the max
	lsl w21, w10, #1
	cmp w21, w2
	csel w21, w2, w21, lo
	cmp w21, #16
	mov w11, #16
	csel w21, w11, w21, lo
	cmp w21, w9
	csel w21, w9, w21, hi
	sub sp, sp, #16
	str x21, [sp]
	bl phi_heap_alloc
	add sp, sp, #16
	cbz x0, Lobj_room_fits      ; no memory: it keeps the room it has
	mov x23, x0
	; the text so far goes along, then the old place is the caller's to free
	ldr x1, [x19]
	cbz x1, Lobj_room_copied
	mov w2, w21
	bl phi_strcpy
Lobj_room_copied:
	ldr x22, [x19]
	ldr w10, [x20]
	tst w10, #0x80000000
	csel x22, xzr, x22, ne      ; (one in the program's data isn't the heap's)
	str x23, [x19]
	str w21, [x20]
Lobj_room_fits:
	ldr w1, [x20]
	and w1, w1, #0x3FFFFFFF
	ldr x0, [x19]
	mov x2, x22
	ldp x19, x20, [sp, #16]
	ldp x21, x22, [sp, #32]
	ldr x23, [sp, #48]
	ldp x29, x30, [sp], #64
	ret

; A value put in a str that grows (the generator's EmitGrowStoreAt): x0 = its slot, x1 = its
; room's word, x2 = the value (a text's address, or a number to write out), w3 = 1 for text
; (else a number) + 2 to add it after what's there + 4 for an unsigned number, x4 = where the
; method keeps its length (plus 1, 0 for not known), or 0, w5 = the value's length plus 1 when
; it's known (text written in the program), or 0 -> w0 = 1 if it was cut short
phi_grow_store:
	stp x29, x30, [sp, #-96]!
	mov x29, sp
	stp x19, x20, [sp, #16]
	stp x21, x22, [sp, #32]
	stp x23, x24, [sp, #48]
	stp x25, x26, [sp, #64]
	mov x19, x0
	mov x20, x1
	mov x21, x2
	mov w22, w3
	mov x23, x4
	; how long the value is, with its zero
	mov w24, #12                ; (the most a number takes)
	tbz w22, #0, Lobj_store_measured
	mov w24, w5
	cbnz w24, Lobj_store_measured
	mov x0, x21
	bl phi_strlen
	add w24, w0, #1
Lobj_store_measured:
	mov w2, w24
	tbz w22, #1, Lobj_store_room
	; after what's there: how long it is now, where the value goes
	ldr x0, [x19]
	adrp x9, Lobj_empty@PAGE
	add x9, x9, Lobj_empty@PAGEOFF
	cmp x0, #0
	csel x0, x9, x0, eq
	cbz x23, Lobj_store_measure
	; as long as the method last knew it to be, when that's still where it ends
	ldr w9, [x23]
	subs w9, w9, #1
	b.mi Lobj_store_measure
	ldrb w10, [x0, w9, uxtw]
	cbnz w10, Lobj_store_measure
	mov w0, w9
	b Lobj_store_at
Lobj_store_measure:
	bl phi_strlen
Lobj_store_at:
	mov w25, w0
	add w2, w0, w24
Lobj_store_room:
	mov x0, x19
	mov x1, x20
	bl phi_str_room
	mov x26, x2                 ; the old text, to free after
	tbz w22, #1, Lobj_store_copy
	; on from its end, with that much less room; all its room when the heap had no more is
	; the zero's, and the value is cut
	cmp w25, w1
	b.lo Lobj_store_some
	sub w25, w1, #1
Lobj_store_some:
	add x0, x0, w25, sxtw
	sub w1, w1, w25
Lobj_store_copy:
	mov w2, w1
	tbz w22, #0, Lobj_store_number
	mov x1, x21
	sub w9, w24, #1             ; its length, measured above
	bl phi_strcpy_n
	b Lobj_store_copied
Lobj_store_number:
	mov w1, w21
	tbnz w22, #2, Lobj_store_unsigned
	bl phi_int_to_str
	b Lobj_store_copied
Lobj_store_unsigned:
	bl phi_uint_to_str
Lobj_store_copied:
	mov w24, w3                 ; whether it was cut
	cbz x23, Lobj_store_free
	; how long it is now: the copy left x0 at the zero it wrote
	ldr x9, [x19]
	sub x9, x0, x9
	add w9, w9, #1
	str w9, [x23]
Lobj_store_free:
	cbz x26, Lobj_store_done
	sub sp, sp, #16
	str x26, [sp]
	bl phi_heap_free            ; its old text
	add sp, sp, #16
Lobj_store_done:
	mov w0, w24
	ldp x19, x20, [sp, #16]
	ldp x21, x22, [sp, #32]
	ldp x23, x24, [sp, #48]
	ldp x25, x26, [sp, #64]
	ldp x29, x30, [sp], #96
	ret

; Room for a text built in one go (the generator's TextReserveI): x0 = its slot, x1 = its room's
; word, x2 = where the method keeps its length (plus 1, 0 for not known), w3 = the most the values
; take, w4 = 1 to put them after what's there -> x0 = where they go (its text, or after what's
; there), with room for that many and a zero; 0 if the heap had no more
phi_text_reserve:
	stp x29, x30, [sp, #-64]!
	mov x29, sp
	stp x19, x20, [sp, #16]
	stp x21, x22, [sp, #32]
	str x23, [sp, #48]
	mov x19, x0
	mov x20, x1
	mov x21, x2
	mov w22, w3
	mov w23, #0                 ; where the values start
	cbz w4, Lobj_reserve_room
	; after what's there: as long as the method last knew it to be, when that's still where it ends
	ldr x0, [x19]
	adrp x9, Lobj_empty@PAGE
	add x9, x9, Lobj_empty@PAGEOFF
	cmp x0, #0
	csel x0, x9, x0, eq
	ldr w9, [x21]
	subs w9, w9, #1
	b.mi Lobj_reserve_measure
	ldrb w10, [x0, w9, uxtw]
	cbnz w10, Lobj_reserve_measure
	mov w23, w9
	b Lobj_reserve_room
Lobj_reserve_measure:
	bl phi_strlen
	mov w23, w0
Lobj_reserve_room:
	add w2, w23, w22
	add w2, w2, #1
	mov w22, w2                 ; the room it must have, its zero too
	mov x0, x19
	mov x1, x20
	bl phi_str_room
	cmp w1, w22
	b.lo Lobj_reserve_none      ; (the heap had no more: it kept the room it had)
	mov x19, x0
	cbz x2, Lobj_reserve_at
	sub sp, sp, #16
	str x2, [sp]
	bl phi_heap_free            ; its old text, copied over
	add sp, sp, #16
Lobj_reserve_at:
	add x0, x19, w23, uxtw
	b Lobj_reserve_done
Lobj_reserve_none:
	mov x0, #0
Lobj_reserve_done:
	ldp x19, x20, [sp, #16]
	ldp x21, x22, [sp, #32]
	ldr x23, [sp, #48]
	ldp x29, x30, [sp], #64
	ret

; Room in an array that grows: x0 = its view, w1 = how many it's to hold, w2 = the bytes of each.
; The new room is twice the old, at least what's needed, and at least 4; the elements so far
; move over (their objects, if any, go with them).
phi_array_grow:
	ldr w9, [x0, #12]
	cmp w1, w9
	b.hi Lobj_grow
	ret
Lobj_grow:
	stp x29, x30, [sp, #-48]!
	mov x29, sp
	stp x19, x20, [sp, #16]
	stp x21, x22, [sp, #32]
	mov x19, x0
	mov w20, w2
	lsl w21, w9, #1
	cmp w21, w1
	csel w21, w1, w21, lo
	cmp w21, #4
	mov w9, #4
	csel w21, w9, w21, lo
	umull x9, w21, w20
	sub sp, sp, #16
	str x9, [sp]
	bl phi_heap_alloc
	add sp, sp, #16
	cbz x0, phi_out_of_memory
	mov x22, x0
	ldr x1, [x19]
	ldr w2, [x19, #8]
	umull x2, w2, w20
	bl phi_copy_bytes
	sub sp, sp, #16
	ldr x9, [x19]
	str x9, [sp]
	bl phi_heap_free            ; (freeing 0 does nothing)
	add sp, sp, #16
	str x22, [x19]
	str w21, [x19, #12]
	ldp x19, x20, [sp, #16]
	ldp x21, x22, [sp, #32]
	ldp x29, x30, [sp], #48
	ret

; Room in a str array that grows: x0 = its view, w1 = how many. Its room is each text's
; address, then each one's room (8 bytes each); a new slot is '' in the program's data.
phi_text_array_grow:
	ldr w9, [x0, #12]
	cmp w1, w9
	b.hi Lobj_text_grow
	ret
Lobj_text_grow:
	stp x29, x30, [sp, #-48]!
	mov x29, sp
	stp x19, x20, [sp, #16]
	stp x21, x22, [sp, #32]
	mov x19, x0
	lsl w21, w9, #1
	cmp w21, w1
	csel w21, w1, w21, lo
	cmp w21, #4
	mov w9, #4
	csel w21, w9, w21, lo
	lsl x9, x21, #4             ; a text and a room for each
	sub sp, sp, #16
	str x9, [sp]
	bl phi_heap_alloc
	add sp, sp, #16
	cbz x0, phi_out_of_memory
	mov x22, x0
	; every slot empty to begin with ('', in the data), then the ones it has move over
	adrp x10, Lobj_empty@PAGE
	add x10, x10, Lobj_empty@PAGEOFF
	mov x11, #0x80000000
	add x12, x22, x21, lsl #3   ; the rooms
	mov x13, #0
Lobj_text_fill:
	str x10, [x22, x13, lsl #3]
	str x11, [x12, x13, lsl #3]
	add x13, x13, #1
	cmp x13, x21
	b.lo Lobj_text_fill
	ldr x20, [x19]
	cbz x20, Lobj_text_moved
	; their texts' addresses, then their rooms
	mov x0, x22
	mov x1, x20
	ldr w2, [x19, #8]
	lsl x2, x2, #3
	bl phi_copy_bytes
	add x0, x22, x21, lsl #3
	ldr w9, [x19, #12]
	add x1, x20, x9, lsl #3
	ldr w2, [x19, #8]
	lsl x2, x2, #3
	bl phi_copy_bytes
	sub sp, sp, #16
	str x20, [sp]
	bl phi_heap_free
	add sp, sp, #16
Lobj_text_moved:
	str x22, [x19]
	str w21, [x19, #12]
	ldp x19, x20, [sp, #16]
	ldp x21, x22, [sp, #32]
	ldp x29, x30, [sp], #48
	ret

; ask into a str that grows ([sp] = its slot): room for a line of up to 255 characters first
phi_ask_grows:
	ldr x9, [sp]
	stp x29, x30, [sp, #-32]!
	mov x29, sp
	str x19, [sp, #16]
	mov x0, x9
	add x1, x9, #8
	mov w2, #256
	bl phi_str_room
	mov x19, x2                 ; its old text, freed after
	sub w1, w1, #1
	bl phi_read_line
	cbz x19, 1f
	sub sp, sp, #16
	str x19, [sp]
	bl phi_heap_free
	add sp, sp, #16
1:	ldr x19, [sp, #16]
	ldp x29, x30, [sp], #32
	ret

; An element of a str array lent to a method that writes in it, and taken back after the call (the generator's lent
; says why and how): x0 = the call's slot for it: the text, its room (+8), where the element's slot is (+16: 0 for one
; given again), the text it was lent with (+24), its array's view (+32: 0 for an array with a size), its index (+40: or
; where its room is, for one with a size), the room it was lent with (+48), the slot lent before it (+56), and the slot
; to give (+64). Then its record (+72) on the list a throw looks at (throw.s), while it's lent: an error on its way out of
; the call takes it back too.
phi_lend_text:
	ldr x9, [x0, #16]
	ldr x10, [x0, #56]
Lobj_lend_before:
	cbz x10, Lobj_lend_own
	ldr x11, [x10, #16]
	cmp x11, x9
	b.eq Lobj_lend_already
	ldr x10, [x10, #56]
	b Lobj_lend_before
Lobj_lend_already:
	str xzr, [x0, #16]          ; lent already: that slot, and nothing to take back for this one
	str x10, [x0, #64]
	ret
Lobj_lend_own:
	ldr x12, [x0, #40]
	ldr x11, [x0, #32]
	cbz x11, Lobj_lend_room
	ldr x12, [x11]
	sub x12, x9, x12
	lsr x12, x12, #3
	str x12, [x0, #40]          ; its index
	ldr w12, [x11, #12]
	add x12, x9, x12, lsl #3
Lobj_lend_room:
	ldr x13, [x9]
	str x13, [x0]
	str x13, [x0, #24]
	ldr w13, [x12]
	str w13, [x0, #48]
	orr w13, w13, #0x80000000   ; nobody's to free while it's lent
	str w13, [x12]
	str w13, [x0, #8]
	str x0, [x0, #64]
	ldr x9, [x28, #16]
	str x9, [x0, #72]           ; the record before
	adrp x9, phi_take_text_back_thrown@PAGE
	add x9, x9, phi_take_text_back_thrown@PAGEOFF
	str x9, [x0, #80]
	str x0, [x0, #88]           ; (in x29 when a throw calls that)
	add x9, x0, #72
	str x9, [x28, #16]
	ret

phi_take_text_back_thrown:
	mov x0, x29
phi_take_text_back:
	stp x29, x30, [sp, #-32]!
	mov x29, sp
	str x19, [sp, #16]
	mov x19, x0
	ldr x9, [x19, #16]
	cbz x9, Lobj_back_done
	ldr x10, [x19, #72]
	str x10, [x28, #16]         ; off the list a throw looks at
	ldr x10, [x19, #24]
	ldr x11, [x19]
	ldr x12, [x19, #40]
	ldr x14, [x19, #32]
	cbz x14, Lobj_back_there
	ldr w13, [x14, #8]          ; the array may have moved, or got shorter
	cmp w12, w13
	b.hs Lobj_back_gone
	ldr x9, [x14]
	add x9, x9, w12, uxtw #3
	ldr w13, [x14, #12]
	add x12, x9, x13, lsl #3
Lobj_back_there:
	ldr x0, [x9]
	cmp x0, x10
	b.ne Lobj_back_changed
	mov x0, #0
	cmp x11, x10
	b.ne Lobj_back_put
	ldr w13, [x19, #48]         ; where it was, as nearly always: its room as it was
	str w13, [x12]
	b Lobj_back_done
Lobj_back_changed:
	cmp x11, x10
	b.eq Lobj_back_first        ; written by its array's name only: that stays
	ldr w13, [x12]
	tst w13, #0x80000000
	csel x0, xzr, x0, ne
Lobj_back_put:
	str x11, [x9]
	ldr w13, [x19, #8]
	str w13, [x12]
	bl Lobj_back_free
	b Lobj_back_first
Lobj_back_gone:
	cmp x11, x10
	b.eq Lobj_back_first
	mov x0, x11
	bl Lobj_back_free
Lobj_back_first:
	ldr w13, [x19, #48]
	tbnz w13, #31, Lobj_back_done
	ldr x0, [x19, #24]          ; the text it was lent with, which nothing has now
	bl Lobj_back_free
Lobj_back_done:
	ldr x19, [sp, #16]
	ldp x29, x30, [sp], #32
	ret
Lobj_back_free:
	cbz x0, Lobj_back_freed
	stp x29, x30, [sp, #-16]!
	mov x29, sp
	sub sp, sp, #16
	str x0, [sp]
	bl phi_heap_free
	add sp, sp, #16
	ldp x29, x30, [sp], #16
Lobj_back_freed:
	ret

	.section __DATA,__data
Lobj_empty:                     ; ('' in the data: writable, as x86's are, so its zero may be written again)
	.byte 0
