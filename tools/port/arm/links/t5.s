	.text
	.globl _helper
	.weak_definition _weak
	.globl _weak
	.p2align 2
_weak:
	mov w0, #5
	ret
	.section __DATA,__data
	.quad _weak
