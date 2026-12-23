; provides: phi_exit phi_fault_register phi_stack_restore phi_stack_guarantee phi_read_byte OS_ReadKey Bootloader_WaitForKeyPress phi_read_char OS_KeyAvailable OS_CurrentTask OS_Arguments OS_Grow OS_FreeMemory OS_TotalMemory OS_ClearScreen
; requires: phi_flush phi_write_all phi_imports phi_thread_block phi_main_thread phi_throw phi_throw_end phi_fault_in_c
; init: phi_windows_start
;
; What a PHI OS program asks its kernel for, answered by kernel32.dll in a 64-bit Windows
; program, as x86_32_windows/system.asm does in a 32-bit one (see imports.asm for how its
; functions are called). Time, files and the network are PHI now, in lib/phi/host/.
;
; Arguments PHI pushes are 8 bytes each in 64-bit code: the first is at [rsp + 8]. Each
; call keeps rsi and rdi.
STD_INPUT_HANDLE equ -10
STD_OUTPUT_HANDLE equ -11
FILE_TYPE_PIPE equ 3
MEM_COMMIT    equ 0x1000
MEM_RESERVE   equ 0x2000
PAGE_READWRITE equ 4
HEAP_RESERVE  equ 0x400000000           ; 16 GB of addresses: a 64-bit heap has room
HEAP_AT       equ 0x500000000           ; where they start (past 4 GB, so every address must be whole)
ENABLE_VIRTUAL_TERMINAL_PROCESSING equ 4
ARGUMENTS_SIZE equ 1024

