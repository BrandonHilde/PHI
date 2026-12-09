; provides: phi_thread_setup phi_thread_block phi_main_thread OS_ThreadClone phi_threads_many OS_ThreadHeap
; init: phi_threads_init
; requires: phi_spare_stack
;
; A Linux program's threads (user.threads) are Linux threads made with clone, sharing the
; program's memory, files and signal handlers, on the stack the program gives each (its
; block at the top). Linux writes the thread's id in its slot when it starts and clears it
; when the thread has gone (CLONE_CHILD_CLEARTID), so a slot that's 0 again is a thread
; that has finished and no longer uses its stack. A thread ends with exit (only itself);
; the program's exit is exit_group, which ends them all.
;
; Each thread's block in a Linux program (throw.asm's PHI_THREAD_...: its catches and the
; error it throws), reached through gs: a thread-local segment Linux makes with
; set_thread_area (one entry of its GDT, the same for every thread, whose base Linux
; changes as it switches threads), as a C library does for its own thread data.
SYS_SET_THREAD_AREA equ 243
SYS_THREAD_EXIT     equ 1               ; exit: this thread only
SYS_CLONE           equ 120
CLONE_THREAD_FLAGS  equ 0x350F00        ; VM, FS, FILES, SIGHAND, THREAD, SYSVSEM, PARENT_SETTID, CHILD_CLEARTID
THREAD_BLOCK        equ 1024            ; throw.asm's PHI_THREAD_SIZE
THREAD_HEAP         equ 1016            ; throw.asm's PHI_THREAD_HEAP

; eax = a block of THREAD_BLOCK bytes: the running thread's from now on (no catches yet),
; reached through gs; keeps the other registers
phi_thread_setup:
    mov [eax], eax                      ; PHI_THREAD_SELF: its own address
    mov dword [eax + 4], 0              ; PHI_THREAD_CATCH
    mov dword [eax + 8], 0              ; PHI_THREAD_UNWIND
    mov dword [eax + THREAD_HEAP], 0    ; no blocks of the heap of its own yet
    push ebx
    push ecx
    push eax
    sub esp, 16                         ; a user_desc: the entry (-1 the first time: Linux
    mov ecx, [phi_tls_entry]            ; picks one), base, limit and its flags
    mov [esp], ecx
    mov [esp + 4], eax
    mov dword [esp + 8], THREAD_BLOCK - 1
    mov dword [esp + 12], 0x41          ; 32-bit, usable, the limit in bytes
    mov eax, SYS_SET_THREAD_AREA
    mov ebx, esp
    int 0x80
    test eax, eax
    jnz .done
    mov ecx, [esp]                      ; the entry it's in
    mov [phi_tls_entry], ecx
    lea ecx, [ecx * 8 + 3]
    mov gs, cx
.done:
    add esp, 16
    pop eax
    pop ecx
    pop ebx
    ret

; -> eax = the running thread's block; keeps the other registers
phi_thread_block:
    mov eax, [gs:0]
    ret

phi_tls_entry: dd -1                    ; the GDT entry Linux gave the program's threads

; the program's first thread gets its block before any of its code runs
phi_threads_init:
    mov eax, phi_main_thread
    jmp phi_thread_setup

align 4, db 0
phi_main_thread: times 1024 db 0        ; the block of the program's first thread

; args: its frame (what phi_host_thread_main finds, at the top of its stack), where Linux
; keeps its id -> its id, or -errno. A system call in PHI couldn't do this: the new thread
; comes back from clone here too, on its new stack, and goes on to its first instructions.
OS_ThreadClone:
    push ebx
    push esi
    push edi
    mov ecx, [esp + 16]                 ; its stack starts at its frame
    mov edx, [esp + 20]                 ; Linux sets its id, and clears it when it has gone
    mov edi, edx
    mov eax, SYS_CLONE
    mov ebx, CLONE_THREAD_FLAGS
    xor esi, esi
    int 0x80
    test eax, eax
    jz phi_host_thread_main             ; (the new thread, on its own stack)
    pop edi
    pop esi
    pop ebx
    ret

; where a new thread starts: [esp] = its method, [esp + 4] = its value, and above them
; its block; when the method returns, the thread ends. Below them is its spare stack
; (for the stack running out: system.asm's phi_fault_register), then the stack it runs on.
phi_host_thread_main:
    lea eax, [esp + 8]
    call phi_thread_setup
    mov ebx, [esp]
    mov edi, [esp + 4]
    mov [eax + THREAD_SPARE], esp
    lea eax, [esp - SPARE_STACK]
    call phi_spare_stack
    sub esp, SPARE_STACK
    push edi
    call ebx
    call phi_thread_gone
    mov eax, SYS_THREAD_EXIT
    xor ebx, ebx
    int 0x80
.never:
    jmp .never

; 1 once a second thread has been started (set by the thread that starts it, before it
; exists): until then nothing else can want a lock, so locked takes one with a plain store
align 4
phi_threads_many: dd 0

; the thread's method has returned: its own blocks of the heap go back (program_heap.phi's
; ThreadGone, which its ThreadHeap names first), if it has any; keeps ebp, esi and edi
phi_thread_gone:
    call phi_thread_block
    mov eax, [eax + THREAD_HEAP]
    test eax, eax
    jz .none
    push ebp
    mov ebp, esp
    push dword 0                        ; (its value)
    call [eax]
    mov esp, ebp
    pop ebp
.none:
    ret

; OS.ThreadHeap: -> eax = where this thread's block keeps its own blocks of the heap, or 0
; while the program has one thread (then the heap's lock costs next to nothing); keeps the
; other registers
OS_ThreadHeap:
    xor eax, eax
    cmp dword [phi_threads_many], 0
    je .one
    call phi_thread_block
    add eax, THREAD_HEAP
.one:
    ret

