	.text
	.globl _helper
	.p2align 4
_helper:
	ret
	.section __TEXT,__cstring,cstring_literals
Lu1:	.asciz "two"
Lu2:	.asciz "four"
Lu3:	.asciz "one"
	.section __DATA,__data
	.globl _shared
	.p2align 5
_shared: .quad Lu1, Lu2, Lu3, _helper, _own, _stdscr
_stdscr: .long 1,2
	.section __TEXT,__const
	.p2align 4
_k:	.long 1,2,3,4
	.section __DATA,__extra
	.quad _k, 1
	.section __MINE,__one
	.quad _k, _malloc
