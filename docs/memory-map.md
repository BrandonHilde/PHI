# Memory map and boot process

PHI builds two kinds of programs. Both boot from a raw disk image (`phi build`), as an
IDE hard disk in QEMU (or, for a kernel, a virtio-blk or NVMe one: `--disk`).

## 16-bit programs (`Bootloader` and `OS` classes)

The BIOS loads sector 0 and runs it in 16-bit real mode. Your `Bootloader` class *is*
that sector; `call Bootloader.JumpToSectorTwo;` loads the `OS` classes and jumps to them.

| Disk | Contents |
|---|---|
| sector 0 | the `Bootloader` class (512 bytes) |
| sector 1 … | the `OS` classes (up to 32 KB) |

| Address | Contents |
|---|---|
| `0x00000`–`0x003FF` | real-mode interrupt vector table |
| `0x00400`–`0x004FF` | BIOS data area |
| below `0x7C00` | the stack (grows down from `0x7C00`) |
| `0x07C00`–`0x07DFF` | the boot sector |
| `0x07E00`–`0x0FFFF` | the `OS` classes, code and variables |
| `0xA0000` | VGA graphics memory (mode 13h) |
| `0xB8000` | VGA text memory |

The BIOS stays available, so `log`, `ask` and the keyboard and video built-ins use it.

## 32-bit kernels (`Kernel` classes)

PHI supplies the boot sector ([lib/boot/stage1.asm](../lib/boot/stage1.asm)) and a loader
([lib/boot/stage2.asm](../lib/boot/stage2.asm)). Your `Kernel` classes start in 32-bit
protected mode with nothing else running.

| Disk | Contents |
|---|---|
| sector 0 | stage 1: loads stage 2 |
| sectors 1–8 | stage 2: the loader (4 KB) |
| sector 9 … | the kernel (up to 2,039 sectors, almost 1 MB: the partition is next) |
| sector 2048 … | a 16 MB FAT16 partition (entry 1 of the partition table in sector 0), filled from `NAME.rootfs/`; FAT32 with `--disk-mb` past 2047 |

**What happens at boot:**

1. The BIOS runs stage 1 at `0x7C00`, which loads stage 2 to `0x7E00`.
2. Stage 2, still in 16-bit mode with the BIOS available:
   - enables the A20 line (so addresses above 1 MB work)
   - loads the kernel to `0x100000` (1 MB), 32 KB at a time: the BIOS can only read into
     the first megabyte, so each piece is read to `0x10000` and copied up from there, in
     32-bit mode for the moment the copy takes
   - asks the BIOS for the memory map (`int 0x15`, E820) and the cursor position, and
     writes them to **BootInfo** at `0x9000`
   - loads a GDT with flat 4 GB code (`0x08`) and data (`0x10`) segments
   - switches to protected mode and jumps to the kernel
3. The kernel starts at `0x100000` with:
   - every segment register flat (base 0, limit 4 GB)
   - `esp` = `0x9F000`
   - `ebx` = `0x9000` (the BootInfo address)
   - interrupts disabled; before running your code, the kernel's startup sets up an
     interrupt table, remaps the interrupt controllers (IRQ n becomes vector 32 + n,
     every IRQ masked until a driver unmasks it), and enables interrupts

