using Phi.Cli;

const string Usage = """
    usage:
      phi check <file.phi> [--target <system>]
                                           report errors without building
      phi fmt <file.phi or folder> ... [--check]
                                           lay out each file in place: indentation by tabs, no trailing
                                           spaces, and parentheses around an expression in a call with
                                           several arguments; --check changes nothing, and fails if
                                           any file would change
      phi build <file.phi> [-o <dir>] [--target <system>]
                                           compile to a bootable disk image; with --target linux or
                                           windows, a program (phi.Name:Program) becomes an ordinary
                                           executable for that system instead (NAME, or NAME.exe);
                                           linux64 and windows64 are 64-bit ones (an assembly block
                                           needs an x64. version of itself there);
                                           with --library, a library (phi.Name:Library): NAME.philib, next
                                           to the file or in -o, for each system it builds for (or only
                                           --target's), which another program includes with use NAME;
                                           without this file or any of its source
                                           --x86-64-v2: for CPUs with x86-64-v2 (since about 2009-2011),
                                           whose vec code is shorter; an older one says so and stops
                                           --app (with --target macos): a Mac app, NAME.app, that the
                                       Finder opens with a double click (its id org.phi.NAME)
                                       --stack small|normal|large|huge (or bytes): the main stack a
                                           Windows program reserves (1 MB unless it says); Linux uses
                                           the system's, and a thread's is Threads.Start's StackSize
      phi run  <file.phi> [--debug] [--keep-disk] [--disk-mb <MB>] [--memory <MB>] [--cores <n>] [--target <system>] [-- <arguments>]
                                           build, then boot it in QEMU (serial output prints here);
                                           --target windows or windows64 with --debug (on build too)
                                           writes a NAME.pdb, so a debugger steps through its PHI lines;
                                           with --target, run the executable here (a Linux one under
                                           WSL on Windows), with the arguments after --;
                                           --keep-disk keeps the files a kernel saved for next time
                                           (programs from the rootfs are updated on it; on build
                                           too, which makes or updates that disk, NAME.kept.img,
                                           for whoever starts QEMU themselves),
                                           --disk-mb makes a kernel's disk bigger than 16 MB: FAT16 up to 2047,
                                           FAT32 past it, up to 131071 (on build too; a kept disk keeps its own size),
                                           --memory gives the machine more (or less) than 128 MB, up to 1024;
                                           with NAME.machines next to it, it and the machines listed there
                                           boot together on one network, each in a window;
                                           --nic virtio gives the machine a virtio-net card (not an RTL8139),
                                           --disk virtio or nvme a virtio-blk or NVMe disk (not an IDE one)
      phi test  [dir|file.phi] [-f <name>] [--timeout <sec>] [--input <file>] [--contains <file>] [--keep-output]
                [--memory <MB>] [--cores <n>] [--target <system>] [--no-retry] [--debug-builds] [--apart]
                                           boot each test headless and compare its serial
                                           output with NAME.expected (default dir: tests/);
                                           tests that can also run as Linux and Windows programs do,
                                           where this computer can run them; --target linux (or
                                           windows) runs only those, without QEMU;
                                           --input scripts the input instead of NAME.input,
                                           --contains checks for the lines of a file instead of NAME.expected,
                                           --keep-output saves NAME.actual even when it passes;
                                           the tests of a folder that can share a program run as one for each
                                           system first, and what passes there has passed; the rest (and
                                           every test, with --apart) are each built and run alone;
                                           a test that fails runs once more, and one that passes then is
                                           listed at the end (--no-retry: no second run; --debug-builds:
                                           Windows programs as --debug makes them, to see they do the same); one that runs
                                           out of time says where each thread (or CPU) was
      phi test  --bench [-f <name>] [--save-bench] [--tolerance <percent>]
                                           run the benchmarks (tests/bench_NAME.phi) counting instructions,
                                           and fail one whose counts are more than the tolerance
                                           (default 2%) over the ones saved in NAME.bench;
                                           --save-bench saves the new counts instead
      phi compare [dir] [-f <name>] [--runs <n>] [--save <file.md>] [--check <file.md>] [--tolerance <percent>] [--varies] [-- <arguments>]
                                           how fast PHI is beside C and C#: each benchmark in dir (default
                                           bench/) is one program written as NAME.phi, NAME.c and NAME.cs;
                                           each is built for this computer (PHI in 64 and 32 bits, C with
                                           -O2 and -O0, C# as a Release build) and run --runs times
                                           (default 5), and the best times are listed with PHI's over each
                                           of the others'; one that prints something else than PHI's fails;
                                           --save writes the tables to a Markdown file; --check FILE fails
                                           a benchmark whose time over gcc -O2's or C#'s is more than
                                           --tolerance percent (default 10) over the same ratio in FILE
                                           (a file --save wrote, such as bench/RESULTS.md)
      phi profile <file.phi> [--input <file>] [--seconds <n>] [--top <n>] [--memory <MB>]
                                           boot it in QEMU, sampling where the CPU is, and list the PHI
                                           lines and methods that took the most time; with a window
                                           until you close it, or headless with --input (until the
                                           script ends) or --seconds
      phi profile <file.phi> --target linux|linux64 [--top <n>] [-- <arguments>]
                                           build it as a Linux program that notes where it is for each
                                           millisecond of CPU time it uses, run it here, and list the
                                           lines and methods that took the most when it ends
      phi load <file.phi> [--connections <n>] [--seconds <n>] [--port <n>] [--client <file.phi>] [--root <file.der> --host <name>] [--nic <card>] [--profile] [--target <system>]
                                           boot a server with load-client kernels on one network, which
                                           open n TCP connections to it (default 100, to port 4001), log
                                           each in, and have each say a line a second for the run (default
                                           30 s), checking every answer comes back in order (the mmo
                                           sample's lobby); --client uses another load-client kernel (such
                                           as samples/mmo/load_players.phi, n players in the mmo world);
                                           a server that reports its tick fails if a tick was late;
                                           --root and --host make each connection TLS, checking the server's
                                           certificate is for that host and goes back to that root (DER);
                                           --profile samples where the server's time goes;
                                           --target linux (or windows) runs a server program (such as
                                           samples/mmo/server.rootfs/world.phi) and the clients as
                                           programs on this computer instead
      phi fuzz code [--count <n>] [--seed <n>] [--target <system>] [-o <dir>] [--keep] [--one-way]
                                           write random programs, each with what it must print worked
                                           out as it's written, build them for the systems this computer
                                           runs (or only --target's) and compare: a difference is a bug in
                                           the code generator. 100 programs unless --count says; the same
                                           --seed makes the same programs. One that comes out wrong is
                                           kept in fuzz-failures (or -o's folder); --keep keeps them all.
                                           Each is built two ways for a system, as PHI builds it and as
                                           the plainest code (the generator alone on x86, the optimiser's
                                           steps left out on ARM); --one-way builds it the first way only
      phi fuzz numbers [--count <n>] [--seed <n>] [--target <system>] [-o <dir>] [--keep] [--one-way]
                                           the same, with programs of 64-bit and floating point numbers:
                                           i64s, u64s and f64s in variables, fields and arrays, math among
                                           them and with ints and u32s, shifts, casts, comparisons and calls;
                                           an f64 is compared by its 64 bits
      phi fuzz objects [--count <n>] [--seed <n>] [--target <system>] [-o <dir>] [--keep] [--one-way] [--trace]
                                           the same, with programs of what PHI allocates and frees itself:
                                           objects, text and arrays that grow, structs that hold them and
                                           structs that take types, copied, handed over, added to and from
                                           themselves, lent to methods and given back. Each also runs on
                                           the checking heap, where memory used after it's freed stops it,
                                           and says whether any was left behind. --trace prints every
                                           variable after every statement, to find the one that went wrong
      phi fuzz parsers [--count <n>] [--seed <n>] [--target <system>] [-o <dir>] [--keep]
                                           programs that give PHI's own parsers what others could send:
                                           DNS answers, certificates, TLS 1.3 messages and records, and
                                           HTTP replies, each a real one with lengths and bytes changed,
                                           on the checking heap, where reading past what was given stops
                                           it. Each prints which input it's on: the one it stopped at, or
                                           never finished, is the one before the first line missing
      phi serve <dir> [--https] [--port <n>]
                                           serve a folder over HTTP (or HTTPS) on this computer;
                                           a kernel in QEMU reaches it at 10.0.2.2
      phi lsp                              the language server, for an editor: errors as you type, going
                                           to a definition and completing names, over standard input and
                                           output (PHI-VSCODE is the extension for VS Code)
      phi vendor                           the C libraries that come with PHI (the vendor folder), each
                                           used whole from one line: use vendor.raylib;
      --assembler nasm|clang|phi|both      with any command that builds: what makes its machine code. nasm
                                           is for x86 and clang for ARM; phi is PHI's own (phiasm, beside phi
                                           or on the PATH), which makes the same bytes; both runs the two and
                                           fails if they differ. PHI_ASSEMBLER sets it without typing it
      phi --version                        which PHI this is, and which compiled libraries it loads
    """;

