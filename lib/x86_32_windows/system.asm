; provides: phi_exit phi_fault_register phi_stack_restore phi_stack_guarantee phi_read_byte OS_ReadKey Bootloader_WaitForKeyPress phi_read_char OS_KeyAvailable OS_CurrentTask OS_Arguments OS_Grow OS_FreeMemory OS_TotalMemory OS_ClearScreen
; requires: phi_flush phi_write_all phi_imports phi_thread_block phi_main_thread phi_throw phi_throw_end phi_fault_in_c
; init: phi_windows_start
;
; What a PHI OS program asks its kernel for, answered by kernel32.dll (see imports.asm
; for how its functions are called). The calls PHI OS has that Windows has no answer for
; here (the screen's cells, other PHI OS programs, sound, windows) aren't here, so using
; one is an error when the program is built. Time, files and the network are PHI now, in
; lib/phi/host/.
STD_INPUT_HANDLE equ -10
STD_OUTPUT_HANDLE equ -11
FILE_TYPE_PIPE equ 3
MEM_COMMIT    equ 0x1000
MEM_RESERVE   equ 0x2000
PAGE_READWRITE equ 4
HEAP_RESERVE  equ 0x40000000            ; 1 GB of addresses for the heap, if there's that much free
HEAP_LEAST    equ 0x8000000             ; and if not, at least 128 MB (the heap's own default limit)
ENABLE_VIRTUAL_TERMINAL_PROCESSING equ 4
ARGUMENTS_SIZE equ 1024

; Called before the program's code: keeps its command line after its own name. Windows'
; timer steps every 15.6 ms unless a program asks for less, so OS.Sleep: 1 would sleep up
; to 15 ms here and 1 ms everywhere else: the program asks for 1 ms steps, which
; timeGetTime then counts in too (GetTickCount64 still steps by 15.6). Time itself is
; lib/phi/host/time_windows.phi's, in PHI.
phi_windows_start:
    push 1
    call [phi_imp_timeBeginPeriod]
    call [phi_imp_GetCommandLineA]
    mov esi, eax
    mov ah, ' '                         ; what ends the program's name
    cmp byte [esi], '"'
    jne .name
    inc esi
    mov ah, '"'
.name:
    mov al, [esi]
    test al, al
    jz .spaces
    inc esi
    cmp al, ah
    jne .name
.spaces:
    cmp byte [esi], ' '
    je .space
    cmp byte [esi], 9
    jne .copy
.space:
    inc esi
    jmp .spaces
.copy:
    mov edi, phi_arguments
    mov ecx, ARGUMENTS_SIZE - 1
.byte:
    mov al, [esi]
    test al, al
    jz .done
    mov [edi], al
    inc esi
    inc edi
    dec ecx
    jnz .byte
.done:
    mov byte [edi], 0
    ret

; ebx = exit code
phi_exit:
    call phi_flush
    push ebx
    call [phi_imp_ExitProcess]

; eax = the next byte of standard input, or -1 at its end
phi_read_byte:
    push STD_INPUT_HANDLE
    call [phi_imp_GetStdHandle]
    push 0
    push phi_read_count
    push 1
    push phi_byte
    push eax
    call [phi_imp_ReadFile]
    test eax, eax
    jz .end
    cmp dword [phi_read_count], 1
    jne .end
    movzx eax, byte [phi_byte]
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
    mov dl, [phi_last_byte]
    mov [phi_last_byte], al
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
    push STD_INPUT_HANDLE
    call [phi_imp_GetStdHandle]
    mov ebx, eax
    push ebx
    call [phi_imp_GetFileType]
    cmp eax, FILE_TYPE_PIPE
    jne .wait
    push 0
    push phi_read_count                 ; how many bytes are waiting
    push 0
    push 0
    push 0
    push ebx
    call [phi_imp_PeekNamedPipe]
    test eax, eax
    jz .none
    cmp dword [phi_read_count], 0
    je .none
    mov eax, 1
    ret
.wait:
    push 0                              ; a console: is anything waiting? (don't wait)
    push ebx
    call [phi_imp_WaitForSingleObject]
    test eax, eax
    jnz .none
    mov eax, 1
    ret
.none:
    xor eax, eax
    ret

; -> this program's process number
OS_CurrentTask:
    call [phi_imp_GetCurrentProcessId]
    ret

; -> what came after the program's name on its command line
OS_Arguments:
    mov eax, phi_arguments
    ret

; arg: bytes -> where the new memory starts (whole pages, zeroed, right after the last
; it gave), or 0. The heap's addresses are reserved the first time, and each call commits
; the next part of them. How far the heap may grow is memory.program_heap's to say
; (Heap.most_bytes); this only reserves room for it: 1 GB, or half that and so on down to
; 128 MB if the addresses free in one piece are fewer.
OS_Grow:
    mov eax, [phi_heap_start]
    test eax, eax
    jnz .grow
    mov ecx, HEAP_RESERVE
.reserve:
    push ecx                            ; (VirtualAlloc can change ecx)
    push PAGE_READWRITE
    push MEM_RESERVE
    push ecx
    push 0
    call [phi_imp_VirtualAlloc]
    pop ecx
    test eax, eax
    jnz .reserved
    shr ecx, 1
    cmp ecx, HEAP_LEAST
    jae .reserve
    jmp .failed
.reserved:
    mov [phi_heap_start], eax
    mov [phi_heap_end], eax
    mov [phi_heap_reserved], ecx
.grow:
    mov edx, [esp + 4]
    add edx, 4095
    jc .failed
    and edx, ~4095
    mov ecx, [phi_heap_end]
    sub ecx, [phi_heap_start]
    add ecx, edx
    jc .failed
    cmp ecx, [phi_heap_reserved]
    ja .failed
    push edx
    push PAGE_READWRITE
    push MEM_COMMIT
    push edx
    push dword [phi_heap_end]
    call [phi_imp_VirtualAlloc]
    pop edx
    test eax, eax
    jz .failed
    mov eax, [phi_heap_end]
    add [phi_heap_end], edx
    ret
.failed:
    xor eax, eax
    ret

; -> all memory, in KB
OS_TotalMemory:
    mov ebx, 8                          ; ullTotalPhys
    jmp phi_memory

; -> free memory, in KB
OS_FreeMemory:
    mov ebx, 16                         ; ullAvailPhys

phi_memory:
    mov dword [phi_memory_status], 64   ; the structure's size
    push phi_memory_status
    call [phi_imp_GlobalMemoryStatusEx]
    mov eax, [phi_memory_status + ebx]
    mov edx, [phi_memory_status + ebx + 4]
    shrd eax, edx, 10
    ret

; clear the console and put the cursor at its top left
OS_ClearScreen:
    call phi_flush
    push STD_OUTPUT_HANDLE
    call [phi_imp_GetStdHandle]
    mov ebx, eax
    push phi_console_mode
    push ebx
    call [phi_imp_GetConsoleMode]
    test eax, eax
    jz .write                           ; not a console: the codes go out as they are
    mov eax, [phi_console_mode]
    or eax, ENABLE_VIRTUAL_TERMINAL_PROCESSING
    push eax
    push ebx
    call [phi_imp_SetConsoleMode]
.write:
    mov ecx, phi_clear
    mov edx, phi_clear_end - phi_clear
    jmp phi_write_all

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
phi_read_count: dd 0
phi_heap_start: dd 0
phi_heap_end: dd 0
phi_heap_reserved: dd 0
phi_console_mode: dd 0
phi_arguments: times ARGUMENTS_SIZE db 0
phi_code

; eax = where this program goes when the CPU stops it (dividing by zero, or memory that
; isn't there): throw.asm's phi_fault_entry, with ebx = the kind of error. Windows tells a
; vectored exception handler first, which changes the stopped code's registers (its
; CONTEXT) so it carries on there, as PHI OS sends a program. A stack that has run out
; has room left for the handler (phi_stack_guarantee) but not for the throw after it, which
; carries on on a spare stack (each thread has its own: threads.asm's)
phi_fault_register:
    mov [phi_fault_to], eax
    push 4                              ; PAGE_READWRITE
    push 0x3000                         ; MEM_COMMIT | MEM_RESERVE
    push SPARE_STACK
    push 0
    call [phi_imp_VirtualAlloc]
    test eax, eax
    jz .no_spare
    add eax, SPARE_STACK
    mov [phi_main_thread + THREAD_SPARE], eax
.no_spare:
    call phi_stack_guarantee
    push phi_fault_handler
    push 1                              ; before any other handler
    call [phi_imp_AddVectoredExceptionHandler]
    push phi_fault_unhandled
    call [phi_imp_SetUnhandledExceptionFilter]
    ret

; keeps room at the stack's end for Windows to call the handler when this thread's stack
; runs out (given from a copy: Windows writes the size it had before over it, which left
; 0 for every thread after the first)
phi_stack_guarantee:
    push STACK_ROOM
    push esp
    call [phi_imp_SetThreadStackGuarantee]
    add esp, 4
    ret

; after a throw of the stack running out, on its way back to the catch (on the spare
; stack): Windows took its guard off the end of the stack when it ran out, and it goes back
; on, or the next time would be past the end with no warning. It goes above the room kept
; for the handler, not at the lowest the stack has been (inside that room), where the next
; time left the handler no room at all and Windows ended the program
phi_stack_restore:
    mov eax, [fs:0xE0C]                 ; the TEB's DeallocationStack: where the stack's memory starts
    add eax, STACK_ROOM + 3 * 4096      ; the room kept, and pages to spare under it
    mov ecx, [fs:8]                     ; the TEB's StackLimit: the lowest it has used
    sub ecx, eax
    jae .commit
    xor ecx, ecx                        ; (all of it in use already)
.commit:
    add ecx, STACK_GUARD                ; from the guard up to what's in use
    push eax
    push 4                              ; PAGE_READWRITE
    push 0x1000                         ; MEM_COMMIT
    push ecx
    push eax
    call [phi_imp_VirtualAlloc]
    pop eax
    push phi_stack_room_old
    push 0x104                          ; PAGE_READWRITE | PAGE_GUARD
    push STACK_GUARD
    push eax
    call [phi_imp_VirtualProtect]
    ret

; Windows' call (stdcall: [esp + 4] = its EXCEPTION_POINTERS) -> eax = -1 to carry on in
; the changed CONTEXT, 0 to let Windows go on (and end the program, as before)
; The vectored handler takes the program's own code's; one in C it called goes to C's own
; handlers first (a C library may catch its own, as Windows' do), and to the unhandled-exception
; filter after them if none took it, which sends it to throw.asm's phi_fault_in_c: the line of
; the call, and no catch. ebx (kept) is which of the two this is, then where C was called from.
phi_fault_handler:
    xor eax, eax
    jmp phi_fault_common
phi_fault_unhandled:
    mov eax, 1
phi_fault_common:
    push ebx
    mov ebx, eax
    mov ecx, [esp + 8]
    mov edx, [ecx]                      ; the EXCEPTION_RECORD
    mov ecx, [ecx + 4]                  ; the CONTEXT
    mov eax, [ecx + CONTEXT_EIP]
    cmp eax, section..text.start
    jb .in_c
    cmp eax, section..data.start
    jb .in_phi
.in_c:
    test ebx, ebx
    jz .not_ours                        ; (C's own handlers first)
    call phi_thread_block
    mov ebx, [eax + THREAD_C_CALL]
    test ebx, ebx
    jz .not_ours                        ; (no call of the program's into C is running)
    jmp .kind
.in_phi:
    test ebx, ebx
    jnz .not_ours                       ; (the vectored handler didn't want it)
    ; stopped in the throw itself: sending it there again would only stop it again
    cmp eax, phi_throw
    jb .kind
    cmp eax, phi_throw_end
    jb .not_ours
.kind:
    mov eax, [edx]                      ; what happened
    cmp eax, 0xC0000094                 ; EXCEPTION_INT_DIVIDE_BY_ZERO
    je .divide
    cmp eax, 0xC00000FD                 ; EXCEPTION_STACK_OVERFLOW
    je .stack
    cmp eax, 0xC0000005                 ; EXCEPTION_ACCESS_VIOLATION: its address in [edx + 24]
    jne .not_ours
    ; the stack has run out too if the memory is just by the stack pointer (from 64 KB
    ; under it to 4 KB over it)
    mov eax, [edx + 24]
    sub eax, [ecx + CONTEXT_ESP]
    add eax, 65536
    cmp eax, 65536 + 4096
    jbe .stack
    mov eax, [edx + 24]
    add eax, 16                         ; just before 0 too: a call of an empty interface's
    cmp eax, 4096 + 16                  ; method reads the type table before its object
    mov eax, ERROR_ACCESS
    jae .send
    mov eax, ERROR_EMPTY
    jmp .send
.divide:
    mov eax, ERROR_DIVIDE
    jmp .send
.stack:
    call phi_thread_block
    mov eax, [eax + THREAD_SPARE]
    test eax, eax
    jz .not_ours
    mov edx, eax                        ; unless the spare stack itself has run out
    sub edx, [ecx + CONTEXT_ESP]
    cmp edx, SPARE_STACK
    jbe .not_ours
    mov [ecx + CONTEXT_ESP], eax
    mov eax, ERROR_STACK
.send:
    test ebx, ebx
    jz .to_phi
    mov [ecx + CONTEXT_EBX], eax
    mov [ecx + CONTEXT_ECX], ebx        ; the call into C, for its line
    mov dword [ecx + CONTEXT_EIP], phi_fault_in_c
    mov eax, -1                         ; EXCEPTION_CONTINUE_EXECUTION
    pop ebx
    ret 4
.to_phi:
    mov edx, [phi_fault_to]
    cmp [ecx + CONTEXT_EIP], edx
    je .not_ours                        ; the entry itself was stopped: it would only be again
    mov [ecx + CONTEXT_EBX], eax
    mov eax, [ecx + CONTEXT_EIP]
    mov [ecx + CONTEXT_ECX], eax        ; where it happened, for its line
    mov [ecx + CONTEXT_EIP], edx
    mov eax, -1                         ; EXCEPTION_CONTINUE_EXECUTION
    pop ebx
    ret 4
.not_ours:
    xor eax, eax                        ; EXCEPTION_CONTINUE_SEARCH
    pop ebx
    ret 4

ERROR_DIVIDE  equ 3                     ; ErrorKind (lib/phi/lang/error.phi)
ERROR_EMPTY   equ 4
ERROR_ACCESS  equ 5
ERROR_STACK   equ 8
SPARE_STACK   equ 16384
STACK_GUARD   equ 4096
THREAD_SPARE  equ 1020                  ; throw.asm's PHI_THREAD_SPARE
THREAD_C_CALL equ 1012                  ; throw.asm's PHI_THREAD_C_CALL
CONTEXT_ESP   equ 0xC4
CONTEXT_EBX   equ 0xA4                  ; in an x86 CONTEXT
CONTEXT_ECX   equ 0xAC
CONTEXT_EIP   equ 0xB8
STACK_ROOM    equ 32768                 ; what's kept for the handler
phi_data
align 4, db 0
phi_fault_to: dd 0
phi_stack_room_old: dd 0
phi_code
