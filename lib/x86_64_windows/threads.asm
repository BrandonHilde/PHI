; provides: phi_thread_setup phi_thread_block phi_tls_index phi_main_thread OS_ThreadEntry phi_threads_many OS_ThreadHeap
; init: phi_threads_init
; requires: phi_imports phi_print phi_exit phi_stack_guarantee
;
; Each thread's block in a 64-bit Windows program (throw.asm's PHI_THREAD_...), as in a
; 32-bit one (x86_32_windows/threads.asm): its address is in a TLS slot of the thread's
; TEB, whose first 64 are at gs:0x1480 here, which the code generator reads straight
; from there (phi_tls_index says which).
;
; Its threads (user.threads) are Windows threads, as in a 32-bit program: on the stacks
; Windows gives them, with the top of what the program gives each holding its block and
; what it's to run. Arguments PHI pushes are 8 bytes each; each call keeps rsi and rdi.
TLS_SLOTS           equ 64              ; the ones in the TEB itself
THREAD_BLOCK        equ 1024            ; throw.asm's PHI_THREAD_SIZE
THREAD_HEAP         equ 1008            ; throw.asm's PHI_THREAD_HEAP

; (the same as system.asm's: whichever comes first defines it)
%ifnmacro PHI_CALL 1-4
%macro PHI_CALL 1-4
    push r12                ; (kept: PHI's code keeps values in r12 to r15 across a call)
    mov r12, rsp
    and rsp, -16
    sub rsp, 64
%if %0 >= 2
    mov qword [rsp + 32], %2
%endif
%if %0 >= 3
    mov qword [rsp + 40], %3
%endif
%if %0 >= 4
    mov qword [rsp + 48], %4
%endif
    call [rel phi_imp_%1]
    mov rsp, r12
    pop r12
%endmacro
%endif

; rax = a block of PHI_THREAD_SIZE bytes: the running thread's from now on (no catches
; yet); keeps the other registers
phi_thread_setup:
    mov [rax], rax                      ; PHI_THREAD_SELF: its own address
    mov qword [rax + 8], 0              ; PHI_THREAD_CATCH
    mov qword [rax + 16], 0             ; PHI_THREAD_UNWIND
    mov qword [rax + THREAD_HEAP], 0    ; no blocks of the heap of its own yet
    push rax
    push rcx
    push rdx
    push r8
    push r9
    push r10
    push r11
    push r12
    cmp dword [rel phi_tls_index], -1
    jne .set
    PHI_CALL TlsAlloc
    cmp eax, TLS_SLOTS
    jae .no_slot
    mov [rel phi_tls_index], eax
.set:
    mov ecx, [rel phi_tls_index]
    mov rdx, [rsp + 56]                 ; the block
    PHI_CALL TlsSetValue
    pop r12
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdx
    pop rcx
    pop rax
    ret
.no_slot:
    lea rsi, [rel .none]
    call phi_print
    mov ebx, -1
    jmp phi_exit
.none: db 13, 10, 'PHI: no TLS slot for the program', 13, 10, 0

; -> rax = the running thread's block; keeps the other registers
phi_thread_block:
    mov eax, [rel phi_tls_index]
    mov rax, [gs:0x1480 + rax * 8]
    ret

phi_data
align 4, db 0
phi_tls_index: dd -1                    ; the program's TLS slot
phi_code

; the program's first thread gets its block before any of its code runs
phi_threads_init:
    lea rax, [rel phi_main_thread]
    jmp phi_thread_setup

; (with the program's variables, a page after its code: a store to memory the CPU has run code from,
; or next to it, makes it throw away what it has ready and start again, every time: on Linux a log
; or a throw was six or seven times slower with these among the code. phi_data and phi_code: the
; generator's)
phi_data
align 8, db 0
phi_main_thread: times 1024 db 0        ; the block of the program's first thread
phi_code

; -> where a new thread starts, for CreateThread
OS_ThreadEntry:
    lea rax, [rel phi_host_thread_main]
    ret

; where a new thread starts (Windows calls it): rcx = its method and value, then its
; block; when the method returns, the thread ends. The first of its stack is its spare
; stack (for the stack running out: system.asm's phi_fault_register).
phi_host_thread_main:
    push rbx
    push rbp
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push r15
    mov rbx, rcx
    lea rax, [rbx + 16]
    call phi_thread_setup
    mov [rax + THREAD_SPARE], rsp
    mov rbp, rsp
    sub rsp, SPARE_STACK
    call phi_stack_guarantee
    push qword [rbx + 8]
    call [rbx]
    call phi_thread_gone
    mov rsp, rbp
    pop r15
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbp
    pop rbx
    xor eax, eax
    ret

; 1 once a second thread has been started (set by the thread that starts it, before it
; exists): until then nothing else can want a lock, so locked takes one with a plain store
phi_data
align 4, db 0
phi_threads_many: dd 0
phi_code

; the thread's method has returned: its own blocks of the heap go back (program_heap.phi's
; ThreadGone, which its ThreadHeap names first), if it has any; keeps rbp, rsi and rdi
phi_thread_gone:
    call phi_thread_block
    mov rax, [rax + THREAD_HEAP]
    test rax, rax
    jz .none
    push rbp
    mov rbp, rsp
    and rsp, -16
    push qword 0
    push qword 0                        ; (its value, twice: the stack stays 16 bytes aligned)
    call [rax]
    mov rsp, rbp
    pop rbp
.none:
    ret

; OS.ThreadHeap: -> rax = where this thread's block keeps its own blocks of the heap, or 0
; while the program has one thread (then the heap's lock costs next to nothing); keeps the
; other registers
OS_ThreadHeap:
    xor eax, eax
    cmp dword [rel phi_threads_many], 0
    je .one
    call phi_thread_block
    add rax, THREAD_HEAP
.one:
    ret