// how much over its baseline (in percent) a benchmark's count may be: -icount makes the counts
// almost the same every run, so a small change is a real one
const double DefaultTolerance = 2;

try
{
    return Execute(args);
}
catch (ToolNotFoundException e)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 2;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    // a file phi reads or writes that the system won't let it (a full disk, an antivirus program's
    // hold on it, a folder it can't write in): the reason, not a stack trace
    Console.Error.WriteLine("error: " + e.Message);
    return 2;
}

// The usage's entries for one command: each starts "  phi NAME" and runs to the next that starts so.
static string UsageOf(string command)
{
    var lines = new List<string>();
    bool inside = false;
    foreach (string line in Usage.Split('\n'))
    {
        string text = line.TrimEnd('\r');
        if (text.StartsWith("  phi ")) inside = text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var name, ..] && name == command;
        else if (!text.StartsWith("   ")) inside = false;
        if (inside) lines.Add(text);
    }
    return string.Join("\n", lines);
}

static int Execute(string[] args)
{
    if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
    {
        Console.WriteLine(Usage);
        return args.Length == 0 ? 1 : 0;
    }

    if (args[0] is "--version" or "-v" or "version")
    {
        Console.WriteLine($"phi {Phi.Compiler.PhiCompiler.Version}");
        Console.WriteLine($"compiled libraries (.philib): version {Phi.Compiler.Libraries.CompiledLibrary.AbiVersion}");
        return 0;
    }

    string command = args[0];
    var rest = args.Skip(1).ToList();

    // phi run x.phi --target linux -- a b: what follows -- is the program's command line
    var programArguments = new List<string>();
    int dashes = rest.IndexOf("--");
    if (dashes >= 0)
    {
        programArguments = rest.Skip(dashes + 1).ToList();
        rest = rest.Take(dashes).ToList();
    }

    // phi test --help: what the usage says of that command (and all of it, if that's nothing)
    if (rest.Contains("--help") || rest.Contains("-h"))
    {
        string about = UsageOf(command);
        Console.WriteLine(about.Length > 0 ? "usage:\n" + about : Usage);
        return 0;
    }

    string? Option(string name)
    {
        int i = rest.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= rest.Count) throw new ArgumentException($"{name} needs a value");
        string value = rest[i + 1];
        rest.RemoveRange(i, 2);
        return value;
    }

    bool Flag(string name) => rest.Remove(name);

    Phi.Compiler.Host TargetOption()
    {
        string? target = Option("--target");
        if (target == null) return Phi.Compiler.Host.PhiOS;
        return Phi.Compiler.Hosts.Parse(target)
               ?? throw new ArgumentException("--target takes the system: " + string.Join(", ", Phi.Compiler.Hosts.Names));
    }

    /// <summary>
    /// --stack: the main stack's size, by one of lang.stack's StackSize names (small, normal,
    /// large, huge) or in bytes. A Windows program reserves it (rounded up to 64 KB, the most
    /// Windows hands out at once); Linux gives a program's main stack the system's (ulimit -s),
    /// as for a C program, and PHI OS its own 64 KB, which says so. 0 when it isn't given.
    /// </summary>
    int StackOption(Phi.Compiler.Host host)
    {
        string? given = Option("--stack");
        if (given == null) return 0;
        long bytes = given.ToLowerInvariant() switch
        {
            "small" => 16384,
            "normal" => 65536,
            "large" => 1048576,
            "huge" => 8388608,
            _ => long.TryParse(given, out long n) ? n : -1,
        };
        if (bytes == 16384)
            throw new ArgumentException("--stack small is 16 KB, less than the 64 KB a Windows program starts with: a main stack is normal (64 KB) or more; small is for threads");
        if (bytes < 65536 || bytes > 1L << 30)
            throw new ArgumentException("--stack takes normal, large or huge (lang.stack's StackSize), or bytes from 65536 to 1073741824");
        if (!Phi.Compiler.Hosts.IsWindows(host))
            Console.Error.WriteLine(host == Phi.Compiler.Host.PhiOS
                ? "warning: --stack is for a Windows program: a program on PHI OS has the 64 KB its kernel gives it (for more, start the work as a thread with a bigger StackSize)"
                : "warning: --stack is for a Windows program: Linux gives a program's main stack the system's (ulimit -s, usually 8 MB), as for a C program");
        return (int)((bytes + 0xFFFF) / 0x10000 * 0x10000);
    }

    void DiskSizeOption()
    {
        string? disk = Option("--disk-mb");
        if (disk == null) return;
        if (!int.TryParse(disk, out int mb) || mb < FatImage.MinMegabytes || mb > FatImage.MaxMegabytes32)
            throw new ArgumentException($"--disk-mb takes the size of a kernel's disk in MB, from {FatImage.MinMegabytes} to {FatImage.MaxMegabytes32} " +
                                        $"(FAT16 up to {FatImage.MaxMegabytes}, FAT32 past it; an IDE disk's sectors reach 128 GB)");
        Builder.DiskMegabytes = mb;
    }

    void MemoryOption()
    {
        string? memory = Option("--memory");
        if (memory == null) return;
        if (!int.TryParse(memory, out int mb) || mb < 32 || mb > Qemu.MaxMemoryMb)
            throw new ArgumentException($"--memory takes the machine's memory in MB, from 32 to {Qemu.MaxMemoryMb}");
        Qemu.MemoryMb = mb;
    }

    void CoresOption()
    {
        string? cores = Option("--cores");
        if (cores == null) return;
        if (!int.TryParse(cores, out int n) || n < 1 || n > 8)
            throw new ArgumentException("--cores takes how many cores the machine has, from 1 to 8");
        Qemu.Cores = n;
    }

    void NicOption()
    {
        string? nic = Option("--nic");
        if (nic == null) return;
        if (!Qemu.NetworkCards.Contains(nic))
            throw new ArgumentException("--nic takes the network card: " + string.Join(" or ", Qemu.NetworkCards));
        Qemu.NetworkCard = nic;
        TestRunner.NicChosen = true;
    }

    void DiskOption()
    {
        string? disk = Option("--disk");
        if (disk == null) return;
        if (!Qemu.DiskKinds.Contains(disk))
            throw new ArgumentException("--disk takes the kind of disk: " + string.Join(" or ", Qemu.DiskKinds));
        Qemu.DiskKind = disk;
        TestRunner.DiskChosen = true;
    }

    try
    {
        // for any command that builds something
        if (Option("--assembler") is string assembler)
            Toolchain.Assembler = Toolchain.ParseAssembler(assembler, "--assembler");
        else if (Environment.GetEnvironmentVariable("PHI_ASSEMBLER") is { Length: > 0 } usual)
            Toolchain.Assembler = Toolchain.ParseAssembler(usual, "PHI_ASSEMBLER");

        switch (command)
        {
            case "build":
            case "run":
            {
                string? outDir = Option("-o");
                bool debug = Flag("--debug");
                bool keepDisk = Flag("--keep-disk");
                bool asLibrary = Flag("--library");
                bool targetGiven = args.Contains("--target");
                Phi.Compiler.Host host = TargetOption();
                int stack = StackOption(host);
                bool v2 = Flag("--x86-64-v2");
                bool app = Flag("--app");
                if (app && host != Phi.Compiler.Host.MacOS)
                    throw new ArgumentException("--app makes a Mac app (NAME.app): it's for a macOS program (--target macos)");
                if (v2 && !(host == Phi.Compiler.Host.Linux64 || host == Phi.Compiler.Host.Windows64))
                    throw new ArgumentException("--x86-64-v2 is for a 64-bit program (--target linux64 or windows64)");
                MemoryOption();
                CoresOption();
                NicOption();
                DiskOption();
                DiskSizeOption();
                if (rest.Count != 1) throw new ArgumentException($"{command} needs exactly one .phi file");
                if (programArguments.Count > 0 && host == Phi.Compiler.Host.PhiOS)
                    throw new ArgumentException("arguments after -- are for a program built with --target linux or windows");

                string file = Path.GetFullPath(rest[0]);

                if (asLibrary)
                {
                    if (command == "run") throw new ArgumentException("a library doesn't run by itself: build it (phi build NAME.phi --library), and use it from a program");
                    LibraryBuildResult library = Builder.BuildLibrary(file, outDir ?? Path.GetDirectoryName(file)!, targetGiven ? host : null);
                    foreach (string w in library.Warnings) Console.Error.WriteLine(w.Contains(": warning:") ? w : "warning: " + w);
                    foreach (string e in library.Errors) Console.Error.WriteLine(e.Contains(": error:") ? e : "error: " + e);
                    if (!library.Success) return 1;
                    Console.WriteLine($"built the library {Path.GetRelativePath(Environment.CurrentDirectory, library.LibraryPath)} for {string.Join(", ", library.Built)}");
                    foreach (var (system, why) in library.Skipped)
                        Console.WriteLine($"  not for {system}: {why}");
                    return 0;
                }

                outDir ??= Path.Combine(Builder.BuildHome(file), "build", Path.GetFileNameWithoutExtension(file));

                if (host != Phi.Compiler.Host.PhiOS)
                {
                    if (debug && !Phi.Compiler.Hosts.IsWindows(host) && host != Phi.Compiler.Host.MacOS) Console.Error.WriteLine("warning: --debug makes a .pdb, for Windows, or a .dSYM, for macOS; a Linux program has no debug information yet");
                    BuildResult hosted = Builder.Build(file, outDir, host: host, debug: debug, stack: stack, v2: v2, app: app);
                    foreach (string w in hosted.Warnings) Console.Error.WriteLine(w.Contains(": warning:") ? w : "warning: " + w);
                    foreach (string e in hosted.Errors) Console.Error.WriteLine(e.Contains(": error:") ? e : "error: " + e);
                    if (!hosted.Success) return 1;
                    if (command != "run")
                    {
                        Console.WriteLine(hosted.AppPath != null
                            ? $"built the Mac app {Path.GetRelativePath(Environment.CurrentDirectory, hosted.AppPath)} (open it, or double-click it in the Finder)"
                            : $"built the {Phi.Compiler.Hosts.Name(host)} program {Path.GetRelativePath(Environment.CurrentDirectory, hosted.ExecutablePath!)}");
                        return 0;
                    }
                    if (!HostRunner.CanRun(host, out string why)) throw new ArgumentException(why);
                    return HostRunner.RunInteractive(hosted.ExecutablePath!, host, programArguments);
                }

                // NAME.machines: the program and the machines it lists, on one network
                if (NetworkMachines.ManifestFor(file) is string manifest)
                    return RunMachines(file, manifest, command == "run");

                BuildResult build = Builder.Build(file, outDir);
                // compiler diagnostics already say "file:line:col: error:"; other problems get the prefix
                foreach (string w in build.Warnings) Console.Error.WriteLine(w.Contains(": warning:") ? w : "warning: " + w);
                foreach (string e in build.Errors) Console.Error.WriteLine(e.Contains(": error:") ? e : "error: " + e);
                if (!build.Success) return 1;

                if (build.IsProgram)
                {
                    Console.WriteLine($"built the program {Path.GetRelativePath(Environment.CurrentDirectory, build.ProgramPath)} " +
                                      "(programs run inside a kernel: put the .phi file in a kernel's rootfs folder, " +
                                      "or build it with --target linux or windows)");
                    if (command == "run")
                    {
                        Console.Error.WriteLine("error: a user program can't boot by itself; run a kernel whose rootfs has it, " +
                                                "or run it here with --target linux or windows");
                        return 1;
                    }
                    return 0;
                }

                Console.WriteLine($"built {Path.GetRelativePath(Environment.CurrentDirectory, build.ImagePath)}");

                // (build --keep-disk makes or brings up to date the kept disk too, for whoever starts
                // QEMU themselves)
                if (command != "run" && !keepDisk) return 0;

                string image = build.ImagePath;
                if (keepDisk)
                {
                    var refreshed = new List<string>();
                    var diskErrors = new List<string>();
                    image = Builder.KeepDisk(build.ImagePath, out bool fresh, refreshed, diskErrors);
                    foreach (string e in diskErrors) Console.Error.WriteLine("error: " + e);
                    if (diskErrors.Count > 0) return 1;
                    Console.WriteLine(fresh
                        ? $"made a disk that keeps its files between runs: {Path.GetRelativePath(Environment.CurrentDirectory, image)}"
                        : command == "run"
                            ? $"booting the kept disk {Path.GetRelativePath(Environment.CurrentDirectory, image)} with the new kernel (delete it to start again)"
                            : $"the kept disk {Path.GetRelativePath(Environment.CurrentDirectory, image)} has the new kernel (delete it to start again)");
                    if (refreshed.Count > 0) Console.WriteLine("updated programs on it: " + string.Join(" ", refreshed));
                    if (command != "run") return 0;
                }
                else
                {
                    // a fresh disk every run: say so when the kernel saved something on it
                    byte[] before = HashFile(image);
                    int code = Qemu.RunInteractive(image, debug);
                    if (!HashFile(image).SequenceEqual(before))
                        Console.WriteLine("note: the kernel changed its disk, and the next phi run starts from a fresh one; " +
                                          "use phi run --keep-disk to keep what it saved");
                    return code;
                }
                return Qemu.RunInteractive(image, debug);
            }

            case "check":
            {
                Phi.Compiler.Host? host = Option("--target") is string system
                    ? Phi.Compiler.Hosts.Parse(system) ?? throw new ArgumentException("--target takes the system: " + string.Join(", ", Phi.Compiler.Hosts.Names))
                    : null;
                if (rest.Count != 1) throw new ArgumentException("check needs exactly one .phi file");
                if (!File.Exists(rest[0])) throw new ArgumentException($"file not found: {rest[0]}");

                var compiled = new SourceChecker(host).Check(rest[0], File.ReadAllText(rest[0]));
                foreach (var d in compiled.Diagnostics) Console.Error.WriteLine(d);
                if (compiled.Success) Console.WriteLine($"{rest[0]}: no errors");
                return compiled.Success ? 0 : 1;
            }

            case "vendor":
            {
                if (Phi.Compiler.PhiCompiler.VendorFolder is not string folder)
                {
                    Console.Error.WriteLine("error: there's no vendor folder beside phi (a release has one; PHI_VENDOR names another)");
                    return 1;
                }
                Console.WriteLine($"the C libraries in {folder}:");
                Console.WriteLine();
                foreach (string package in Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.Ordinal))
                {
                    string file = Path.Combine(package, "package.json");
                    if (!File.Exists(file)) continue;
                    using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                    var root = json.RootElement;
                    string name = root.GetProperty("name").GetString() ?? "";
                    var bindings = root.GetProperty("bindings");
                    var modules = bindings.ValueKind == System.Text.Json.JsonValueKind.Array ? bindings.EnumerateArray().ToList() : new() { bindings };
                    var uses = modules.Select(m => (Use: "use vendor." + name + (m.TryGetProperty("output", out var o) ? "." + Path.GetFileNameWithoutExtension(o.GetString()) : "") + ";",
                                                    Alias: m.GetProperty("alias").GetString() + ".")).ToList();
                    // (a library whose own files weren't fetched is there to read, not yet to build with)
                    bool fetched = root.TryGetProperty("system", out _) || !root.TryGetProperty("downloads", out _) && !root.TryGetProperty("build", out _)
                                   || new[] { "windows64", "windows", "macos", "linux64" }.Any(s => Directory.Exists(Path.Combine(package, s)));
                    Console.WriteLine($"  {name} {root.GetProperty("version").GetString()}" + (fetched ? "" : "   (its files aren't here: python3 vendor/fetch.py)"));
                    Console.WriteLine($"      {root.GetProperty("about").GetString()}");
                    foreach (var (use, alias) in uses) Console.WriteLine($"      {use,-28} called as {alias}");
                }
                Console.WriteLine();
                Console.WriteLine("Each folder's README has an example; vendor/README says how a C library reads in PHI.");
                return 0;
            }

            case "fmt":
                return Formatting.Run(rest, Flag("--check"));

            case "test":
            {
                string? filter = Option("-f");
                string? timeout = Option("--timeout");
                string? input = Option("--input");
                string? contains = Option("--contains");
                bool keepOutput = Flag("--keep-output");
                TestRunner.Retry = !Flag("--no-retry");
                TestRunner.Apart = Flag("--apart");
                TestRunner.DebugBuilds = Flag("--debug-builds");
                bool saveBench = Flag("--save-bench");
                bool bench = Flag("--bench") || saveBench;
                string? tolerance = Option("--tolerance");
                string? onlyTarget = Option("--target");
                MemoryOption();
                CoresOption();
                NicOption();
                DiskOption();
                DiskSizeOption();
                if (input != null && !File.Exists(input)) throw new ArgumentException($"file not found: {input}");
                if (contains != null && !File.Exists(contains)) throw new ArgumentException($"file not found: {contains}");
                double percent = DefaultTolerance;
                if (tolerance != null && (!double.TryParse(tolerance, out percent) || percent < 0))
                    throw new ArgumentException("--tolerance takes a percentage, such as 5");
                if (onlyTarget != null)
                {
                    TestRunner.Only = Phi.Compiler.Hosts.Parse(onlyTarget)
                                      ?? throw new ArgumentException("--target takes the system: " + string.Join(", ", Phi.Compiler.Hosts.Names));
                    if (TestRunner.Only != Phi.Compiler.Host.PhiOS && !HostRunner.CanRun(TestRunner.Only.Value, out string why))
                        throw new ArgumentException(why);
                }
                string target = rest.Count > 0 ? rest[0] : FindTestsDir();
                if (!File.Exists(target) && !Directory.Exists(target))
                    throw new ArgumentException($"no file or folder {target} (to run one test by name: phi test -f {Path.GetFileNameWithoutExtension(target)})");
                // with no folder given, the samples that have tests run too
                List<string>? samples = rest.Count > 0 ? null
                    : TestRunner.SampleTests(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, "samples"));
                return TestRunner.Run(target, filter, TimeSpan.FromSeconds(timeout != null ? double.Parse(timeout) : 10),
                                      input != null ? Path.GetFullPath(input) : null, keepOutput,
                                      contains != null ? Path.GetFullPath(contains) : null,
                                      bench ? new BenchOptions(saveBench, percent) : null, samples);
            }

            case "compare":
            {
                string? filter = Option("-f");
                string? count = Option("--runs");
                string? save = Option("--save");
                string? check = Option("--check");
                string? tolerance = Option("--tolerance");
                bool varies = Flag("--varies");
                int runs = 5;
                if (count != null && (!int.TryParse(count, out runs) || runs < 1 || runs > 100))
                    throw new ArgumentException("--runs takes how many times each program is run, from 1 to 100");
                double percent = 10;
                if (tolerance != null && (!double.TryParse(tolerance, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out percent) || percent < 0))
                    throw new ArgumentException("--tolerance takes a percent, like --tolerance 10");
                string dir = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FindTestsDir()))!, "bench");
                return Compare.Run(dir, filter, runs, save, programArguments, varies, check, percent);
            }

            case "profile":
            {
                string? input = Option("--input");
                string? seconds = Option("--seconds");
                string? top = Option("--top");
                // a program on this computer, not a kernel in QEMU: it runs as phi run --target would
                if (rest.Contains("--target"))
                {
                    Phi.Compiler.Host target = TargetOption();
                    if (rest.Count != 1) throw new ArgumentException("profile needs exactly one .phi file");
                    if (input != null || seconds != null) throw new ArgumentException("--input and --seconds are for a kernel in QEMU; a program with --target runs until it ends");
                    int most = 15;
                    if (top != null && (!int.TryParse(top, out most) || most < 1)) throw new ArgumentException("--top takes a number of lines");
                    return Profiler.RunHost(rest[0], target, most, programArguments);
                }
                MemoryOption();
                CoresOption();
                NicOption();
                DiskOption();
                if (rest.Count != 1) throw new ArgumentException("profile needs exactly one .phi file");
                if (input != null && !File.Exists(input)) throw new ArgumentException($"file not found: {input}");
                double? time = null;
                if (seconds != null)
                {
                    if (!double.TryParse(seconds, out double s) || s <= 0) throw new ArgumentException("--seconds takes a number of seconds");
                    time = s;
                }
                int lines = 15;
                if (top != null && (!int.TryParse(top, out lines) || lines < 1)) throw new ArgumentException("--top takes a number of lines");
                return Profiler.Run(rest[0], input != null ? Path.GetFullPath(input) : null, time, lines);
            }

            case "load":
            {
                string? count = Option("--connections");
                string? seconds = Option("--seconds");
                string? port = Option("--port");
                string? client = Option("--client");
                string? root = Option("--root");
                string? host = Option("--host");
                string? onLoad = Option("--target");
                bool profile = Flag("--profile");
                MemoryOption();
                CoresOption();
                NicOption();
                DiskOption();
                if (rest.Count != 1) throw new ArgumentException("load needs exactly one .phi file");
                if (client != null && !File.Exists(client)) throw new ArgumentException($"file not found: {client}");
                int n = 100, s = 30, p = 4001;
                if (count != null && (!int.TryParse(count, out n) || n < 1 || n > 1000))
                    throw new ArgumentException("--connections takes a number from 1 to 1000");
                if (seconds != null && (!int.TryParse(seconds, out s) || s < 1))
                    throw new ArgumentException("--seconds takes a number of seconds");
                if (port != null && (!int.TryParse(port, out p) || p < 1 || p > 65535))
                    throw new ArgumentException("--port takes the server's TCP port");
                if (root != null && !File.Exists(root)) throw new ArgumentException($"file not found: {root}");
                if ((root == null) != (host == null)) throw new ArgumentException("--root and --host go together: the root to trust, and the name the server's certificate is for");
                Phi.Compiler.Host target = Phi.Compiler.Host.PhiOS;
                if (onLoad != null)
                    target = Phi.Compiler.Hosts.Parse(onLoad) ?? throw new ArgumentException("--target takes the system: " + string.Join(", ", Phi.Compiler.Hosts.Names));
                if (profile && target != Phi.Compiler.Host.PhiOS) throw new ArgumentException("--profile samples a kernel in QEMU, so it goes without --target");
                return LoadTester.Run(rest[0], n, s, p, profile, client, root, host, target);
            }

            case "lsp":
                return new LanguageServer(Console.OpenStandardInput(), Console.OpenStandardOutput(), Console.Error).Run();

            case "fuzz":
            {
                if (rest.Count < 1 || rest[0] is not ("code" or "numbers" or "objects" or "parsers")) throw new ArgumentException("fuzz takes what to fuzz: code, numbers, objects or parsers");
                string what = rest[0];
                rest.RemoveAt(0);
                string? count = Option("--count");
                string? seed = Option("--seed");
                string? only = Option("--target");
                string keep = Option("-o") ?? "fuzz-failures";
                bool keepAll = Flag("--keep");
                bool trace = what == "objects" && Flag("--trace");
                bool oneWay = Flag("--one-way");
                if (rest.Count != 0) throw new ArgumentException($"fuzz {what} doesn't take '{rest[0]}'");

                var hosts = new List<Phi.Compiler.Host>();
                if (only != null)
                {
                    Phi.Compiler.Host host = Phi.Compiler.Hosts.Parse(only)
                        ?? throw new ArgumentException("--target takes the system: " + string.Join(", ", Phi.Compiler.Hosts.Names));
                    if (!HostRunner.CanRun(host, out string why)) throw new ArgumentException($"this computer can't run {Phi.Compiler.Hosts.Name(host)} programs: {why}");
                    hosts.Add(host);
                }
                else
                {
                    foreach (Phi.Compiler.Host host in new[] { Phi.Compiler.Host.Linux, Phi.Compiler.Host.Linux64, Phi.Compiler.Host.Windows, Phi.Compiler.Host.Windows64, Phi.Compiler.Host.MacOS })
                        if (HostRunner.CanRun(host, out _)) hosts.Add(host);
                }
                if (hosts.Count == 0) throw new ArgumentException("this computer can't run Linux, Windows or macOS programs");

                var options = new CodeFuzzer.Options(
                    Count: count != null ? int.Parse(count) : 100,
                    Seed: seed != null ? int.Parse(seed) : Environment.TickCount,
                    Hosts: hosts, KeepFolder: keep, KeepAll: keepAll, OneWay: oneWay);
                Console.WriteLine($"seed {options.Seed}");
                Func<int, CodeFuzzer.Case?> make = what switch
                {
                    "numbers" => NumberFuzzer.Make,
                    "objects" => seed => ObjectFuzzer.Make(seed, trace),
                    "parsers" => ParserFuzzer.Make,
                    _ => CodeFuzzer.Make,
                };
                return CodeFuzzer.Run(options, Console.Out, make) == 0 ? 0 : 1;
            }

            case "serve":
            {
                bool https = Flag("--https");
                string? port = Option("--port");
                if (rest.Count != 1) throw new ArgumentException("serve needs exactly one folder");
                if (!Directory.Exists(rest[0])) throw new ArgumentException($"folder not found: {rest[0]}");

                using var server = new WebServer(rest[0], https, port != null ? int.Parse(port) : 0);
                string scheme = https ? "https" : "http";
                Console.WriteLine($"serving {rest[0]} at {scheme}://localhost:{server.Port}/ " +
                                  $"(from QEMU: {scheme}://10.0.2.2:{server.Port}/); press Enter to stop");
                Console.ReadLine();
                return 0;
            }

            default:
                throw new ArgumentException($"unknown command '{command}'");
        }
    }
    catch (ArgumentException e)
    {
        Console.Error.WriteLine("error: " + e.Message);
        Console.Error.WriteLine(Usage);
        return 1;
    }
}

