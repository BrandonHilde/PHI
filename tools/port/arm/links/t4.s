	.text
	.globl _main
_main:
	adrp x8, _count@PAGE
	str w0, [x8, _count@PAGEOFF]
	mov w0, #0
	ret
	.zerofill __DATA,__bss,_count,4,2
	.section __DATA,__const
	.quad _main, _main
	.section __TEXT,__literal8,8byte_literals
	.quad 5, 6
	.section __DATA,__empty