; (the same as console.asm's: whichever comes first defines it)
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

; Called before the program's code: keeps its command line after its own name. Windows'
; timer steps every 15.6 ms unless a program asks for less, so OS.Sleep: 1 would sleep up
; to 15 ms here and 1 ms everywhere else: the program asks for 1 ms steps, which
; timeGetTime then counts in too (GetTickCount64 still steps by 15.6). Time itself is
; lib/phi/host/time_windows.phi's, in PHI.
phi_windows_start:
    mov ecx, 1
    PHI_CALL timeBeginPeriod
    PHI_CALL GetCommandLineA
    mov rsi, rax
    mov ah, ' '                         ; what ends the program's name
    cmp byte [rsi], '"'
    jne .name
    inc rsi
    mov ah, '"'
.name:
    mov al, [rsi]
    test al, al
    jz .spaces
    inc rsi
    cmp al, ah
    jne .name
.spaces:
    cmp byte [rsi], ' '
    je .space
    cmp byte [rsi], 9
    jne .copy
.space:
    inc rsi
    jmp .spaces
.copy:
    lea rdi, [rel phi_arguments]
    mov ecx, ARGUMENTS_SIZE - 1
.byte:
    mov al, [rsi]
    test al, al
    jz .done
    mov [rdi], al
    inc rsi
    inc rdi
    dec ecx
    jnz .byte
.done:
    mov byte [rdi], 0
    ret

; ebx = exit code
phi_exit:
    call phi_flush
    mov ecx, ebx
    PHI_CALL ExitProcess

; eax = the next byte of standard input, or -1 at its end (keeps rsi and rdi)
phi_read_byte:
    mov ecx, STD_INPUT_HANDLE
    PHI_CALL GetStdHandle
    mov rcx, rax
    lea rdx, [rel phi_byte]
    mov r8d, 1
    lea r9, [rel phi_read_count]
    PHI_CALL ReadFile, 0
    test eax, eax
    jz .end
    cmp dword [rel phi_read_count], 1
    jne .end
    movzx eax, byte [rel phi_byte]
    ret
.end:
    mov eax, -1
    ret

; eax = the next character typed; Enter is 13, as on PHI OS (a line ending in 13 10, or
; in 10, gives one), and 0 means the input ended. A console hands a program its input a
; line at a time, so this waits for Enter.
OS_ReadKey:
Bootloader_WaitForKeyPress:
phi_read_char:
    call phi_flush
.again:
    call phi_read_byte
    mov dl, [rel phi_last_byte]
    mov [rel phi_last_byte], al
    cmp eax, 10
    jne .not_enter
    cmp dl, 13
    je .again                           ; the end of 13 10: that Enter was given already
    mov eax, 13
.not_enter:
    test eax, eax
    jns .done
    xor eax, eax
.done:
    ret

; eax = 1 if there's input waiting
OS_KeyAvailable:
    push rbx
    mov ecx, STD_INPUT_HANDLE
    PHI_CALL GetStdHandle
    mov rbx, rax
    mov rcx, rbx
    PHI_CALL GetFileType
    cmp eax, FILE_TYPE_PIPE
    jne .wait
    mov rcx, rbx
    xor edx, edx
    xor r8d, r8d
    xor r9d, r9d
    lea r10, [rel phi_read_count]       ; how many bytes are waiting
    PHI_CALL PeekNamedPipe, r10, 0
    test eax, eax
    jz .none
    cmp dword [rel phi_read_count], 0
    je .none
    jmp .some
.wait:
    mov rcx, rbx                        ; a console: is anything waiting? (don't wait)
    xor edx, edx
    PHI_CALL WaitForSingleObject
    test eax, eax
    jnz .none
.some:
    mov eax, 1
    pop rbx
    ret
.none:
    xor eax, eax
    pop rbx
    ret

; -> this program's process number
OS_CurrentTask:
    PHI_CALL GetCurrentProcessId
    ret

; -> what came after the program's name on its command line
OS_Arguments:
    lea rax, [rel phi_arguments]
    ret

; arg: bytes -> rax = where the new memory starts (whole pages, zeroed, right after the
; last it gave), or 0. The heap's addresses are reserved the first time, and each call
; commits the next part of them.
OS_Grow:
    mov rax, [rel phi_heap_start]
    test rax, rax
    jnz .grow
    mov rcx, HEAP_AT
    mov rdx, HEAP_RESERVE
    mov r8d, MEM_RESERVE
    mov r9d, PAGE_READWRITE
    PHI_CALL VirtualAlloc
    test rax, rax
    jz .failed
    mov [rel phi_heap_start], rax
    mov [rel phi_heap_end], rax
.grow:
    mov edx, [rsp + 8]
    add rdx, 4095
    and rdx, ~4095
    mov rcx, [rel phi_heap_end]
    sub rcx, [rel phi_heap_start]
    add rcx, rdx
    mov rax, HEAP_RESERVE
    cmp rcx, rax
    ja .failed
    push rdx
    push rdx                            ; (twice: the stack stays as PHI_CALL found it either way)
    mov rcx, [rel phi_heap_end]
    mov r8d, MEM_COMMIT
    mov r9d, PAGE_READWRITE
    PHI_CALL VirtualAlloc
    pop rdx
    pop rdx
    test rax, rax
    jz .failed
    mov rax, [rel phi_heap_end]
    add [rel phi_heap_end], rdx
    ret
.failed:
    xor eax, eax
    ret

; -> all memory, in KB
OS_TotalMemory:
    mov eax, 8                          ; ullTotalPhys
    jmp phi_memory

; -> free memory, in KB
OS_FreeMemory:
    mov eax, 16                         ; ullAvailPhys

phi_memory:
    push rbx
    mov ebx, eax
    mov dword [rel phi_memory_status], 64   ; the structure's size
    lea rcx, [rel phi_memory_status]
    PHI_CALL GlobalMemoryStatusEx
    lea rcx, [rel phi_memory_status]
    mov rax, [rcx + rbx]
    shr rax, 10                         ; (a u32 of KB: up to 4 TB)
    pop rbx
    ret

; clear the console and put the cursor at its top left
OS_ClearScreen:
    call phi_flush
    push rsi
    push rbx
    mov ecx, STD_OUTPUT_HANDLE
    PHI_CALL GetStdHandle
    mov rbx, rax
    mov rcx, rbx
    lea rdx, [rel phi_console_mode]
    PHI_CALL GetConsoleMode
    test eax, eax
    jz .write                           ; not a console: the codes go out as they are
    mov edx, [rel phi_console_mode]
    or edx, ENABLE_VIRTUAL_TERMINAL_PROCESSING
    mov rcx, rbx
    PHI_CALL SetConsoleMode
.write:
    lea rsi, [rel phi_clear]
    mov edx, phi_clear_end - phi_clear
    call phi_write_all
    pop rbx
    pop rsi
    ret

phi_clear: db 27, '[2J', 27, '[H'
phi_clear_end:
; (with the program's variables, a page after its code: a store to memory the CPU has run code from,
; or next to it, makes it throw away what it has ready and start again, every time: on Linux a log
; or a throw was six or seven times slower with these among the code. phi_data and phi_code: the
; generator's)
phi_data
phi_byte: db 0
phi_last_byte: db 0
align 8, db 0
phi_memory_status: times 64 db 0
phi_heap_start: dq 0
phi_heap_end: dq 0
phi_read_count: dd 0
phi_console_mode: dd 0
phi_arguments: times ARGUMENTS_SIZE db 0
phi_code

; rax = where this program goes when the CPU stops it (dividing by zero, or memory that
; isn't there): throw.asm's phi_fault_entry, with ebx = the kind of error. Windows tells a
; vectored exception handler first, which changes the stopped code's registers (its
; CONTEXT) so it carries on there, as PHI OS sends a program. A stack that has run out
; has room left for the handler (phi_stack_guarantee) but not for the throw after it, which
; carries on on a spare stack (each thread has its own: threads.asm's)
phi_fault_register:
    mov [rel phi_fault_to], rax
    xor ecx, ecx
    mov edx, SPARE_STACK
    mov r8d, 0x3000                     ; MEM_COMMIT | MEM_RESERVE
    mov r9d, 4                          ; PAGE_READWRITE
    PHI_CALL VirtualAlloc
    test rax, rax
    jz .no_spare
    add rax, SPARE_STACK
    mov [rel phi_main_thread + THREAD_SPARE], rax
.no_spare:
    call phi_stack_guarantee
    mov ecx, 1                          ; before any other handler
    lea rdx, [rel phi_fault_handler]
    PHI_CALL AddVectoredExceptionHandler
    ret

; keeps room at the stack's end for Windows to call the handler when this thread's stack
; runs out (given from a copy: Windows writes the size it had before over it, which left
; 0 for every thread after the first)
phi_stack_guarantee:
    push STACK_ROOM
    mov rcx, rsp
    PHI_CALL SetThreadStackGuarantee
    add rsp, 8
    ret

; after a throw of the stack running out, on its way back to the catch (on the spare
; stack): Windows took its guard off the end of the stack when it ran out, and it goes back
; on, or the next time would be past the end with no warning. It goes above the room kept
; for the handler, not at the lowest the stack has been (inside that room), where the next
; time left the handler no room at all and Windows ended the program
phi_stack_restore:
    push rbx
    mov rbx, [gs:0x1478]                ; the TEB's DeallocationStack: where the stack's memory starts
    add rbx, STACK_ROOM + 3 * 4096      ; the room kept, and pages to spare under it
    mov rdx, [gs:0x10]                  ; the TEB's StackLimit: the lowest it has used
    sub rdx, rbx
    jae .commit
    xor edx, edx                        ; (all of it in use already)
.commit:
    add rdx, STACK_GUARD                ; from the guard up to what's in use
    mov rcx, rbx
    mov r8d, 0x1000                     ; MEM_COMMIT
    mov r9d, 4                          ; PAGE_READWRITE
    PHI_CALL VirtualAlloc
    mov rcx, rbx
    mov edx, STACK_GUARD
    mov r8d, 0x104                      ; PAGE_READWRITE | PAGE_GUARD
    lea r9, [rel phi_stack_room_old]
    PHI_CALL VirtualProtect
    pop rbx
    ret

; Windows' call (rcx = its EXCEPTION_POINTERS) -> eax = -1 to carry on in the changed
; CONTEXT, 0 to let Windows go on (and end the program, as before); it changes only what
; a call may (rax, rcx, rdx, r8 to r11). One in C the program called goes to throw.asm's
; phi_fault_in_c: the line of the call, and no catch. (Here, not after C's own handlers as in a
; 32-bit program: 64-bit Windows finds those by unwinding each frame from tables, which PHI's
; code has none of, so one past them never reaches the thread's last handler, or the
; unhandled-exception filter, and the program ended with no word.)
phi_fault_handler:
    mov rdx, [rcx]                      ; the EXCEPTION_RECORD
    mov rcx, [rcx + 8]                  ; the CONTEXT
    ; the program's code, or C's: r11 = where C was called from, or 0 in PHI code
    xor r11d, r11d
    mov r8, [rcx + CONTEXT_RIP]
    lea r9, [rel section..text.start]
    cmp r8, r9
    jb .in_c
    lea r9, [rel section..data.start]
    cmp r8, r9
    jb .in_phi
.in_c:
    call phi_thread_block
    mov r11, [rax + THREAD_C_CALL]      ; (0, no call of the program's into C running: thrown as ever)
    jmp .kind
.in_phi:
    ; stopped in the throw itself: sending it there again would only stop it again
    lea r9, [rel phi_throw]
    cmp r8, r9
    jb .kind
    lea r9, [rel phi_throw_end]
    cmp r8, r9
    jb .not_ours
.kind:
    mov eax, [rdx]                      ; what happened
    cmp eax, 0xC0000094                 ; EXCEPTION_INT_DIVIDE_BY_ZERO
    je .divide
    cmp eax, 0xC00000FD                 ; EXCEPTION_STACK_OVERFLOW
    je .stack
    cmp eax, 0xC0000005                 ; EXCEPTION_ACCESS_VIOLATION: its address in [rdx + 40]
    jne .not_ours
    ; the stack has run out too if the memory is just by the stack pointer
    mov r8, [rdx + 40]
    mov r9, [rcx + CONTEXT_RSP]
    lea r10, [r9 + 4096]
    cmp r8, r10
    ja .memory
    lea r10, [r9 - 65536]
    cmp r8, r10
    jae .stack
.memory:
    mov rax, [rdx + 40]
    add rax, 16                         ; just before 0 too: a call of an empty interface's
    cmp rax, 4096 + 16                  ; method reads the type table before its object
    mov eax, ERROR_ACCESS
    jae .send
    mov eax, ERROR_EMPTY
    jmp .send
.divide:
    mov eax, ERROR_DIVIDE
    jmp .send
.stack:
    call phi_thread_block
    mov rax, [rax + THREAD_SPARE]
    test rax, rax
    jz .not_ours
    mov r9, [rcx + CONTEXT_RSP]
    lea r10, [rax - SPARE_STACK]
    cmp r9, r10
    jb .to_spare
    cmp r9, rax
    jbe .not_ours                       ; the spare stack itself has run out
.to_spare:
    mov [rcx + CONTEXT_RSP], rax
    mov eax, ERROR_STACK
.send:
    test r11, r11
    jz .to_phi
    mov [rcx + CONTEXT_RBX], rax
    mov [rcx + CONTEXT_RCX], r11        ; the call into C, for its line
    lea r8, [rel phi_fault_in_c]
    mov [rcx + CONTEXT_RIP], r8
    mov eax, -1                         ; EXCEPTION_CONTINUE_EXECUTION
    ret
.to_phi:
    mov r8, [rel phi_fault_to]
    cmp [rcx + CONTEXT_RIP], r8
    je .not_ours                        ; the entry itself was stopped: it would only be again
    mov [rcx + CONTEXT_RBX], rax
    mov rax, [rcx + CONTEXT_RIP]
    mov [rcx + CONTEXT_RCX], rax        ; where it happened, for its line
    mov [rcx + CONTEXT_RIP], r8
    mov eax, -1                         ; EXCEPTION_CONTINUE_EXECUTION
    ret
.not_ours:
    xor eax, eax                        ; EXCEPTION_CONTINUE_SEARCH
    ret

ERROR_DIVIDE  equ 3                     ; ErrorKind (lib/phi/lang/error.phi)
ERROR_EMPTY   equ 4
ERROR_ACCESS  equ 5
ERROR_STACK   equ 8
SPARE_STACK   equ 16384
STACK_GUARD   equ 4096
THREAD_SPARE  equ 1016                  ; throw.asm's PHI_THREAD_SPARE
THREAD_C_CALL equ 1000                  ; throw.asm's PHI_THREAD_C_CALL
CONTEXT_RBX   equ 0x90                  ; in an x64 CONTEXT
CONTEXT_RCX   equ 0x80
CONTEXT_RSP   equ 0x98
CONTEXT_RIP   equ 0xF8
STACK_ROOM    equ 32768                 ; what's kept for the handler
phi_data
align 8, db 0
phi_fault_to: dq 0
phi_stack_room_old: dd 0
phi_code