// builds a program with NAME.machines and the machines it lists; with run, boots them all on
// one network, each in a window of its own (machine 1's serial output comes here, the others'
// goes to serial.txt in their build folders)
static int RunMachines(string file, string manifest, bool run)
{
    var errors = new List<string>();
    var warnings = new List<string>();
    List<NetworkMachines.Machine>? machines = NetworkMachines.Build(file, manifest, "", errors, warnings);
    foreach (string w in warnings) Console.Error.WriteLine(w.Contains(": warning:") ? w : "warning: " + w);
    foreach (string e in errors) Console.Error.WriteLine(e.Contains(": error:") ? e : "error: " + e);
    if (machines == null) return 1;
    foreach (var m in machines)
        Console.WriteLine($"built machine {m.Number}: {Path.GetRelativePath(Environment.CurrentDirectory, m.Image)}");
    if (!run) return 0;

    using var network = new VirtualNetwork(NetworkMachines.LoseEvery(manifest), NetworkMachines.Card(manifest),
                                           NetworkMachines.Mtu(manifest), NetworkMachines.Dhcp(manifest));
    var windows = machines.Select(m =>
    {
        string? serial = m.Number == 1 ? null : Path.Combine(Path.GetDirectoryName(m.Image)!, "serial.txt");
        if (serial != null) Console.WriteLine($"machine {m.Number}'s output: {Path.GetRelativePath(Environment.CurrentDirectory, serial)}");
        return Task.Run(() => Qemu.RunInteractive(m.Image, debug: false, network: network.MachineArgs(m.Number), serialFile: serial));
    }).ToArray();
    Task.WaitAll(windows);
    return windows[0].Result;
}

// look for tests/ in the current directory or any parent, so `phi test` works anywhere in the repo
static string FindTestsDir()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "tests");
        if (Directory.Exists(candidate)) return candidate;
    }
    return "tests";
}

static byte[] HashFile(string path)
{
    using var stream = File.OpenRead(path);
    return System.Security.Cryptography.SHA256.HashData(stream);
}