| Address | Contents |
|---|---|
| `0x00500`–`0x07BFF` | free (stage 1 and 2 used it as their stack); `proc.cores` copies the other cores' start routine to `0x1000` |
| `0x07C00`–`0x07DFF` | stage 1 (no longer needed) |
| `0x07E00`–`0x08DFF` | stage 2 and its GDT (the GDT is still in use) |
| `0x09000`–`0x0903F` | BootInfo |
| `0x09040`–`0x0963F` | memory map: up to 64 `MemoryRegion`s of 24 bytes |
| `0x10000`–`0x8FFFF` | free (the loader read each piece of the kernel to `0x10000`–`0x17FFF`) |
| `0x90000`–`0x9EFFF` | the kernel stack (grows down from `0x9F000`) |
| `0x9FC00`–`0x9FFFF` | BIOS extended data area (reserved) |
| `0xA0000`–`0xFFFFF` | video memory and BIOS ROM (`0xB8000` is the text screen) |
| `0x100000` … | the kernel: code, then variables from the next 4 KB boundary (including the 2 KB interrupt table) |
| after the kernel | free RAM (127 MB less the kernel on QEMU's default 128 MB machine) |

With the memory library (`memory.frames`, which `new` brings in automatically):

| Address | Contents |
|---|---|
| the first 4 KB boundary after the kernel | the frame bitmap: one bit per 4 KB of RAM (4 KB for 128 MB) |
| above that | free frames, handed out by `Frames.Alloc`: the page directory, the first page table, and the heap (a quarter of free memory, at least 8 MB, contiguous) come first |

Paging (`memory.paging`) maps each address to the same physical address. The first 4 MB
uses 4 KB pages, except page 0 (`0x0000`–`0x0FFF`), which is left unmapped so null
pointers fault. The rest of RAM uses 4 MB pages, up to 1 GB: past that are programs'
addresses, so a machine's RAM beyond 1 GB isn't used. Nothing past the end of RAM is mapped.

### BootInfo

`use boot.info;` (in [lib/phi/boot/info.phi](../lib/phi/boot/info.phi)) gives typed access:

```phi
use boot.info;

phi.Main:Kernel
{
    ptr<BootInfo> boot: Boot.info;
    log boot:0.region_count ' memory regions\n';
}
```

| Offset | Field | |
|---|---|---|
| 0 | `magic` | `0x21494850` ('PHI!') |
| 4 | `boot_drive` | BIOS drive number (0x80 = first hard disk) |
| 8 | `region_count` | entries in the memory map |
| 12 | `regions` | address of the first `MemoryRegion` (`0x9040`) |
| 16 | `cursor_row` | where the BIOS left the cursor |
| 20 | `cursor_column` | |
| 24 | `kernel_start` | `0x100000` |
| 28 | `kernel_size` | bytes, rounded up to whole sectors |

Each `MemoryRegion` is 24 bytes: `base`, `base_high`, `length`, `length_high`, `type`
(1 = usable RAM) and `attributes`.

### Programs

With `proc.process`, the kernel sets up a GDT of its own (kernel code `0x08`, kernel data
`0x10`, user code `0x1B`, user data `0x23`, the TSS `0x28`). Each program gets:

| Address | Contents |
|---|---|
| `0x00000000`–`0x3FFFFFFF` | the kernel's memory, mapped but not reachable from user mode |
| `0x40000000` … | the program's code, then its variables from the next 4 KB boundary (`NAME.BIN`, loaded as is): at most 16,695,296 bytes, the room left below the stack, its gap and its spare pages (`phi build` refuses a bigger program; up to 1.0, 4,112,384) |
| `0x40FF0000`–`0x40FFFFFF` | its 64 KB stack (`esp` starts at `0x41000000`); the first 256 bytes hold its command line (`OS.Arguments`) |
| `0x41000000` … `0xBFFFFFFF` | its heap, mapped a page at a time as it grows (`OS.Grow`, system call 37) as far as the program's limit (`Heap.Limit`: 128 MB unless it says otherwise) and the memory that's free; a page table is added for each 4 MB it reaches. (Up to 1.0 it stopped at `0x47FFFFFF`, 124 MB.) |

Everything in between, and above, is unmapped. The program's page directory copies the
kernel's and adds a page table for each 4 MB of these 16 MB that the program uses (its code
and variables, and its stack at the top); each program also has an 8 KB kernel
stack, which the TSS points the CPU at when an interrupt arrives in user mode. Up to 15
programs can exist at once.

### The disk

The partition is FAT16 with 512-byte sectors, 2 KB clusters, two FATs of 32 sectors and
a root folder of 512 entries (with `--disk-mb` past 2047, FAT32: 32 reserved sectors with its
FSInfo and copies, two FATs, the root folder a chain from cluster 2, and Windows' cluster sizes,
4 KB to 8 GB). `drivers.disk` finds it through the partition table (type 0x04, 0x06 or 0x0E for
FAT16, 0x0B or 0x0C for FAT32), and `fs.fat16` reads and writes it with the IDE driver in
`drivers.ata`.

### Output in a 32-bit kernel

There is no BIOS in protected mode, so `log` writes straight to the VGA text screen
(continuing below the BIOS's boot messages) and to COM1, through
[lib/x86_32/console.asm](../lib/x86_32/console.asm). `debug` writes to COM1 only.
