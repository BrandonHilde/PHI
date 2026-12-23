	.section __TEXT,__text,regular,pure_instructions
	.globl _main
	.p2align 2
_main:
	adrp x0, _own@GOTPAGE
	ldr x0, [x0, _own@GOTPAGEOFF]
	adrp x1, _environ@GOTPAGE
	ldr x1, [x1, _environ@GOTPAGEOFF]
	adrp x2, _shared@PAGE+8
	add x2, x2, _shared@PAGEOFF+8
	ldr q0, [x2]
	adrp x3, _shared@PAGE+16
	ldr q1, [x3, _shared@PAGEOFF+16]
	ldrh w4, [x3, _shared@PAGEOFF+18]
	bl _puts
	bl _helper
	bl _private
	adrp x0, Lt1@PAGE
	add x0, x0, Lt1@PAGEOFF
	adrp x0, Lt2@PAGE
	add x0, x0, Lt2@PAGEOFF+2
	b _exit
	.private_extern _private
_private:
	ret
	.weak_definition _weak
	.globl _weak
_weak:
	ret
	.section __TEXT,__cstring,cstring_literals
Lt1:	.asciz "one"
Lt2:	.asciz "two"
Lt3:	.asciz "one"
Lt4:	.asciz ""
Lt5:	.asciz "three"
	.section __DATA,__data
	.globl _own
	.p2align 3
_own:	.quad _own, _environ, _environ+8, _puts, Lt3, Lt5, 5
	.quad _main, 0, _main, 0, _main, 0, _main, 0, 0
	.quad _own+8, 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0, _own
	.quad L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2, L2
	.long _main - _own, _own - .
	.long _own@GOT - .
L2:	.byte 1
	.section __DATA,__const
	.p2align 3
	.quad _own, 0, 0, _own, 0, _own, 0, _own
	.zerofill __DATA,__bss,_room,100,3
	.globl _common
	.zerofill __DATA,__common,_common,64,4
