; provides: phi_throw phi_fault_init phi_fault_entry phi_fault_in_c phi_throw_end
; requires: phi_print phi_exit phi_fault_register phi_stack_restore phi_thread_block phi_log_take phi_log_back
; init: phi_fault_init
;
; Errors in 64-bit programs, as in 32-bit ones (x86_32_user/throw.asm): eax = the line,
; rsi = the file's name (0 if not known), rdx = the text, ebx = the kind. The error goes
; into the running thread's block (PHI_THREAD_ERROR), laid out as an Error is (kind,
; line, file, text, message); then a catch carries on, or PHI: and the message are
; printed and the program ends with -1. Each thread has a block of its own, as in 32-bit
; programs: each system's runtime (its threads.asm) gives the first thread one and says
; where the running thread's is (phi_thread_block: fs on Linux, a TLS slot on Windows).
;
; Records here are 8 bytes a field: a catch's +0 the catch before it, +8 rsp, +16 rbp,
; +24 the unwind list when it was set, +32 where to go, +40 how deep the thread was in
; the log's lock (put back here); a method's +0 the record before
; it, +8 what gives back its things, +16 its rbp.
PHI_THREAD_SELF   equ 0                 ; the block's own address
PHI_THREAD_CATCH  equ 8                 ; the innermost catch, or 0
PHI_THREAD_UNWIND equ 16                ; the innermost running method with things to give back, or 0
PHI_THREAD_ERROR  equ 24                ; the error being thrown (an Error)
PHI_THREAD_C_CALL equ 1000              ; where the C function running now was called (its call instruction), or 0
PHI_THREAD_HEAP   equ 1008              ; its own blocks of the heap (program_heap.phi's ThreadHeap), or 0
PHI_THREAD_SPARE  equ 1016              ; the top of its spare stack (system.asm's and threads.asm's)
PHI_THREAD_SIZE   equ 1024
ERROR_KIND    equ 0
ERROR_LINE    equ 4
ERROR_FILE    equ 8
ERROR_TEXT    equ 73
ERROR_MESSAGE equ 329
ERROR_SIZE    equ 716

phi_throw:
    cld
    push rax                        ; (the line)
    call phi_thread_block
    lea rdi, [rax + PHI_THREAD_ERROR]
    pop rax
    push rdi                        ; [rsp]: this thread's error
    mov [rdi + ERROR_KIND], ebx
    mov [rdi + ERROR_LINE], eax
    add rdi, ERROR_FILE
    mov ecx, 64
    call .copy
    mov rsi, rdx
    mov rdi, [rsp]
    add rdi, ERROR_TEXT
    mov ecx, 255
    call .copy

    ; the message: the text, ' on line ', the line, then ' in ' and the file if it's known
    mov rdi, [rsp]
    add rdi, ERROR_MESSAGE
    mov ecx, 383
    mov rsi, [rsp]
    add rsi, ERROR_TEXT
    call .append
    mov rax, [rsp]
    cmp dword [rax + ERROR_LINE], 0
    je .said                        ; (a CPU exception's line isn't known: the text alone)
    lea rsi, [rel .on_line]
    call .append
    mov rax, [rsp]
    mov eax, [rax + ERROR_LINE]
    call .number
    mov rax, [rsp]
    cmp byte [rax + ERROR_FILE], 0
    je .said
    lea rsi, [rel .in_file]
    call .append
    mov rsi, [rsp]
    add rsi, ERROR_FILE
    call .append
.said:
    mov byte [rdi], 0

    pop rdi
    sub rdi, PHI_THREAD_ERROR       ; the block
    mov rbx, [rdi + PHI_THREAD_CATCH]
    test rbx, rbx
    jz .uncaught
.unwind:
    ; each method that's still running above the catch gives back its things
    mov rsi, [rdi + PHI_THREAD_UNWIND]
    cmp rsi, [rbx + 24]
    je .resume
    mov rax, [rsi]
    mov [rdi + PHI_THREAD_UNWIND], rax  ; off the list first
    push rbx
    push rdi
    mov rax, [rsi + 8]
    mov rbp, [rsi + 16]
    call rax
    pop rdi
    pop rbx
    jmp .unwind
.resume:
    push rbx
    push rdi
    cmp dword [rdi + PHI_THREAD_ERROR + ERROR_KIND], ERROR_KIND_STACK
    jne .stack_is_fine
    call phi_stack_restore          ; (it's still on its spare stack)
    mov rdi, [rsp]
    mov rbx, [rsp + 8]
.stack_is_fine:
    mov rax, [rbx + 40]
    call phi_log_back
    pop rdi
    pop rbx
    mov rax, [rbx]
    mov [rdi + PHI_THREAD_CATCH], rax   ; this catch is done
    mov rsp, [rbx + 8]
    mov rbp, [rbx + 16]
    jmp [rbx + 32]

.uncaught:
    push rdi
    call phi_log_take               ; (printed whole, even with other threads logging)
    mov rdi, [rsp]
    lea rsi, [rel .prefix]
    call phi_print
    pop rdi
    lea rsi, [rdi + PHI_THREAD_ERROR + ERROR_MESSAGE]
    call phi_print
    lea rsi, [rel .newline]
    call phi_print
    mov ebx, -1
    jmp phi_exit

; rsi's text (none if rsi is 0) at rdi, up to ecx characters, then a zero
.copy:
    call .append
    mov byte [rdi], 0
    ret

; rsi's text (none if rsi is 0) at rdi, up to ecx characters (ecx counts down, rdi moves on)
.append:
    test rsi, rsi
    jz .appended
.next:
    test ecx, ecx
    jz .appended
    mov al, [rsi]
    test al, al
    jz .appended
    mov [rdi], al
    inc rsi
    inc rdi
    dec ecx
    jmp .next
.appended:
    ret

; eax in decimal at rdi, as .append writes
.number:
    sub rsp, 16
    lea rsi, [rsp + 15]
    mov byte [rsi], 0
    mov ebx, 10
.digit:
    xor edx, edx
    div ebx
    add dl, '0'
    dec rsi
    mov [rsi], dl
    test eax, eax
    jnz .digit
    call .append
    add rsp, 16
    ret

.prefix:
    db 13, 10, 'PHI: ', 0
.on_line:
    db ' on line ', 0
.in_file:
    db ' in ', 0
.newline:
    db 13, 10, 0


; ---- CPU exceptions, caught as errors (as x86_32_user/throw.asm has them): the system
; (system.asm's phi_fault_register) sends a program the CPU stopped here, with ebx = the
; kind of error and rcx = where it happened, and it's thrown like any other. When the
; stack has run out, it sends it here on the thread's spare stack, so the throw has room
; to run and the methods it gives back for have theirs left as they were
ERROR_KIND_DIVIDE equ 3                 ; ErrorKind in lib/phi/lang/error.phi
ERROR_KIND_EMPTY  equ 4
ERROR_KIND_STACK  equ 8

phi_fault_init:
    lea rax, [rel phi_fault_entry]
    jmp phi_fault_register

phi_fault_entry:
    lea rdx, [rel .refused]
    cmp ebx, ERROR_KIND_DIVIDE
    jne .not_divide
    lea rdx, [rel .divided]
.not_divide:
    cmp ebx, ERROR_KIND_EMPTY
    jne .not_empty
    lea rdx, [rel .empty]
.not_empty:
    cmp ebx, ERROR_KIND_STACK
    jne .thrown
    lea rdx, [rel .stack]
.thrown:
    mov rax, rcx                        ; the line and file of where it happened, if they're known
    call phi_line_at
    jmp phi_throw
.divided: db 'division by zero', 0
.empty:   db 'an empty object or a null pointer was used', 0
.stack:   db 'the stack ran out: calls too deep', 0
.refused: db 'memory that is not there was used, or the CPU refused an instruction', 0

; the same in C code the program called (system.asm's handler sends it here, with rcx = the
; call instruction that went into C, ebx = the kind): C's state is not to be trusted after
; it, so no catch carries on (as C# has it: a fault in native code isn't caught), and the
; error says the line of the call
phi_fault_in_c:
    lea rdx, [rel .refused]
    cmp ebx, ERROR_KIND_DIVIDE
    jne .not_divide
    lea rdx, [rel .divided]
.not_divide:
    cmp ebx, ERROR_KIND_EMPTY
    jne .not_empty
    lea rdx, [rel .empty]
.not_empty:
    cmp ebx, ERROR_KIND_STACK
    jne .stopped
    lea rdx, [rel .stack]
.stopped:
    call phi_thread_block
    mov qword [rax + PHI_THREAD_CATCH], 0   ; nothing carries on past C
    mov qword [rax + PHI_THREAD_C_CALL], 0
    mov rax, rcx
    call phi_line_at
    jmp phi_throw
.divided: db 'division by zero in C code called', 0
.empty:   db 'a null pointer was used in C code called', 0
.stack:   db 'the stack ran out in C code called', 0
.refused: db 'memory that is not there was used, or the CPU refused an instruction, in C code called', 0

; rax = an address in the program's code -> eax = the line it's on, rsi = its file's name;
; 0 and 0 when it isn't PHI code (an asm block, the runtime) or isn't known (the program's
; phi_lines: a count, then each line's address, line and file, 8 bytes each)
phi_line_at:
    push rbx
    push rcx
    push rdx
    mov rcx, [rel phi_lines]
    lea rdx, [rel phi_lines + 8]
    xor ebx, ebx                        ; the last mark at or before the address
.next:
    test rcx, rcx
    jz .found
    cmp [rdx], rax
    ja .found
    mov rbx, rdx
    add rdx, 24
    dec rcx
    jmp .next
.found:
    xor eax, eax
    xor esi, esi
    test rbx, rbx
    jz .done
    mov eax, [rbx + 8]
    test eax, eax
    jz .done                            ; (past the end of the PHI code)
    mov rsi, [rbx + 16]
.done:
    pop rdx
    pop rcx
    pop rbx
    ret

; where this file's code ends: a fault from phi_throw to here is in the throw itself (the
; handler stops the program then, where sending it here again would only stop it again)
phi_throw_end:
