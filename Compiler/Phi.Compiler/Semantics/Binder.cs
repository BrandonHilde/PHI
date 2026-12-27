using Phi.Compiler.Syntax;

namespace Phi.Compiler.Semantics
{
    public sealed class BoundUnit
    {
        public UnitKind Kind { get; init; }
        public List<ClassDecl> Classes { get; } = new();
        public List<MethodSymbol> Methods { get; } = new();
        public List<VariableSymbol> Variables { get; } = new();
        public List<RawBlockDecl> RawBlocks { get; } = new();
        public HashSet<BuiltinFunction> UsedBuiltins { get; } = new();

        /// <summary>The compiled libraries whose code goes in this unit.</summary>
        public List<Libraries.CompiledTarget> CompiledLibraries { get; } = new();

        /// <summary>The structs and interfaces those libraries' code needs a type table or a slot for.</summary>
        public List<StructSymbol> LibraryTypeTables { get; } = new();
        public List<StructSymbol> LibraryInterfaceSlots { get; } = new();

        /// <summary>The outside libraries' functions the code calls, for the import table.</summary>
        public List<OutsideFunctionDecl> OutsideFunctions { get; } = new();

        /// <summary>The methods outside code calls (addr foreign Name), each needing an entry.</summary>
        public List<MethodSymbol> ForeignEntries { get; } = new();

        /// <summary>
        /// Of ForeignEntries, the methods whose entry is taken the system's way (in a :Windows
        /// or :MacOS module: Windows' own callbacks are stdcall in 32-bit code) and C's (anywhere
        /// else: a C library's are cdecl there). The two differ only in 32-bit Windows code.
        /// </summary>
        public HashSet<MethodSymbol> ForeignSystem { get; } = new();
        public HashSet<MethodSymbol> ForeignC { get; } = new();

        /// <summary>Class-level names, for {name} in asm blocks: variables and constants.</summary>
        public Dictionary<string, Symbol> ClassNames { get; } = new();
    }

    /// <summary>
    /// A 16-bit program has a Boot unit and maybe an Os unit; a 32-bit program has only a
    /// Kernel unit (the compiler supplies its boot sector and loader).
    /// </summary>
    /// <summary>
    /// Building a library rather than a program: what it's for, and which files are its own.
    /// Everything else stays outside its code (the standard library's modules, which the final
    /// build compiles once, and other compiled libraries).
    /// </summary>
    public sealed record LibraryBuild(UnitKind Kind, string Name, IReadOnlySet<SourceFile> Own);

    public sealed class BoundProgram
    {
        public SourceFile File { get; init; } = null!;
        public BoundUnit? Boot { get; init; }
        public BoundUnit? Os { get; init; }
        public BoundUnit? Kernel { get; init; }
        public BoundUnit? Program { get; init; }

        /// <summary>Where the program runs (only a user program can run outside PHI OS).</summary>
        public Host Host { get; init; }

        /// <summary>This is a library being built, not a program.</summary>
        public LibraryBuild? Library { get; init; }

        /// <summary>Whether a file's code is elsewhere, so this build only uses its labels.</summary>
        public bool IsOutside(SourceFile file) => file.Compiled != null || Library != null && !Library.Own.Contains(file);

        public IEnumerable<BoundUnit> Units => new[] { Boot, Os, Kernel, Program }.Where(u => u != null)!;

        /// <summary>
        /// Something in it is volatile (a variable, a field, a pointer) or is at an address of
        /// its own: memory that changes by itself, whose every read goes to it. The optimiser
        /// uses no read of memory twice in such a program.
        /// </summary>
        public bool Volatiles { get; init; }
    }

    /// <summary>
    /// Resolves names, works out types and storage, and checks the program. It also rewrites
    /// compound assignments (x++ 2) into plain ones (x is x + 2) so code generation stays small.
    /// </summary>
    public sealed partial class Binder
    {
        /// <summary>A volatile declaration (or one at an address) was bound: BoundProgram.Volatiles.</summary>
        bool volatiles;

        public const string BootBase = "Bootloader";
        public const string KernelBase = "OS";
        public const string Kernel32Base = "Kernel";

        /// <summary>Shared code (like drivers): joins the OS classes, the 32-bit kernel or the user program, whichever the program has.</summary>
        public const string LibraryBase = "Library";
        public const string ProgramBase = "Program";

        /// <summary>The library each unit's code is built against.</summary>
        public static string TargetOf(UnitKind unit, Host host = Host.PhiOS) => unit switch
        {
            UnitKind.Kernel => "x86_32",
            UnitKind.Program when host == Host.Linux => "x86_32_linux",
            UnitKind.Program when host == Host.Linux64 => "x86_64_linux",
            UnitKind.Program when host == Host.Windows => "x86_32_windows",
            UnitKind.Program when host == Host.Windows64 => "x86_64_windows",
            UnitKind.Program when host == Host.MacOS => "arm64_macos",
            UnitKind.Program => "x86_32_user",
            _ => "x86_16",
        };

        /// <summary>A str filled from a number needs room for "-2147483648".</summary>
        const int IntTextCapacity = 12;

        /// <summary>Capacity of a str copied from another str whose size isn't known yet.</summary>
        const int DefaultStrCapacity = 64;

        /// <summary>
        /// The most bytes a str without a size can grow to (32-bit kernels and programs): what
        /// fits in its room's 30 bits, with the zero. So it grows for as long as there's memory.
        /// </summary>
        public const int StrMax = 0x3FFFFFFE;

        readonly SourceFile mainFile;
        readonly DiagnosticBag diagnostics;
        readonly Host host;

        /// <summary>The file the code being checked came from, for error locations.</summary>
        SourceFile file;

        sealed class Scope
        {
            public ClassDecl Class { get; init; } = null!;
            public UnitKind Unit { get; init; }
            public MethodSymbol? Method { get; init; }
            public Dictionary<string, Symbol> Names { get; } = new();
        }

        readonly Dictionary<ClassDecl, Scope> classScopes = new();
        readonly Dictionary<MethodDecl, Scope> methodScopes = new();
        readonly Dictionary<UnitKind, BoundUnit> units = new();
        readonly Dictionary<(UnitKind, string), MethodSymbol> methodsByFullName = new();
        // while the classes are being declared: the methods still to come, by the same names, and
        // the classes whose own variables are declared (see MethodNamed)
        readonly Dictionary<(UnitKind, string), (Scope Scope, MethodDecl Method)> methodsToCome = new();
        readonly HashSet<ClassDecl> bodiesDeclared = new();
        readonly Dictionary<string, RawBlockDecl> rawBlocks = new();
        readonly Dictionary<string, RawBlockDecl> x64Blocks = new();
        readonly Dictionary<string, RawBlockDecl> armBlocks = new();

        /// <summary>The system calls declared for this build (sys.Name), and the types of what each takes.</summary>
        readonly Dictionary<string, SysCallDecl> sysCalls = new();
        readonly Dictionary<SysCallDecl, List<PhiType>> sysTypes = new();

        /// <summary>The outside libraries by the names they're given, and their functions (Kernel32.CreateThread).</summary>
        readonly Dictionary<string, LibraryUseDecl> libraries = new();

        /// <summary>The outside functions that take or give a struct by value, lowered (LowerOutside) once the structs are laid out.</summary>
        readonly List<OutsideFunctionDecl> outsideStructs = new();
        readonly HashSet<OutsideFunctionDecl> outsideLowered = new();

        /// <summary>The outside libraries named in a module that isn't one system's own: any program's classes call them, on a system they name a file for.</summary>
        readonly HashSet<LibraryUseDecl> portableLibraries = new();
        /// <summary>The program being bound, all its files'.</summary>
        ProgramNode syntax = null!;
        /// <summary>struct.Name is Other: each other name a struct has.</summary>
        readonly Dictionary<string, StructSymbol> structAliases = new();
        bool saidNoOutside;
        readonly Dictionary<string, OutsideFunctionDecl> outsideFunctions = new();
        readonly Dictionary<OutsideFunctionDecl, List<PhiType>> outsideTypes = new();

        /// <summary>
        /// The classes left out because they're for another system (phi.Name:Windows, built for
        /// Linux): each name, and the systems it has versions for, so using it says so.
        /// </summary>
        readonly Dictionary<string, List<string>> otherSystems = new();
        readonly HashSet<string> keptClassNames = new();

        /// <summary>An assembly block that's there, but not in the version this code needs.</summary>
        sealed record MissingBlock(RawBlockDecl? Block, string Why);
        readonly Dictionary<string, StructSymbol> structs = new();

        /// <summary>The unit that structs' methods, and the heap, are in.</summary>
        UnitKind structUnit;
        readonly Dictionary<string, EnumSymbol> enums = new();
        readonly HashSet<VarDecl> loopCounters = new();

        /// <summary>
        /// Method variables whose name is declared more than once, in separate blocks (two
        /// branches of an if, a loop and a later block). Each is seen only in its own block.
        /// </summary>
        readonly HashSet<VariableSymbol> blockScoped = new();

        /// <summary>
        /// The block-scoped variables in sight while binding blockMethod, or blockClass's own code:
        /// one table per open block.
        /// </summary>
        readonly List<Dictionary<string, VariableSymbol>> blockNames = new();

        /// <summary>
        /// The variables declared again at a method's own level (not in a block), as they are in
        /// sight at its end: what its [end: ...] sees, whenever that is bound.
        /// </summary>
        readonly Dictionary<MethodDecl, Dictionary<string, VariableSymbol>> endNames = new();
        MethodSymbol? blockMethod;
        ClassDecl? blockClass;
        readonly HashSet<StructSymbol> slotsDone = new();
        int unsafeDepth;

        readonly LibraryBuild? library;

        Binder(SourceFile file, DiagnosticBag diagnostics, Host host, LibraryBuild? library)
        {
            mainFile = file;
            this.file = file;
            this.diagnostics = diagnostics;
            this.host = host;
            this.library = library;
        }

        public static BoundProgram? Bind(ProgramNode program, DiagnosticBag diagnostics, Host host = Host.PhiOS, LibraryBuild? library = null)
        {
            PhiType.AddressSize = host.Is64() ? 8 : 4;
            return new Binder(program.File, diagnostics, host, library).BindProgram(program);
        }

        /// <summary>Whether a file's code is elsewhere: a compiled library's, or one a library being built only uses.</summary>
        bool IsOutside(SourceFile f) => f.Compiled != null || library != null && !library.Own.Contains(f);

        void Error(Span span, string message)
        {
            // (a program that calls a C library, built for a system that can't: that's been said,
            // and everything after it would be what follows from it)
            if (!saidNoOutside) diagnostics.Error(file, span, message);
        }

        // ================================================================ declarations

        /// <summary>The program's methods that take types, for saying so where one is called without any.</summary>
        IReadOnlyList<MethodTemplate> methodTemplates = Array.Empty<MethodTemplate>();

        /// <summary>
        /// For a call of a method nobody has by that name: it's one that takes types, and the
        /// call gave none (Lists.Largest: scores for Lists.Largest&lt;int&gt;: scores).
        /// </summary>
        string? TakesTypes(string callee, Scope scope)
        {
            int dot = callee.LastIndexOf('.');
            string cls = dot < 0 ? scope.Class.Name : callee[..dot], name = callee[(dot + 1)..];
            MethodTemplate? t = methodTemplates.FirstOrDefault(m => m.Owner.Name == cls && m.Name == name);
            // on an object (stack.Convert), whose struct has one; or one given types that its struct has no such method for
            if (t == null && dot >= 0 && !classScopes.Keys.Any(c => c.Name == cls && c.ForStruct == null))
            {
                int at = name.IndexOf('<');
                string plain = at < 0 ? name : name[..at];
                var have = methodTemplates.Where(m => m.Owner.ForStruct != null && m.Name == plain).ToList();
                if (have.Count == 0) return null;
                if (at >= 0)
                {
                    string owners = string.Join(", ", have.Select(m => m.Owner.Name).Distinct().Take(3));
                    return $"'{cls}' has no method {plain} that takes types: it isn't {(owners.Contains(',') ? "one of " : "a ")}{owners}, which {(owners.Contains(',') ? "have" : "has")} [{plain}<{string.Join(" ", have[0].Parameters.Select(p => p.Name))}>]";
                }
                t = have[0];
            }
            if (t == null) return null;
            string types = string.Join(" ", t.Parameters.Select(p => p.Name));
            return $"{name} takes {(t.Parameters.Count == 1 ? "a type" : $"{t.Parameters.Count} types")}, which each call gives it: {callee}<{types}>, with {(t.Parameters.Count == 1 ? "the type" : "the types")} in {(t.Parameters.Count == 1 ? $"{types}'s" : "their")} place, like {callee}<{string.Join(" ", t.Parameters.Select(_ => "int"))}>";
        }

        BoundProgram? BindProgram(ProgramNode program)
        {
            syntax = program;
            methodTemplates = program.MethodTemplates;
            foreach (StructTemplate template in program.Templates) templates.TryAdd(template.Name, template);

            // Kernel classes make a 32-bit kernel, Program classes a user program (and a
            // system's own classes, :Linux or :Windows, are a program's); otherwise it is a
            // 16-bit program. What's for another system is left out first.
            bool userProgram = library != null ? library.Kind == UnitKind.Program : program.Classes.Any(c => c.Base == ProgramBase || SystemBases.ContainsKey(c.Base));
            KeepThisSystem(program, userProgram);

            if (library != null)
                foreach (ClassDecl cls in program.Classes.Where(c => c.Base == ProgramBase && library.Own.Contains(c.File)))
                {
                    file = cls.File;
                    Error(cls.BaseSpan, $"class {cls.Name} is a program, but this is a library, which has no start of its own: its classes inherit {LibraryBase} (phi.{cls.Name}:{LibraryBase})");
                }

            DeclareEnums(program.Enums);
            DeclareStructs(program.Structs, program.StructAliases);
            FindTypeBranches(program);

            bool protectedMode = !userProgram && (library?.Kind == UnitKind.Kernel || program.Classes.Any(c => c.Base == Kernel32Base));
            BoundUnit? boot = null, os = null, kernel = null, user = null;

            if (host != Host.PhiOS && !userProgram)
            {
                diagnostics.Error(mainFile, new Span(0, 0), $"only a program runs on {host.Name()}: its classes inherit {ProgramBase} " +
                                                           $"(phi.Hello:{ProgramBase} {{ log 'hi'; }}); kernels and 16-bit programs run on PHI OS");
                return null;
            }

            if (userProgram)
            {
                user = new BoundUnit { Kind = UnitKind.Program };
                units[UnitKind.Program] = user;
            }
            else if (protectedMode)
            {
                kernel = new BoundUnit { Kind = UnitKind.Kernel };
                units[UnitKind.Kernel] = kernel;
            }
            else
            {
                if (program.CompiledLibraries.Count > 0)
                    diagnostics.Error(mainFile, new Span(0, 0), $"{program.CompiledLibraries[0].Name} is a compiled library, which is for 32-bit code and up: a Kernel or a Program");
                var bootClasses = program.Classes.Where(c => c.Base == BootBase).ToList();
                if (bootClasses.Count == 0)
                {
                    diagnostics.Error(mainFile, new Span(0, 0), $"a program needs a class that inherits {BootBase} (a 16-bit program), " +
                                                               $"or classes that inherit {Kernel32Base} (a 32-bit kernel), e.g. phi.Hello:{Kernel32Base} {{ log 'hi'; }}");
                    return null;
                }
                foreach (ClassDecl extra in bootClasses.Skip(1))
                {
                    file = extra.File;
                    Error(extra.BaseSpan, $"only one class can inherit {BootBase}; it becomes the 512-byte boot sector");
                }

                boot = new BoundUnit { Kind = UnitKind.Boot };
                units[UnitKind.Boot] = boot;
            }

            // a struct's methods belong to the program's main code: the OS classes of a 16-bit
            // program that has them (Library classes go there too), otherwise its only unit
            bool hasOs = program.Classes.Any(c => c.Base is KernelBase or LibraryBase);
            structUnit = userProgram ? UnitKind.Program : protectedMode ? UnitKind.Kernel : hasOs ? UnitKind.Os : UnitKind.Boot;

            foreach (ClassDecl cls in program.Classes)
            {
                file = cls.File;
                UnitKind unit;
                if (cls.ForStruct != null) continue; // placed below, once every unit exists
                if (userProgram && cls.Base is not (ProgramBase or LibraryBase) && !SystemBases.ContainsKey(cls.Base))
                {
                    Error(cls.BaseSpan, $"class {cls.Name} ({cls.Base}) can't be part of a user program; a program's classes inherit " +
                                        $"{ProgramBase} (or {LibraryBase})");
                    continue;
                }
                if (protectedMode && cls.Base is BootBase or KernelBase)
                {
                    Error(cls.BaseSpan, $"class {cls.Name} is 16-bit code ({cls.Base}), but this program is a 32-bit kernel; " +
                                        $"use :{Kernel32Base} for every class (PHI supplies the boot sector and loader)");
                    continue;
                }
                if (cls.Base == BootBase) unit = UnitKind.Boot;
                else if (cls.Base == KernelBase) unit = UnitKind.Os;
                else if (cls.Base == Kernel32Base) unit = UnitKind.Kernel;
                else if (cls.Base == ProgramBase || SystemBases.ContainsKey(cls.Base)) unit = UnitKind.Program;
                else if (cls.Base == LibraryBase) unit = userProgram ? UnitKind.Program : protectedMode ? UnitKind.Kernel : UnitKind.Os;
                else
                {
                    string why = cls.Base == "" ? "has no base class" : $"inherits '{cls.Base}', which PHI doesn't know";
                    Error(cls.BaseSpan, $"class {cls.Name} {why}; use :{BootBase} for the boot sector, :{KernelBase} for 16-bit code " +
                                        $"loaded after it, :{Kernel32Base} for a 32-bit kernel, or :{LibraryBase} for code shared by both");
                    continue;
                }

                if (unit == UnitKind.Os && os == null)
                {
                    os = new BoundUnit { Kind = UnitKind.Os };
                    units[UnitKind.Os] = os;
                }

                units[unit].Classes.Add(cls);
                classScopes[cls] = new Scope { Class = cls, Unit = unit };
            }

            // a compiled library's classes are its own: its code uses their names as they are
            foreach (var same in classScopes.Keys.GroupBy(c => c.Name).Where(g => g.Count() > 1 && g.Any(c => c.File.Compiled != null)))
            {
                ClassDecl compiled = same.First(c => c.File.Compiled != null);
                foreach (ClassDecl other in same.Where(c => c != compiled && c.File != compiled.File))
                {
                    file = other.File;
                    Error(other.BaseSpan, $"the library {compiled.File.Compiled!.Name} already has a class named {same.Key}, so this one needs another name");
                }
            }

            foreach (ClassDecl cls in program.Classes.Where(c => c.ForStruct != null))
            {
                if (!units.ContainsKey(structUnit)) continue; // no code at all to use them from
                units[structUnit].Classes.Add(cls);
                classScopes[cls] = new Scope { Class = cls, Unit = structUnit };
            }

            foreach (RawBlockDecl raw in program.RawBlocks)
            {
                file = raw.File;
                // asm.Name for 16-bit and 32-bit code, x64.Name beside it for 64-bit code, and
                // arm.Name for ARM (a macOS program)
                var blocks = raw.Language switch { "x64" => x64Blocks, "arm" => armBlocks, _ => rawBlocks };
                if (!blocks.TryAdd(raw.Name, raw))
                    Error(raw.Span, $"an assembly block named {raw.Language}.{raw.Name} already exists");
            }

            foreach (SysCallDecl sys in program.SysCalls)
            {
                file = sys.File;
                if (sysCalls.TryGetValue(sys.Name, out SysCallDecl? first))
                {
                    // two modules may declare the same call the same way (a program's own, and lib/phi/host's)
                    if (first.Number != sys.Number || Shape(first.Parameters, first.Result) != Shape(sys.Parameters, sys.Result))
                        Error(sys.Span, $"sys.{sys.Name} is declared differently in {first.File.Path} (number {first.Number}: " +
                                        $"{Shape(first.Parameters, first.Result)}); one name is one system call, declared the same way everywhere");
                    continue;
                }
                sysCalls[sys.Name] = sys;
                if (sys.Parameters.Count > 6)
                    Error(sys.Span, $"sys.{sys.Name} takes {sys.Parameters.Count} values, but a system call takes at most 6");
                sysTypes[sys] = sys.Parameters.Select(p => ResolveType(p.Type, null, allowStr: false)).ToList();
                sys.ParameterTypes = sysTypes[sys];
                sys.ResultType = sys.Result != null ? ResolveType(sys.Result, null, allowStr: false) : PhiType.Int;
            }

            foreach (LibraryUseDecl library in program.Libraries)
            {
                file = library.File;
                if (library.Paths.Count > 1 || portableLibraries.Contains(library))
                {
                    // a library several systems have: this system's file of it, if one is named
                    string system = host.IsWindows() ? "Windows" : host.IsMacOS() ? "MacOS" : host.IsLinux() ? "Linux" : "";
                    var mine = library.Paths.Where(p => LibraryUseDecl.SystemOf(p) == system).ToList();
                    if (library.Paths.FirstOrDefault(p => LibraryUseDecl.SystemOf(p) == null) is string unknown)
                        Error(library.Span, $"'{unknown}' doesn't say which system it's on: a library's file ends in .dll (Windows) or .dylib (macOS), or is a framework's path");
                    else if (mine.Count > 1)
                        Error(library.Span, $"'{mine[0]}' and '{mine[1]}' are both {system}'s; name one file for each system");
                    library.Path = mine.Count == 1 ? mine[0] : "";
                }
                if (libraries.TryGetValue(library.Name, out LibraryUseDecl? named) && !named.Path.Equals(library.Path, StringComparison.OrdinalIgnoreCase))
                    Error(library.Span, $"{library.Name} is already the name of '{named.Path}' ({named.File.Path}); give '{library.Path}' another");
                else libraries.TryAdd(library.Name, library);
            }
            foreach (OutsideFunctionDecl f in program.OutsideFunctions)
            {
                file = f.File;
                string full = $"{f.Library}.{f.Name}";
                if (!libraries.TryGetValue(f.Library, out LibraryUseDecl? library))
                {
                    Error(f.Span, $"{f.Library} isn't an outside library's name here: one is named with use 'its file' as {f.Library}; in this file or one it uses");
                    continue;
                }
                if (outsideFunctions.TryGetValue(full, out OutsideFunctionDecl? declared))
                {
                    if (Shape(declared.Parameters, declared.Result) != Shape(f.Parameters, f.Result))
                        Error(f.Span, $"{full} is declared differently in {declared.File.Path} ({Shape(declared.Parameters, declared.Result)}); " +
                                      "one name is one function, declared the same way everywhere");
                    continue;
                }
                outsideFunctions[full] = f;
                f.LibraryPath = library.Path;
                var types = f.Parameters.Select(p => ResolveType(p.Type, null, allowStr: false)).ToList();
                outsideTypes[f] = types;
                f.ParameterTypes = types;
                f.ResultType = f.Result != null ? ResolveType(f.Result, null, allowStr: false) : PhiType.Int;
                for (int i = 0; i < types.Count; i++)
                    if (!types[i].IsStruct && OutsideTypeProblem(types[i]) is string problem) Error(f.Parameters[i].Span, $"{full}'s '{f.Parameters[i].Name}' is {problem}");
                if (f.Result != null && !f.ResultType.IsStruct && OutsideTypeProblem(f.ResultType) is string given) Error(f.Result.Span, $"what {full} gives is {given}");
                if (types.Any(t => t.IsStruct) || f.ResultType.IsStruct) outsideStructs.Add(f);
            }

            foreach (var (cls, scope) in classScopes)
                foreach (MethodDecl m in cls.Methods)
                    if (!m.Name.Contains('.')) methodsToCome.TryAdd((scope.Unit, $"{cls.Name}.{m.Name}"), (scope, m));
            declaring = true;
            foreach (var (cls, scope) in classScopes)
            {
                DeclareBody(scope);
                foreach (MethodDecl m in cls.Methods)
                    if (m.Symbol == null) DeclareMethodOf(scope, m);   // (or it was needed already)
            }
            declaring = false;
            methodsToCome.Clear();

            AssignVariableLabels();
            declared?.Invoke();

            foreach (var (cls, scope) in classScopes)
            {
                file = cls.File;
                blockClass = cls;
                blockNames.Add(new());
                // (a compiled library's variables run their code in the library)
                if (cls.File.Compiled == null) BindStatements(cls.Body, scope, classLevel: true);
                blockNames.Clear();
                blockClass = null;

                foreach (MethodDecl m in cls.Methods.ToList())
                {
                    if (m.Symbol == null) continue;
                    Scope ms = methodScopes[m];
                    int said = diagnostics.Count;
                    file = m.File;
                    foreach (VarDecl p in m.Parameters)
                    {
                        BindVarDecl(p, ms, classLevel: false);
                        // the caller's own text can grow, on the heap
                        if (p.Symbol is { TextRef: true })
                        {
                            HeapMethod("Heap.Alloc", p.NameSpan, ms, $"str parameter '{p.Name}' (the caller's str can grow)");
                            HeapMethod("Heap.Free", p.NameSpan, ms, $"str parameter '{p.Name}' (the caller's str can grow)");
                        }
                        // a default is worked out by the caller, which can't see this method's variables
                        Expr? local = p.Values.SelectMany(SyntaxWalker.Nodes).OfType<NameExpr>()
                            .FirstOrDefault(n => n.Symbol is VariableSymbol { IsLocal: true } or FieldPathSymbol { Root.IsLocal: true } or SelfFieldSymbol or PathSymbol { Root.IsLocal: true });
                        if (local != null)
                            Error(local.Span, $"a parameter's default can't use the method's own variables or parameters ('{((NameExpr)local).Name}')");
                    }
                    blockMethod = m.Symbol;
                    blockNames.Add(new());
                    BindStatements(m.Body, ms, classLevel: false);
                    ReturnTypeOf(m.Symbol);
                    CheckLocalMemoryKept(m);
                    blockNames.Clear();
                    blockMethod = null;

                    // a method of a struct made from a template: what's wrong in it waits to see
                    // whether anything uses it (LeaveOutUnusedTemplateMethods)
                    file = cls.File;
                    if (diagnostics.RealOf(cls.File) != null || OnObject(m)) templateMethods.Add(m.Symbol);
                    HoldTemplateMethodErrors(cls, m, said);
                }
            }
            LeaveOutUnusedTemplateMethods();
            // (a compiled library's calls into lang.float aren't seen here: with one that used it, all of it stays)
            if (library == null && !program.CompiledLibraries.Any(c => c.Modules.Contains("lang.float"))) LeaveOutUnusedFloatMethods();

            if (units.ContainsKey(structUnit)) CheckInterfaces(new Scope { Unit = structUnit });
            WorkOutResultCapacities();
            CheckResultIndexes();
            if (units.TryGetValue(structUnit, out BoundUnit? main)) IncludeCompiledLibraries(program, main);
            CheckTextArguments();
            CheckThreadWrites();
            CheckWidenedRefs();
            CheckPointerViews(program);
            CheckLentTwice();
            Moves.WorkOut(classScopes.Keys, library != null, program.CompiledLibraries);
            LendObjects(program, library != null);

            foreach (var (cls, scope) in classScopes)
                foreach (var (name, symbol) in scope.Names)
                    units[scope.Unit].ClassNames.TryAdd(name, symbol);

            if (boot != null && boot.UsedBuiltins.Any(b => b.Name == "Bootloader.JumpToSectorTwo") && os == null)
            {
                file = boot.Classes[0].File;
                Error(boot.Classes[0].BaseSpan, $"Bootloader.JumpToSectorTwo needs a class that inherits {KernelBase} to jump to");
            }

            return new BoundProgram { File = mainFile, Boot = boot, Os = os, Kernel = kernel, Program = user, Host = host, Library = library, Volatiles = volatiles };
        }

        /// <summary>
        /// Objects that may be freed while a method has them are kept until it's done with them (see <see cref="Lends"/>),
        /// with the heap's methods for it. A heap of the project's own needn't have them: nothing is kept then.
        /// A program that keeps nothing goes without them.
        /// </summary>
        void LendObjects(ProgramNode program, bool forLibrary)
        {
            var heap = new[] { "Heap.Lend", "Heap.Gone", "Heap.Back" }.Select(name => methodsByFullName.GetValueOrDefault((structUnit, name))).ToList();
            if (heap.Contains(null)) return;
            Scope In(ClassDecl c, MethodSymbol? m) => m != null ? methodScopes[m.Decl] : classScopes[c];
            VariableSymbol Declare(ClassDecl c, MethodSymbol? m, Node at, PhiType type)
            {
                string name = $"lent#{structCalls++}";
                var decl = new VarDecl { Type = new TypeRef { Name = "int", Span = at.Span }, Name = name, NameSpan = at.Span, Span = at.Span };
                DeclareHidden(decl, In(c, m));
                return (VariableSymbol)decl.Symbol!;
            }
            void WorkedOutFirst(ClassDecl c, MethodSymbol? m, Expr argument, Expr place)
            {
                if (HasWrittenCall(place)) SettleIn(argument, place, In(c, m));
            }
            if (diagnostics.HasErrors) return;
            var classes = classScopes.Where(c => c.Value.Unit == structUnit).Select(c => c.Key).ToList();
            if (Lends.WorkOut(classes, structs.Values, forLibrary, program.CompiledLibraries.Any(), Declare, WorkedOutFirst))
            {
                // (free p;  asks whether it's lent as the end of an owned one does)
                foreach (FreeStmt f in classes.SelectMany(c => c.Methods.SelectMany(m => m.Body).Concat(c.Body)).SelectMany(SyntaxWalker.Nodes).OfType<FreeStmt>())
                    if (f.Pointer.Type is { IsPointer: true, Pointee: { IsStruct: true, Struct.IsLent: true } freed }) f.Owner = freed.Struct;
                return;
            }
            foreach (MethodSymbol? m in heap)
            {
                units[structUnit].Methods.Remove(m!);
                methodsByFullName.Remove((structUnit, m!.Name));
                m.Decl.Owner.Methods.Remove(m.Decl);
                m.Decl.Symbol = null;
            }
        }

        /// <summary>What the code of the compiled libraries needs from the rest of the program, which only their lists say.</summary>
        void IncludeCompiledLibraries(ProgramNode program, BoundUnit unit)
        {
            foreach (Libraries.CompiledTarget compiled in program.CompiledLibraries)
            {
                unit.CompiledLibraries.Add(compiled);
                foreach (string name in compiled.RawBlocks)
                {
                    var blocks = name.StartsWith("x64.") ? x64Blocks : name.StartsWith("arm.") ? armBlocks : rawBlocks;
                    if (blocks.TryGetValue(name[4..], out RawBlockDecl? raw) && !unit.RawBlocks.Contains(raw)) unit.RawBlocks.Add(raw);
                }
                foreach (string name in compiled.OutsideFunctions)
                    if (outsideFunctions.TryGetValue(name, out OutsideFunctionDecl? f) && !unit.OutsideFunctions.Contains(f)) unit.OutsideFunctions.Add(f);
                foreach (string name in compiled.TypeTables)
                    if (structs.TryGetValue(name, out StructSymbol? s) && !unit.LibraryTypeTables.Contains(s)) unit.LibraryTypeTables.Add(s);
                foreach (string name in compiled.InterfaceSlots)
                    if (structs.TryGetValue(name, out StructSymbol? s) && !unit.LibraryInterfaceSlots.Contains(s)) unit.LibraryInterfaceSlots.Add(s);
            }
        }

        /// <summary>
        /// What a method returns: as its header says, or from its [end: value]. A call may come
        /// before the method it calls, so the value is bound the first time anyone asks.
        /// </summary>
        PhiType ReturnTypeOf(MethodSymbol m)
        {
            Expr? result = m.Decl.Result;
            if (result == null || m.ResultBound) return m.ReturnType;

            if (m.ResultBinding)
            {
                if (m.Decl.DeclaredResult != null) return m.ReturnType;
                // A's [end: ...] calls A, as in [end: n * (Factorial: n - 1)]: assume a number,
                // and check the assumption once the value's type is known
                m.ReturnTypeAssumed = true;
                return PhiType.Int;
            }

            m.ResultBinding = true;
            SourceFile outerFile = file;
            int outerUnsafe = unsafeDepth;
            file = m.Decl.File;
            unsafeDepth = 0;

            // [end: ...] sees the method's variables as they are at its end, wherever it's bound
            // from: a call met before the method's own statements (where the block names in sight
            // are another method's, or none), or the method's own first return, which can be in a
            // block whose own variable of that name is in sight there (and a later one isn't yet)
            MethodSymbol? outerBlockMethod = blockMethod;
            List<Dictionary<string, VariableSymbol>> outerBlockNames = blockNames.ToList();
            blockNames.Clear();
            blockNames.Add(endNames.TryGetValue(m.Decl, out var atEnd) ? new(atEnd) : new());
            blockMethod = m;

            allowObjectTemp = true;
            BindExpr(result, methodScopes[m.Decl]);
            if (m.Decl.DeclaredResult != null)
            {
                if (m.ReturnType.IsObject) HeapMethod("Heap.Alloc", result.Span, methodScopes[m.Decl], $"returning {A(m.ReturnType)}");
                if (!result.Type.IsError && !m.ReturnType.IsError) m.Decl.Result = FitResult(m, result);
            }
            // [end: 'none'] in a method whose returns hand back text pointers is a ptr<u8> method too
            // (the literal lives as long as the program, so its address can be handed back)
            else if (result is StringExpr && ReturnsTextPointer(m))
            {
                m.ReturnType = PhiType.PointerTo(PhiType.U8);
                m.Decl.Result = Convert(result, m.ReturnType, "the returned value");
            }
            // [end: 'N'] and [end: name:0] are characters, when each of its returns is one too
            else if ((result is StringExpr { Character: not null } || result.Type.IsChar) && ReturnsOnlyCharacters(m))
            {
                m.ReturnType = PhiType.Chr;
                if (result is StringExpr) m.Decl.Result = Convert(result, m.ReturnType, "the returned value");
            }
            else if (result.Type.IsError) m.ReturnType = PhiType.Error;   // (said already: no more errors from its calls)
            else if (result.Type.IsString) m.ReturnType = PhiType.Str;
            else if (result.Type.IsPointer) m.ReturnType = result.Type; // a ptr<u8> result still prints as text
            else if (MovedPointer(result) is PhiType moved) m.ReturnType = moved; // [end: text + n] is still a ptr<u8>
            // (an 8- or 16-bit whole number is given back as itself, as every other type is: a u8's
            // [end: best] gives a u8, so a List<u8>'s Largest goes back into a u8; since 1.2)
            else if (SmallWhole(result.Type)) m.ReturnType = result.Type;
            else if (result.Type.IsNumeric) m.ReturnType = result.Type.IsUnsigned32 ? PhiType.U32 : PhiType.Int;
            else if (result.Type.IsWide || result.Type.IsFloat || result.Type.IsVec) m.ReturnType = result.Type;
            else if (result.Type.IsObject || result.Type.IsStruct)
            {
                // the caller gets an object of its own: a new local is handed over, anything else copied
                m.ReturnType = PhiType.ObjectOf(result.Type.Struct!);
                HeapMethod("Heap.Alloc", result.Span, methodScopes[m.Decl], $"returning {A(result.Type)}");
            }
            else if (!result.Type.IsError)
                Error(result.Span, $"a method can return a number, a str or an object, not {A(result.Type)}");

            if (m.ReturnTypeAssumed && (m.ReturnType.IsString || m.ReturnType.IsObject))
                Error(result.Span, $"{m.Decl.Name} returns {A(m.ReturnType)} and uses its own result in [end: ...]; store that result in a variable first");
            // (taken for an int where it called itself: an f64's value would be left in the FPU and
            // an i64's top half or a pointer's dropped, with nothing to say so)
            else if (m.ReturnTypeAssumed && (m.ReturnType.IsWide || m.ReturnType.IsFloat || m.ReturnType.IsPointer))
                Error(result.Span, $"{m.Decl.Name} returns {A(m.ReturnType)} and uses its own result in [end: ...], which is worked out before that's known; " +
                                   $"say what it returns in its header: [{m.Decl.Name}: ... : {m.ReturnType}]");

            file = outerFile;
            unsafeDepth = outerUnsafe;
            blockNames.Clear();
            blockNames.AddRange(outerBlockNames);
            blockMethod = outerBlockMethod;
            m.ResultBinding = false;
            m.ResultBound = true;
            BindFails(m);
            return m.ReturnType;
        }

        /// <summary>
        /// [end: value throws below 0]: the value that a method's failing answers are compared
        /// with, worked out, and checked against what the method returns. The answer has to be
        /// one a comparison with a number says something about: a whole number of up to 32
        /// bits, a bln, a chr, an enum or a pointer.
        /// </summary>
        void BindFails(MethodSymbol m)
        {
            FailTest? fails = m.Decl.Fails;
            if (fails == null || fails.Bound) return;
            fails.Bound = true;
            SourceFile outerFile = file;
            file = m.Decl.File;
            PhiType result = m.ReturnType;
            BindExpr(fails.Value, methodScopes[m.Decl]);
            long? value = fails.Value.Type.IsError ? null : ConstantFolder.Evaluate(fails.Value);
            if (fails.Value.Type.IsError || result.IsError)
            {
                // (said already)
            }
            else if (result.Kind == TypeKind.Void)
                Error(fails.Span, $"{m.Decl.Name} gives no answer, so there's none to say it failed; a method with no answer fails with throw");
            // (an i64 or u64 too: OS.FileSize's answer is an i64, and -1 says it failed)
            else if (!result.IsNumeric && !(result.IsWide && WholeNumber(result)))
                Error(fails.Span, $"{m.Decl.Name} returns {A(result)}, and an answer that says it failed is a whole number, a bln, a chr, an enum or a pointer; " +
                                  "a method that returns anything else fails with throw");
            else if (value == null)
                Error(fails.Value.Span, "the answer that means it failed has to be known when the program is built: a number, true or false, a constant or an enum's value");
            else if (result.IsPointer && (value != 0 || fails.Op is not (BinaryOp.Equal or BinaryOp.NotEqual)))
                Error(fails.Span, $"{m.Decl.Name} returns {A(result)}: the answer that says it failed is 0 (throws 0), as nothing else about an address does");
            else if (result.IsUnsigned32 && (fails.Op == BinaryOp.Less && value <= 0 || fails.Op == BinaryOp.LessEqual && value < 0 || value < 0))
                Error(fails.Span, $"{m.Decl.Name} returns {A(result)}, which is never less than 0, so `throws {fails.Words}` would never say it failed");
            else
                fails.Constant = value;
            file = outerFile;
        }

        /// <summary>
        /// The answers that say a callee failed, if it says which ([end: value throws below 0],
        /// or a built-in function's own), with the value worked out. Null if it doesn't say, or
        /// said it wrongly (which its own error has reported).
        /// </summary>
        FailTest? FailsOf(object? callee)
        {
            switch (callee)
            {
                case MethodSymbol { Decl.Fails: FailTest fails } m:
                    if (!m.ResultBound) ReturnTypeOf(m);
                    BindFails(m);
                    return fails.Constant != null ? fails : null;
                case BuiltinFunction { Fails: FailTest known }:
                    return known;
            }
            return null;
        }

        /// <summary>What a callee's answer is, for the variable a guard keeps it in.</summary>
        PhiType AnswerTypeOf(object? callee) => callee switch
        {
            MethodSymbol m => ReturnTypeOf(m),
            BuiltinFunction b => b.ResultType,
            _ => PhiType.Int,
        };

        /// <summary>A callee's name as an error says it: Fat.ReadFile, OS.WriteFile.</summary>
        static string CalleeName(object? callee, CallStmt call) => callee switch
        {
            // (a call the system answers is known by the name it's called by, OS.ReadFile,
            // whichever of the system's own modules does it here)
            _ when Builtins.Find(call.Callee) is BuiltinFunction known => known.Name,
            MethodSymbol m when m.Decl.Owner != null => $"{m.Decl.Owner.Name}.{m.Decl.Name}",
            BuiltinFunction b => b.Name,
            _ => call.Callee,
        };

        /// <summary>The answers that say a method failed, in a sentence: an answer below 0, an answer of false.</summary>
        static string FailingAnswer(FailTest fails)
        {
            // (said as it reads aloud: "an answer of 0 or less", not "an answer atmost 0")
            string words = fails.Words.Trim();
            int space = words.IndexOf(' ');
            string value = space > 0 ? words[(space + 1)..].Trim() : words;
            return fails.Op switch
            {
                BinaryOp.Equal => $"an answer of {words}",
                BinaryOp.LessEqual when space > 0 && !value.Contains(' ') => $"an answer of {value} or less",
                BinaryOp.GreaterEqual when space > 0 && !value.Contains(' ') => $"an answer of {value} or more",
                _ => $"an answer {words}",
            };
        }

        /// <summary>
        /// if call got is Read: path throws err, where Read says which answers mean it failed.
        /// The call's answer goes to the guard's own variable (of the answer's type, so nothing
        /// of it is lost in a narrower target), and after it, still inside the guard:
        ///
        ///     got is answer;                          (if the call names a target)
        ///     if answer below 0
        ///         throw 'Fat.Read answered ' answer;  (an error of kind ANSWER)
        ///     ;;
        ///
        /// which the guard catches as any error: so its else is for a call that worked.
        /// </summary>
        void GuardAnswer(ThrowsExpr throws, Expr? target, FailTest fails, VariableSymbol answer, Scope scope)
        {
            CallStmt call = throws.Call;
            object? callee = call.Resolved;
            Span at = call.Span;
            PhiType result = AnswerTypeOf(callee);
            answer.Type = result;
            NameExpr Answer() => new() { Name = answer.Name, Span = at };

            call.ResultTarget = Answer();
            BindExpr(call.ResultTarget, scope);
            CheckCallResult(call, callee);

            if (target != null)
                throws.After.Add(new AssignStmt { Target = target, Op = AssignOp.Set, Value = Answer(), Span = at });

            // (an enum is only compared with its own values: its number is what's tested)
            Expr Number() => result.IsEnum || result.IsChar
                ? new CastExpr { Operand = Answer(), TargetType = new TypeRef { Name = "int", Span = at }, Span = at }
                : Answer();
            long k = fails.Constant!.Value;
            Expr Literal(long n) => n < 0
                ? new UnaryExpr { Op = UnaryOp.Negate, Operand = new NumberExpr { Value = -n, Span = at }, Span = at }
                : new NumberExpr { Value = n, Span = at };
            var failed = new IfStmt { Condition = new BinaryExpr { Op = fails.Op, Left = Number(), Right = Literal(k), Span = at }, Span = at };
            string name = CalleeName(callee, call);

            // An answer with a label is said by its label: where the answers are an enum's (the
            // method returns one, or says which fail with one's value), each of its values that
            // means it failed gets its own text, Disk.Write answered Written.NO_ROOM, since
            // what a bare -3 means is exactly what the enum was written to say.
            EnumSymbol? labels = result.Enum ?? fails.Value?.Type.Enum;
            if (labels != null && labels.Members.Count <= 32)
                foreach (var (label, number) in labels.Members.DistinctBy(m => m.Value))
                {
                    bool fail = fails.Op switch
                    {
                        BinaryOp.Equal => number == k,
                        BinaryOp.NotEqual => number != k,
                        BinaryOp.Less => number < k,
                        BinaryOp.LessEqual => number <= k,
                        BinaryOp.Greater => number > k,
                        _ => number >= k,
                    };
                    if (!fail) continue;
                    var one = new IfStmt { Condition = new BinaryExpr { Op = BinaryOp.Equal, Left = Number(), Right = Literal(number), Span = at }, Span = at };
                    var named = new ThrowStmt { Kind = ThrowStmt.AnswerKind, Span = at };
                    named.Values.Add(new StringExpr { Value = $"{name} answered {labels.Name}.{label}", Span = at });
                    one.Then.Add(named);
                    failed.Then.Add(one);
                }

            var thrown = new ThrowStmt { Kind = ThrowStmt.AnswerKind, Span = at };
            if (fails.Op == BinaryOp.Equal || result.IsPointer)
                // (the one answer it can be: true or false as the method says it, a number as it is)
                thrown.Values.Add(new StringExpr { Value = $"{name} answered {(fails.Value is BoolExpr ? fails.Words : k.ToString())}", Span = at });
            else
            {
                thrown.Values.Add(new StringExpr { Value = $"{name} answered ", Span = at });
                thrown.Values.Add(Number());
            }
            failed.Then.Add(thrown);
            throws.After.Add(failed);
            for (int i = 0; i < throws.After.Count; i++)
                throws.After[i] = BindStatement(throws.After[i], scope, classLevel: false);
        }

        /// <summary>
        /// Does one of the method's return statements hand back a ptr&lt;u8&gt; (an addr, or a ptr&lt;u8&gt;
        /// variable)? Asked before the body is bound, so it looks at what each return names.
        /// </summary>
        bool ReturnsTextPointer(MethodSymbol m) =>
            m.Decl.Body.SelectMany(SyntaxWalker.Nodes).OfType<ReturnStmt>().Any(r => r.Value switch
            {
                AddrExpr a => !(a.Operand is NameExpr target && Lookup(target.Name, methodScopes[m.Decl]) is not VariableSymbol), // not addr Method
                NameExpr n => Lookup(n.Name, methodScopes[m.Decl]) is VariableSymbol { Type: { IsTextPointer: true } },
                _ => false,
            });

        /// <summary>
        /// Is each of the method's return statements surely a character? Any other (return -1,
        /// return name) makes its result what it was without them: a number can't be cut to a
        /// byte, as code like `if (Next) is -1` counts on it, and text is text. Asked before the
        /// body is bound, so it looks at what each return names.
        /// </summary>
        bool ReturnsOnlyCharacters(MethodSymbol m)
        {
            Scope scope = methodScopes[m.Decl];
            bool IsCharacters(string name) => Lookup(name, scope) is VariableSymbol { Type: var t }
                                              && (t.IsArray ? t.Element.IsChar : t.IsString || t.Pointee == PhiType.Chr);
            return m.Decl.Body.SelectMany(SyntaxWalker.Nodes).OfType<ReturnStmt>().All(r => r.Value switch
            {
                StringExpr { Character: not null } => true,
                NameExpr n => Lookup(n.Name, scope) is VariableSymbol { Type.IsChar: true },
                CastExpr { TargetType.Name: "chr" } => true,
                IndexExpr { Target: NameExpr text } => IsCharacters(text.Name),
                _ => false,
            });
        }

        /// <summary>
        /// In a list of things to print or write into a str, text + n is still text (the rest of
        /// it from n on), as it is in [end: text + n]; elsewhere p + n is a number.
        /// </summary>
        static void KeepTextPointer(Expr e)
        {
            if (e is BinaryExpr && !e.Type.IsPointer && MovedPointer(e) is PhiType { IsTextPointer: true } moved)
                e.Type = moved;
        }

        /// <summary>
        /// The pointer type of p + n, n + p or p - n (through more of them, as in p + i - 1):
        /// the address moves and it still points at the same kind of thing.
        /// </summary>
        static PhiType? MovedPointer(Expr e)
        {
            if (e.Type.IsPointer) return e.Type;
            if (e is not BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract } b) return null;
            PhiType? left = MovedPointer(b.Left), right = MovedPointer(b.Right);
            if (left != null && right == null) return left;
            if (right != null && left == null && b.Op == BinaryOp.Add) return right;
            return null; // p - q is a distance, not a pointer
        }

        /// <summary>
        /// A str method's result is a temporary in the caller's frame, gone after the statement
        /// that called it: a pointer that keeps it would point at whatever is written there next.
        /// </summary>
        void CheckNotKeepingResult(Expr value, PhiType target, string what)
        {
            if (!target.IsPointer || !value.Type.IsString) return;
            CallExpr? call = value switch
            {
                CallExpr c => c,
                NameExpr { Call: CallExpr c } => c,
                MemberExpr { Call: CallExpr c } => c,
                _ => null,
            };
            if (call == null) return;
            string name = call.Resolved is MethodSymbol m ? m.Decl.Name : call.Callee;
            Error(value.Span, $"{name} returns a str, which only lasts until the end of this statement, so {what} can't keep a pointer to it; " +
                              $"store it in a str, or have {name} return a ptr<u8>");
        }

        /// <summary>
        /// A method's own variables (and the text of its own strs) are let go when it ends, so a
        /// pointer into them that's handed back, or kept in a class variable, would point at
        /// whatever is put there next. Follows pointers the method sets from them, too:
        /// ptr&lt;u8&gt; name: names:n; [end: name]
        /// </summary>
        void CheckLocalMemoryKept(MethodDecl m)
        {
            if (m.Symbol == null) return;
            var into = new Dictionary<VariableSymbol, string>();    // a local pointer, and what it points into

            static bool Own(VariableSymbol v) => v.IsLocal && !v.IsParameter;

            // the name of the method's own variable that e points into, if it does
            string? Points(Expr? e) => e switch
            {
                NameExpr { Symbol: VariableSymbol v } when into.TryGetValue(v, out string? n) => n,
                NameExpr { Symbol: VariableSymbol v } when Own(v) && v.Type.IsString && !v.Type.IsArray => v.Name,
                IndexExpr { Target: NameExpr { Symbol: VariableSymbol v } } when Own(v) && v.Type.IsArray && v.Type.Element.IsString => v.Name,
                AddrExpr { CodeLabel: null } a => Root(a.Operand),
                BinaryExpr b => Points(b.Left) ?? Points(b.Right),
                CastExpr c => Points(c.Operand),
                _ => null,
            };
            static string? Root(Expr e) => e switch
            {
                NameExpr { Symbol: VariableSymbol v } when Own(v) => v.Name,
                NameExpr { Symbol: FieldPathSymbol f } when Own(f.Root) => f.Root.Name,
                IndexExpr ix => Root(ix.Target),
                MemberExpr mx when !mx.Target.Type.IsPointer => Root(mx.Target),
                _ => null,
            };

            var nodes = m.Body.SelectMany(SyntaxWalker.Nodes).ToList();
            for (int pass = 0; pass < 2; pass++)
                foreach (Node node in nodes)
                {
                    (VariableSymbol? local, Expr? value) = node switch
                    {
                        VarDecl { Symbol: { } v, Values.Count: 1 } d when Own(v) => (v, d.Values[0]),
                        AssignStmt { Op: AssignOp.Set, Target: NameExpr { Symbol: VariableSymbol v } } a when Own(v) => (v, a.Value),
                        _ => (null, null),
                    };
                    if (local is { Type.IsPointer: true } && Points(value) is string n) into[local] = n;
                }

            // only a pointer keeps the place: a str result or target gets a copy of the text
            void Check(Expr? value, PhiType to, string how)
            {
                if (value == null || !to.IsPointer || Points(value) is not string n) return;
                Error(value.Span, $"this points into '{n}', which belongs to {m.Name} and is let go when it ends, so it can't be {how}; " +
                                  $"declare '{n}' in the class instead (outside the method), or return the text as a str");
            }

            file = m.File;
            foreach (Node node in nodes)
            {
                if (node is ReturnStmt r) Check(r.Value, m.Symbol.ReturnType, "handed back");
                if (node is AssignStmt { Target: NameExpr { Symbol: VariableSymbol { IsLocal: false } } } kept)
                    Check(kept.Value, kept.Target.Type, "kept in a class variable");
            }
            Check(m.Result, m.Symbol.ReturnType, "handed back");
        }

        /// <summary>Text that doesn't fit is an error when it runs; for a literal, it's known now.</summary>
        void CheckLiteralFits(StringExpr literal, Expr target)
        {
            int holds = target.Type.IsInlineText ? target.Type.Room - 1
                : target is NameExpr { Symbol: VariableSymbol { Grows: false, TextRef: false, Capacity: > 0 } v } ? v.Capacity - 1
                : -1;
            // (a character past ASCII is more than one byte, and room is in bytes)
            string size = literal.Value.Any(c => c > 127) ? $"{literal.Value.Length} bytes" : $"{literal.Value.Length} characters";
            if (holds >= 0 && literal.Value.Length > holds)
                Error(literal.Span, $"this text is {size}, and '{Describe(target)}' holds {holds}; give it more room, or use Cut.Into (use user.cut) if losing the rest is meant");
        }

        /// <summary>An array made from a pointer has no place of its own to live, so it only goes to a method that takes an array.</summary>
        void CheckPointerViews(ProgramNode program)
        {
            foreach (ClassDecl cls in program.Classes)
            {
                file = cls.File;
                foreach (Node node in cls.Body.Concat(cls.Methods.SelectMany(m => m.Body)).SelectMany(SyntaxWalker.Nodes).Concat(cls.Methods.Where(m => m.Result != null).SelectMany(m => SyntaxWalker.Nodes(m.Result!))))
                    if (node is PointerViewExpr { Passed: false } view && !view.Type.IsError)
                        Error(view.Span, "an array made with `as` can only be passed to a method that takes an array (u8 bytes[])");
            }
        }

        /// <summary>
        /// A method that writes to a str parameter with no default (str into;) writes the caller's
        /// own text, so the caller has to give it a str, not a literal, a ptr&lt;u8&gt; or a number.
        /// A parameter counts as written when the method assigns or adds to it, sets a character
        /// of it, asks into it, or hands it to another method that writes it.
        /// </summary>
        /// <summary>
        /// Code another thread runs (a method given by address to Threads.Start or Cores.Run, and
        /// the methods it calls) shares the class variables with everything else: a write to one
        /// outside a locked block (or an atomic step) is warned about, since another thread may
        /// read or write it at the same moment. An element of an array isn't: that's how each
        /// thread keeps a result of its own (sums:part is sum;). A call counts wherever it is: in
        /// the method's [end: value] as well, and by nothing but its name in parentheses, (Next)
        /// and (list.Count) (since 1.5: before, what those reached wasn't looked at, as the
        /// assessment of PHI Media found). A method gets one warning, with all it writes, and that
        /// says it may be fine: what keeps two threads apart needn't be a lock (one that has ended,
        /// say), and that can't be seen here.
        /// </summary>
        void CheckThreadWrites()
        {
            var methods = units.Values.SelectMany(u => u.Methods).ToList();
            var runs = new Dictionary<MethodSymbol, string>();      // a method, and what runs it
            var queue = new Queue<MethodSymbol>();

            void Entries(IEnumerable<Node> nodes)
            {
                foreach (Node n in nodes)
                {
                    (object? callee, List<Expr>? args) = n switch
                    {
                        CallStmt c => (c.Resolved, c.Arguments),
                        CallExpr c => (c.Resolved, c.Arguments),
                        _ => (null, null),
                    };
                    if (args == null || !Runner(callee, out string runner)) continue;
                    foreach (Expr a in args)
                        if (a is AddrExpr { Method: MethodSymbol work } && runs.TryAdd(work, runner))
                            queue.Enqueue(work);
                }
            }
            foreach (var cls in classScopes.Keys) Entries(cls.Body.SelectMany(SyntaxWalker.Nodes));
            foreach (MethodSymbol m in methods) Entries(CodeOf(m));

            // and every method that code calls
            while (queue.Count > 0)
            {
                MethodSymbol m = queue.Dequeue();
                foreach (Node n in CodeOf(m))
                    if (Moves.CalledBy(n) is MethodSymbol called && !Runner(called, out _) && runs.TryAdd(called, runs[m]))
                        queue.Enqueue(called);
            }

            HashSet<MethodSymbol> held = CalledHoldingALock(methods);
            foreach (var (m, runner) in runs)
            {
                if (held.Contains(m)) continue;
                List<Node> nodes = m.Decl.Body.SelectMany(SyntaxWalker.Nodes).ToList();
                HashSet<Node> guarded = WithALock(nodes);
                var written = new List<string>();                   // each once, in the order they're written
                Expr? first = null;
                foreach (Node n in nodes)
                {
                    if (guarded.Contains(n)) continue;
                    Expr? target = n switch
                    {
                        AssignStmt a => a.Target,
                        StringBuildStmt s => s.Target,
                        AppendStmt a => a.Target,
                        ArrayAssignStmt a => a.Target,
                        SetLengthStmt s => s.Array,
                        ObjectAssignStmt o => o.Target,
                        _ => null,
                    };
                    if (target == null || ClassVariableWritten(target) is not string name) continue;
                    first ??= target;
                    if (!written.Contains(name)) written.Add(name);
                }
                if (first == null) continue;
                string names = string.Join(", ", written.Take(written.Count - 1).Select(w => $"'{w}'"));
                names += (names != "" ? " and " : "") + $"'{written[^1]}'";
                bool one = written.Count == 1;
                string them = one ? "it" : "them";
                file = m.Decl.File;
                diagnostics.Warning(file, first.Span,
                    $"{runner} runs {m.Decl.Name} on another thread, which shares {names} with the rest of the program. This may be fine: " +
                    $"PHI can't see whether two threads ever use {them} at the same moment. If that can happen, write {them} in a locked block " +
                    $"or with atomic, or use {(one ? "a variable" : "variables")} of the method's own instead");
            }
        }

        /// <summary>Whether a call's of what starts a thread, and which.</summary>
        static bool Runner(object? callee, out string name)
        {
            name = callee is MethodSymbol m ? m.Name : "";              // (a method's name is in full: Class.Name)
            return name is "Threads.Start" or "Cores.Run";
        }

        /// <summary>
        /// What in some code runs with a lock held: what's in a locked block, and what's between a
        /// CoreLock's Take and its Give (proc.corelock, which the kernel's file system has), from the
        /// first to the last, as a way out in between gives it back too.
        /// </summary>
        static HashSet<Node> WithALock(List<Node> nodes)
        {
            static bool Calls(Node n, string name) => n is CallStmt { Resolved: MethodSymbol m } && m.Name == name;
            var held = new HashSet<Node>(nodes.OfType<LockedStmt>().SelectMany(l => l.Body.SelectMany(SyntaxWalker.Nodes)));
            int take = nodes.FindIndex(n => Calls(n, "CoreLock.Take")), give = nodes.FindLastIndex(n => Calls(n, "CoreLock.Give"));
            if (take >= 0 && give > take) held.UnionWith(nodes.GetRange(take + 1, give - take - 1));
            return held;
        }

        /// <summary>Everything in a method's code, its [end: value] too.</summary>
        static IEnumerable<Node> CodeOf(MethodSymbol m) =>
            m.Decl.Body.SelectMany(SyntaxWalker.Nodes).Concat(m.Decl.Result != null ? SyntaxWalker.Nodes(m.Decl.Result) : Enumerable.Empty<Node>());

        /// <summary>
        /// The methods that only ever run with a lock held: every call of one is inside a locked
        /// block, or in a method that's one of these itself (since 1.2.1: before, a method that
        /// wrote shared variables was warned about whatever its callers held, as the assessment of
        /// PHI Media found). One whose address is taken may be called from anywhere, so it isn't;
        /// nor is one nothing calls. Worked out from all of them held, taking away each with a
        /// call that isn't, until none goes. A call as the program starts, before anything has
        /// started a thread, has nothing to be locked against, and doesn't take one away: the
        /// classes' own code runs in their order, a used file's first, so that's each class's up to
        /// the first with a call that leads to Threads.Start or Cores.Run (since 1.5: the kernel's
        /// disk and file system are set up like that).
        /// </summary>
        HashSet<MethodSymbol> CalledHoldingALock(List<MethodSymbol> methods)
        {
            var sites = new Dictionary<MethodSymbol, List<(MethodSymbol? Caller, int Class, bool Locked)>>();
            var anywhere = new HashSet<MethodSymbol>();
            void Look(IEnumerable<Node> code, MethodSymbol? caller, int cls)
            {
                var nodes = code.ToList();
                HashSet<Node> locked = WithALock(nodes);
                foreach (Node n in nodes)
                {
                    if (n is AddrExpr { Method: MethodSymbol taken }) anywhere.Add(taken);
                    if (Moves.CalledBy(n) is not MethodSymbol called) continue;
                    if (!sites.TryGetValue(called, out var list)) sites[called] = list = new();
                    list.Add((caller, cls, locked.Contains(n)));
                }
            }
            int classes = 0;
            foreach (var cls in classScopes.Keys) Look(cls.Body.SelectMany(SyntaxWalker.Nodes), null, classes++);
            foreach (MethodSymbol m in methods) Look(CodeOf(m), m, -1);

            // the first class whose own code may start a thread (if none's seen to, any of them might)
            var starts = new HashSet<MethodSymbol>(sites.Keys.Where(m => Runner(m, out _)));
            var queue = new Queue<MethodSymbol>(starts);
            int first = classes;
            while (queue.Count > 0)
                if (sites.TryGetValue(queue.Dequeue(), out var from))
                    foreach (var (caller, cls, _) in from)
                    {
                        if (caller == null) first = Math.Min(first, cls);
                        else if (starts.Add(caller)) queue.Enqueue(caller);
                    }
            if (first == classes) first = 0;

            var held = new HashSet<MethodSymbol>(methods.Where(m => sites.ContainsKey(m) && !anywhere.Contains(m)));
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (MethodSymbol m in held.ToList())
                    if (sites[m].Any(s => !s.Locked && (s.Caller == null ? s.Class >= first : !held.Contains(s.Caller))))
                    {
                        held.Remove(m);
                        changed = true;
                    }
            }
            return held;
        }

        /// <summary>The class variable a write changes (whole, or a field of it), or null: a method's
        /// own variable, through a pointer, or an element of an array.</summary>
        static string? ClassVariableWritten(Expr target) => target switch
        {
            NameExpr { Symbol: VariableSymbol { IsLocal: false } v } => v.Name,
            NameExpr { Symbol: FieldPathSymbol { Root.IsLocal: false } f } => f.Root.Name,
            MemberExpr m => ClassVariableWritten(m.Target),
            _ => null,
        };

        void CheckTextArguments()
        {
            var bodies = classScopes.Keys.SelectMany(c => c.Methods.Where(m => m.Symbol != null).Select(m => (c.File, m.Body))
                                                           .Append((c.File, c.Body))).ToList();
            var written = new HashSet<VariableSymbol>();

            // a compiled library's method has no body to look in, so its header says
            foreach (MethodDecl m in classScopes.Keys.SelectMany(c => c.Methods).Where(m => m.Symbol != null))
                foreach (string name in m.Writes)
                    if (m.Symbol!.Parameters.FirstOrDefault(p => p.Name == name) is VariableSymbol parameter) written.Add(parameter);

            static VariableSymbol? TextRefOf(Expr? e) => e switch
            {
                NameExpr { Symbol: VariableSymbol { TextRef: true } v } => v,
                IndexExpr { Target: NameExpr { Symbol: VariableSymbol { TextRef: true } v } } => v,
                _ => null,
            };
            static (MethodSymbol? Method, List<Expr> Arguments) CallOf(Node n) => n switch
            {
                CallStmt { Resolved: MethodSymbol m } c => (m, c.Arguments),
                CallExpr { Resolved: MethodSymbol m } c => (m, c.Arguments),
                _ => (null, new List<Expr>()),
            };

            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var (_, body) in bodies)
                    foreach (Node n in body.SelectMany(SyntaxWalker.Nodes))
                    {
                        VariableSymbol? target = n switch
                        {
                            AssignStmt a => TextRefOf(a.Target),
                            StringBuildStmt b => TextRefOf(b.Target),
                            AppendStmt a => TextRefOf(a.Target),
                            AskStmt a => TextRefOf(a.Target),
                            _ => null,
                        };
                        if (target != null && written.Add(target)) changed = true;

                        (MethodSymbol? callee, List<Expr> arguments) = CallOf(n);
                        if (callee == null) continue;
                        for (int i = 0; i < Math.Min(arguments.Count, callee.Parameters.Count); i++)
                            if (written.Contains(callee.Parameters[i]) && TextRefOf(arguments[i]) is VariableSymbol passed && written.Add(passed))
                                changed = true;
                    }
            }
            foreach (VariableSymbol parameter in written) parameter.Written = true;

            foreach (var (source, body) in bodies)
            {
                file = source;
                foreach (Node n in body.SelectMany(SyntaxWalker.Nodes))
                {
                    (MethodSymbol? callee, List<Expr> arguments) = CallOf(n);
                    if (callee == null) continue;
                    for (int i = 0; i < Math.Min(arguments.Count, callee.Parameters.Count); i++)
                    {
                        VariableSymbol p = callee.Parameters[i];
                        if (!written.Contains(p) || IsWritableText(arguments[i])) continue;
                        Error(arguments[i].Span, $"{callee.Decl.Name} writes '{p.Name}', so it needs a str to write into (a str variable or field), " +
                                                 $"not {WhatText(arguments[i])}");
                    }
                }
            }
        }

        /// <summary>What an argument is, for an error that says it can't be written into.</summary>
        static string WhatText(Expr e) => e switch
        {
            StringExpr => "a string literal",
            CallExpr or NameExpr { Call: not null } or MemberExpr { Call: not null } => "a method's result",
            _ when e.Type.IsPointer => $"'{Describe(e)}', {A(e.Type)}",
            _ when !e.Type.IsString => "a number",
            _ => $"'{Describe(e)}'",
        };

        /// <summary>A str that can be written: a str variable, a str field, or an element of a str array.</summary>
        static bool IsWritableText(Expr e) => e.Type.IsString && e switch
        {
            NameExpr { Symbol: VariableSymbol { Type.IsArray: false } } => true,
            NameExpr { Symbol: FieldPathSymbol or SelfFieldSymbol or PathSymbol } => e.Type.IsInlineText || e.Type.IsHeapText,
            MemberExpr { Call: null } => e.Type.IsInlineText || e.Type.IsHeapText,
            IndexExpr { Target.Type.IsArray: true } => true,
            _ => false,
        };

        /// <summary>value.Method, where value is a struct with that method.</summary>
        bool IsStructMethodName(string name, Scope scope)
        {
            int dot = name.LastIndexOf('.');
            if (dot <= 0) return false;
            PhiType? t = Lookup(name[..dot], scope) switch
            {
                VariableSymbol v => v.Type,
                FieldPathSymbol f => f.Type,
                SelfFieldSymbol s => s.Type,
                PathSymbol p => p.Type,
                _ => null,
            };
            return t != null && FieldsOf(t) is StructSymbol fields && HasMethod(fields, name[(dot + 1)..], scope);
        }

        /// <summary>A struct's method, or one its interface asks for.</summary>
        bool HasMethod(StructSymbol s, string name, Scope scope) =>
            s.IsInterface ? s.Decl.Methods.Any(m => m.Name == name) : FindStructMethod(s, name, scope) != null;

        /// <summary>The struct whose fields and methods x.name reaches: x's own, or through a ptr&lt;T&gt; to one.</summary>
        static StructSymbol? FieldsOf(PhiType t) =>
            t.Fields ?? (t.IsPointer && !t.IsArray && t.Pointee!.IsStruct ? t.Pointee.Struct : null);

        /// <summary>
        /// A method by its whole name. While the classes are being declared, one that's still to
        /// come is declared here, when it's asked for: the x of while each x in r.list (r a ref)
        /// and in (Shelf.Pick: b).marks has the type of what's gone through, which takes the
        /// ref's Live and Shelf's Pick to work out, whichever class comes first.
        /// </summary>
        bool MethodNamed(UnitKind unit, string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MethodSymbol? method)
        {
            if (methodsByFullName.TryGetValue((unit, name), out method)) return true;
            if (!methodsToCome.TryGetValue((unit, name), out var wanted)) return false;
            SourceFile was = file;
            DeclareBody(wanted.Scope);
            if (wanted.Method.Symbol == null) DeclareMethodOf(wanted.Scope, wanted.Method);
            file = was;
            return methodsByFullName.TryGetValue((unit, name), out method);
        }

        /// <summary>The methods called `name` in any class of a unit.</summary>
        List<KeyValuePair<(UnitKind, string), MethodSymbol>> MethodsCalled(UnitKind unit, string name)
        {
            foreach (var (of, full) in methodsToCome.Keys.Where(k => k.Item1 == unit && k.Item2.EndsWith("." + name)).ToList())
                MethodNamed(of, full, out _);
            return methodsByFullName.Where(p => p.Key.Item1 == unit && p.Key.Item2.EndsWith("." + name)).ToList();
        }

        /// <summary>Every class's names are being declared: some may still be to come.</summary>
        bool declaring;

        /// <summary>Declares a class's own variables, once.</summary>
        void DeclareBody(Scope scope)
        {
            if (!bodiesDeclared.Add(scope.Class)) return;
            file = scope.Class.File;
            // as in a method: a name declared again in a separate block is a variable of its own
            DeclareLocals(scope, scope.Class.Body);
            NewObjectsNeverReached(scope.Class);
        }

        void DeclareMethodOf(Scope scope, MethodDecl m)
        {
            methodsToCome.Remove((scope.Unit, $"{scope.Class.Name}.{m.Name}"));
            int said = diagnostics.Count;
            file = m.File;
            DeclareMethod(scope, m);
            file = scope.Class.File;
            HoldTemplateMethodErrors(scope.Class, m, said);
        }

        /// <summary>The method `name` of a struct, if it has one in this unit.</summary>
        MethodSymbol? FindStructMethod(StructSymbol s, string name, Scope scope)
        {
            if (!MethodNamed(scope.Unit, $"{s.Name}.{name}", out MethodSymbol? m) || m.Decl.Owner.ForStruct?.Symbol != s) return null;
            NoteUse(m, scope);
            return m;
        }

        /// <summary>addr receiver, for a struct method's self.</summary>
        Expr SelfArgument(Expr receiver, Scope scope)
        {
            if (receiver.Type.IsPointer) return receiver; // call p.Add; already has the address
            // ((Make: 4).Twice: a call's new object has no address until it's stored, which is said already)
            if (saidStoreFirst.Contains(receiver)) return new NumberExpr { Value = 0, Span = receiver.Span, Type = PhiType.PointerTo(receiver.Type.Struct is StructSymbol s ? PhiType.Of(s) : PhiType.U8) };
            var self = new AddrExpr { Operand = receiver, Span = receiver.Span };
            BindAddr(self, scope);
            SettlePlace(self, scope);
            return self;
        }

        /// <summary>What a method takes and returns, as a method&lt;...&gt; type would say it.</summary>
        MethodSignature SignatureOf(MethodSymbol m)
        {
            PhiType result = ReturnTypeOf(m);
            return new MethodSignature(m.Parameters.Select(p => p.Type.IsString ? PhiType.Str : p.Type).ToList(),
                                       ResultKind(result),
                                       m.Parameters.Select(p => p.TextRef).ToList());
        }

        /// <summary>What a method value's result is, as its type says it: a number of any size is an
        /// int (as a call by name hands it back in a register), but a pointer or a method value keeps
        /// its type, which is as wide as an address (it was an int too, and lost its top half in 64-bit
        /// code).</summary>
        /// <remarks>
        /// A u32 keeps its type too: as an int, one of 2 billion or more was a negative number to
        /// whatever used it (stored in a u32 it stopped the program, "a negative number can't be
        /// a u32"; compared or divided, it was wrong). Found by tests/number_widths, 2026-11-30.
        /// </remarks>
        static PhiType ResultKind(PhiType result) =>
            result.IsNumeric && !result.IsPointer && !result.IsMethod && result != PhiType.U32 ? PhiType.Int : result;

        // ---------------------------------------------------------------- str results

        /// <summary>
        /// The room a str-returning method needs for its result: enough for the largest of the
        /// values it can return. The caller passes a buffer this big (see the code generator).
        /// </summary>
        void WorkOutResultCapacities()
        {
            foreach (BoundUnit unit in units.Values)
                foreach (MethodSymbol m in unit.Methods)
                    if (m.ReturnType.IsString) ResultCapacityOf(m, new HashSet<MethodSymbol>());
        }

        /// <summary>A method that returns its own result (directly or through others) gets a default.</summary>
        const int DefaultResultCapacity = 256;

        int ResultCapacityOf(MethodSymbol m, HashSet<MethodSymbol> busy)
        {
            if (m.ResultCapacity > 0) return m.ResultCapacity;
            if (!busy.Add(m)) return DefaultResultCapacity;

            var values = new List<Expr>(m.ReturnValues);
            if (m.Decl.Result != null) values.Add(m.Decl.Result);
            int capacity = values.Select(v => StrCapacity(v, busy)).DefaultIfEmpty(1).Max();

            busy.Remove(m);
            m.ResultCapacity = capacity;
            return capacity;
        }

        /// <summary>The bytes (with the zero) a str-valued expression can need.</summary>
        int StrCapacity(Expr e, HashSet<MethodSymbol> busy) => e switch
        {
            StringExpr s => s.Value.Length + 1,
            _ when e.Type.IsInlineText => e.Type.Room,
            NameExpr { Symbol: VariableSymbol { Grows: true } } => DefaultResultCapacity,
            NameExpr { Symbol: VariableSymbol v } => v.Capacity,
            NameExpr { Call: CallExpr { Resolved: MethodSymbol m } } => ResultCapacityOf(m, busy),
            IndexExpr { Target: NameExpr { Symbol: VariableSymbol v } } => v.Capacity,
            CallExpr { Resolved: MethodSymbol m } => ResultCapacityOf(m, busy),
            _ when e.Type.IsNumeric => 12, // a number written out as text
            _ => DefaultResultCapacity,
        };


        // ---------------------------------------------------------------- structs

        /// <summary>enum.Name { ... }: each name gets its number, one more than the last unless it says.</summary>
        void DeclareEnums(List<EnumDecl> decls)
        {
            foreach (EnumDecl d in decls)
            {
                file = d.File;
                if (Parser.ReservedWords.Contains(d.Name))
                {
                    Error(d.Span, Parser.KeywordNameMessage(d.Name, "enum"));
                    continue;
                }
                var symbol = new EnumSymbol { Name = d.Name, Decl = d };
                d.Symbol = symbol;
                if (!enums.TryAdd(d.Name, symbol))
                {
                    Error(d.Span, $"an enum named {d.Name} already exists");
                    continue;
                }

                long next = 0;
                foreach (EnumMember m in d.Members)
                {
                    if (m.Value != null)
                    {
                        if (m.Value is NumberExpr) m.Value.Type = PhiType.Int;
                        long? value = ConstantFolder.Evaluate(m.Value);
                        if (value == null)
                        {
                            Error(m.Value.Span, "an enum's value must be a number");
                            continue;
                        }
                        next = value.Value;
                    }
                    if (next < int.MinValue || next > int.MaxValue)
                    {
                        Error(m.Value?.Span ?? m.Span, $"{d.Name}.{m.Name} would be {next}, and an enum's values are ints ({int.MinValue} to {int.MaxValue})");
                        next = 0;
                    }
                    if (symbol.Members.Any(x => x.Name == m.Name))
                        Error(m.Span, $"{d.Name} already has a value named {m.Name}");
                    else
                        symbol.Members.Add((m.Name, next));
                    next++;
                }
                if (d.Members.Count == 0) Error(d.Span, $"enum {d.Name} needs at least one value");
            }
        }

        void DeclareStructs(List<StructDecl> decls, List<StructAlias> aliases)
        {
            foreach (StructDecl d in decls)
            {
                file = d.File;
                if (Parser.ReservedWords.Contains(d.Name))
                {
                    Error(d.Span, Parser.KeywordNameMessage(d.Name, "struct"));
                    continue;
                }
                var symbol = new StructSymbol { Name = d.Name, Decl = d };
                if (enums.ContainsKey(d.Name) || !structs.TryAdd(d.Name, symbol))
                {
                    Error(d.Span, $"a struct, interface or enum named {d.Name} already exists");
                    continue;
                }
                d.Symbol = symbol;
            }

            // struct.Texture2D is Texture: another name for a struct, wherever a type is named
            foreach (StructAlias alias in aliases)
            {
                file = alias.File;
                if (Parser.ReservedWords.Contains(alias.Name)) Error(alias.Span, Parser.KeywordNameMessage(alias.Name, "struct"));
                else if (!structs.TryGetValue(alias.Target, out StructSymbol? named) && !structAliases.TryGetValue(alias.Target, out named))
                    Error(alias.Span, $"{alias.Name} is to be another name for {alias.Target}, and there's no struct named that (above this line or in a file used)");
                else if (named.IsInterface) Error(alias.Span, $"{alias.Target} is an interface: another name is for a struct");
                else if (enums.ContainsKey(alias.Name) || structs.ContainsKey(alias.Name) || !structAliases.TryAdd(alias.Name, named))
                {
                    if (!(structAliases.TryGetValue(alias.Name, out StructSymbol? already) && already == named))
                        Error(alias.Span, $"a struct, interface or enum named {alias.Name} already exists");
                }
            }

            // struct.Circle has Shape: which interfaces each struct has
            int tableStart = 0;
            foreach (StructSymbol s in structs.Values)
            {
                file = s.Decl.File;
                if (s.IsInterface)
                {
                    s.TableStart = tableStart;
                    tableStart += s.Decl.Methods.Count;
                    foreach (MethodDecl m in s.Decl.Methods)
                    {
                        s.Signatures.Add(null);
                        if (s.Decl.Methods.Count(o => o.Name == m.Name) > 1 && s.Decl.Methods.First(o => o.Name == m.Name) != m)
                            Error(m.Span, $"interface {s.Name} already has a method named {m.Name}");
                        // a str with a value is a copy (str name: '';), as in any method; nothing else has one
                        foreach (VarDecl p in m.Parameters.Where(p => p.Values.Count > 0 && p.Type.Name != "str"))
                            Error(p.Values[0].Span, "an interface's parameters have no defaults: a call through it gives every argument");
                    }
                    continue;
                }
                foreach (var (name, span) in s.Decl.Has)
                {
                    if (!structs.TryGetValue(name, out StructSymbol? iface) || !iface.IsInterface)
                    {
                        Error(span, iface == null ? $"unknown interface '{name}'" : $"{name} is a struct, not an interface; has names interfaces (interface.{name} {{ ... }})");
                        continue;
                    }
                    if (s.Interfaces.Contains(iface))
                    {
                        Error(span, $"{s.Name} already has {name}");
                        continue;
                    }
                    s.Interfaces.Add(iface);
                    iface.Members.Add(s);
                }
            }

            // (a field with more than one size, int grid[3][2], makes a struct of its own: RowsOf)
            foreach (StructSymbol s in structs.Values.ToList()) Layout(s);
            foreach (StructSymbol s in structs.Values.ToList()) FindOwnedSlots(s);
        }

        /// <summary>
        /// A when's is Player p (or is Player), where Player is a struct: a branch for when an
        /// interface value holds one, with p as that Player inside it. Done once the structs are
        /// known and before names are declared, since p is declared like any variable.
        /// </summary>
        void FindTypeBranches(ProgramNode program)
        {
            foreach (WhenStmt w in SyntaxWalker.Nodes(program).OfType<WhenStmt>().ToList())
                foreach (WhenBranch branch in w.Branches)
                {
                    if (branch.Values is not [NameExpr type, ..] || branch.Values.Count > 2) continue;
                    if (type.Name.Contains('.') || !structs.TryGetValue(type.Name, out StructSymbol? s) || s.IsInterface) continue;
                    if (branch.Values.Count == 2 && (branch.Values[1] is not NameExpr name || name.Name.Contains('.'))) continue;
                    branch.TypeName = type.Name;
                    branch.TypeSpan = type.Span;
                    if (branch.Values.Count == 2)
                    {
                        var n = (NameExpr)branch.Values[1];
                        branch.Body.Insert(0, Parser.NarrowedDecl(w.Subject, type.Name, type.Span, n.Name, n.Span));
                    }
                    branch.Values.Clear();
                }
        }

        /// <summary>How a value was written, near enough for a message: a literal in quotes, a name as it is.</summary>
        static string DescribeValue(Expr e) => e switch
        {
            StringExpr s => $"'{s.Shown}'",
            NumberExpr n => n.Value.ToString(),
            NameExpr n => n.Name,
            _ => "...",
        };

        /// <summary>
        /// list has x: an array of numbers, texts, structs or objects, and a value of the same kind;
        /// text has 'abc' (or a chr): a str or ptr&lt;u8&gt;, and the text (or character) to look for.
        /// </summary>
        void BindHas(HasExpr has, Scope scope)
        {
            BindExpr(has.Collection, scope);
            BindExpr(has.Value, scope);
            has.Type = PhiType.Bool;
            PhiType t = has.Collection.Type, v = has.Value.Type;
            if (t.IsError || v.IsError) return;
            if (scope.Unit is UnitKind.Boot or UnitKind.Os)
            {
                Error(has.Span, "has needs 32-bit code (a Kernel or a Program)");
                return;
            }
            static bool Text(PhiType p) => p.IsString || p.IsTextPointer;
            string name = Describe(has.Collection);
            SettleIn(has, has.Collection, scope);
            if (v.IsObject || v.IsStruct) SettleIn(has, has.Value, scope);

            if (!t.IsArray)
            {
                if (!Text(t))
                {
                    Error(has.Collection.Span, $"has asks whether an array holds a value, or a text holds another, and '{name}' is {A(t)}");
                    return;
                }
                if (v.IsChar) has.Kind = HasKind.Character;
                else if (Text(v)) has.Kind = HasKind.Text;
                else Error(has.Value.Span, $"'{name}' is text, so has looks for text or a chr in it, not {A(v)}");
                return;
            }

            PhiType element = t.Element;
            if (element.Kind == TypeKind.Str)
            {
                if (!Text(v)) Error(has.Value.Span, $"'{name}' holds texts, so has looks for text, not {A(v)}");
                has.Kind = HasKind.Texts;
                return;
            }
            if (element.IsObject || element.IsStruct)
            {
                StructSymbol s = element.Struct!;
                if (!(v.IsObject || v.IsStruct) || v.Struct != s)
                    Error(has.Value.Span, $"'{name}' holds {s.Name}s, so has looks for another {s.Name}, not {A(v)}");
                else if (has.Value is not (NameExpr or IndexExpr or MemberExpr) || IsObjectCall(has.Value))
                    Error(has.Value.Span, $"has compares with {A(s.Name)} in a variable, field or element");
                has.Kind = element.IsObject ? HasKind.Objects : HasKind.Structs;
                return;
            }
            if (!element.IsNumeric && !element.IsFloat && !element.IsWide)
            {
                Error(has.Collection.Span, $"has works on arrays of numbers, texts, structs and objects, and '{name}' holds {element}s");
                return;
            }
            if (element.IsEnum && v != element)
            {
                Error(has.Value.Span, $"'{name}' holds {element}s, so has looks for one of them (like {element}.{element.Enum!.Members[0].Name}), not {A(v)}");
                return;
            }
            // the value as the elements are: a 64-bit number, or a floating point one (compared as is compares
            // them: 0.0 is -0.0, and nan is nothing), or up to 32 bits
            PhiType wanted = element.IsEnum ? element : element.IsFloat ? PhiType.F64 : element.IsWide ? element : PhiType.Int;
            has.Value = Convert(has.Value, wanted, $"what '{name}' is asked to have");
            has.Kind = HasKind.Numbers;
        }

        /// <summary>
        /// The struct a type test names (is Player p), which has to have the value's interface;
        /// null after an error.
        /// </summary>
        StructSymbol? TypeTested(Expr value, string typeName, Span typeSpan)
        {
            if (value.Type.IsError) return null;
            StructSymbol? held = value.Type.IsObject ? value.Type.Struct : value.Type is { IsPointer: true, Pointee: { IsStruct: true } at } ? at.Struct : null;
            if (held is not { IsInterface: true })
            {
                Error(value.Span, $"is {typeName} asks which struct an interface value holds, and this is {A(value.Type)}");
                return null;
            }
            if (value is not (NameExpr or IndexExpr or MemberExpr))
            {
                Error(value.Span, $"ask which struct a variable, field or element holds");
                return null;
            }
            StructSymbol iface = held;
            if (!structs.TryGetValue(typeName, out StructSymbol? s) || s.IsInterface)
            {
                Error(typeSpan, s == null ? $"unknown struct '{typeName}'" : $"{typeName} is an interface; is names a struct that has {iface.Name}");
                return null;
            }
            if (!s.Interfaces.Contains(iface))
            {
                Error(typeSpan, $"{typeName} doesn't have {iface.Name}, so {A(PhiType.ObjectOf(iface))} never holds one");
                return null;
            }
            return s;
        }

        /// <summary>
        /// The methods a struct's interfaces ask for: each one must be there, take what the
        /// interface says, and return what every other struct with that interface returns.
        /// Called once every method is declared, from the unit struct methods are in.
        /// </summary>
        void CheckInterfaces(Scope scope)
        {
            foreach (StructSymbol iface in structs.Values.Where(s => s.IsInterface))
                for (int i = 0; i < iface.Decl.Methods.Count; i++)
                    InterfaceSignature(iface, i, scope);

            foreach (StructSymbol s in structs.Values.Where(s => s.Typed))
            {
                file = s.Decl.File;
                foreach (StructSymbol iface in s.Interfaces)
                    for (int i = 0; i < iface.Decl.Methods.Count; i++)
                    {
                        MethodDecl wanted = iface.Decl.Methods[i];
                        MethodSymbol? m = FindStructMethod(s, wanted.Name, scope);
                        if (m == null)
                        {
                            Error(s.Decl.Span, $"{s.Name} has {iface.Name}, so it needs a method [{InterfaceHeader(wanted)}]");
                            continue;
                        }
                        MethodSignature? expected = iface.Signatures[i];
                        if (expected == null) continue;
                        MethodSignature own = SignatureOf(m);
                        file = m.Decl.File;
                        if (!own.Parameters.Skip(1).SequenceEqual(expected.Parameters.Skip(1)) || !own.Into.Skip(1).SequenceEqual(expected.Into.Skip(1)))
                            Error(m.Decl.Span, $"{s.Name}.{m.Decl.Name} has to take what {iface.Name} says: [{InterfaceHeader(wanted)}]");
                        // (numbers, characters and pointers are told apart only where the interface says which)
                        else if ((own.Result.IsNumeric ? PhiType.Int : own.Result) != (expected.Result.IsNumeric ? PhiType.Int : expected.Result)
                                 || wanted.DeclaredResult != null && ReturnTypeOf(m).IsPointer != expected.Result.IsPointer)
                            Error(m.Decl.Span, $"{s.Name}.{m.Decl.Name} returns {Returns(ReturnTypeOf(m))}, but {iface.Name}'s {wanted.Name} returns {Returns(expected.Result)}" +
                                               (wanted.DeclaredResult != null ? "" : $" (as {iface.Members[0].Name}.{wanted.Name} does)") + $": every struct with {iface.Name} has to return the same");
                        file = s.Decl.File;
                    }
            }

            static string Returns(PhiType t) => t.Kind == TypeKind.Void ? "nothing" : A(t);
        }

        static string InterfaceHeader(MethodDecl m)
        {
            string result = m.DeclaredResult != null ? $" : {TypeText(m.DeclaredResult)}" : "";
            if (m.Parameters.Count == 0) return m.DeclaredResult != null ? $"{m.Name}:{result}" : m.Name;
            return $"{m.Name}: {string.Join(" ", m.Parameters.Select(p => $"{TypeText(p.Type)} {p.Name}{(p.Values.Count > 0 ? ": ''" : "")};"))}{result}";
        }

        static string TypeText(TypeRef t) => t.Pointee != null ? $"{t.Name}<{TypeText(t.Pointee)}>" : t.Name;

        /// <summary>
        /// What a call through an interface gives: a number is an int, as a method's result is, but
        /// a pointer stays one, whole in 64-bit code, and a chr still prints as a character.
        /// </summary>
        static PhiType InterfaceResult(PhiType t) => t.IsPointer || t.IsChar || !t.IsNumeric ? t : PhiType.Int;

        /// <summary>
        /// What an interface's method i takes (self first, then what the interface says) and
        /// returns: what its header says, or else what the first struct with the interface returns.
        /// </summary>
        MethodSignature? InterfaceSignature(StructSymbol iface, int i, Scope scope)
        {
            if (iface.Signatures[i] is MethodSignature known) return known;
            MethodDecl wanted = iface.Decl.Methods[i];
            SourceFile was = file;
            file = iface.Decl.File;
            // self is the object it holds; then the parameters as a struct method's are seen from
            // outside (a struct is borrowed, a str is a copy unless it's the caller's own text)
            var parameters = new List<PhiType> { PhiType.PointerTo(PhiType.U8) };
            var into = new List<bool> { false };
            foreach (VarDecl p in wanted.Parameters)
            {
                PhiType t = ResolveType(p.Type, null, allowStr: true);
                if (t.IsError) { file = was; return null; }
                if (p.BufferSize != null)
                {
                    Error(p.BufferSize.Span, $"an array parameter takes an array of any length; leave out the size: {p.Name}[]");
                    file = was;
                    return null;
                }
                if (p.Unsized)
                {
                    // int numbers[] (or new Point points[]): the caller's array, of any length
                    parameters.Add((p.IsNew && t.IsStruct ? PhiType.ObjectOf(t.Struct!) : t.IsString ? PhiType.Str : t).OpenOf());
                    into.Add(false);
                    continue;
                }
                parameters.Add(t.IsString ? PhiType.Str : t.IsStruct ? PhiType.ObjectOf(t.Struct!) : t);
                into.Add(t.IsString && p.Values.Count == 0);   // str target; is the caller's own text
            }
            PhiType result;
            if (wanted.DeclaredResult != null)
            {
                // the interface says, so no struct has to: seen as a method's result is
                PhiType declared = ResolveType(wanted.DeclaredResult, null, allowStr: true);
                file = was;
                if (declared.IsError) return null;
                result = declared.IsString ? PhiType.Str : declared.IsStruct ? PhiType.ObjectOf(declared.Struct!) : InterfaceResult(declared);
            }
            else
            {
                // a library's method that doesn't say returns nothing, since it may be the program's
                // structs that have the interface; in a program, nothing could ever run this call
                if (iface.Decl.File.Compiled != null || library != null && iface.Members.Count == 0)
                {
                    file = was;
                    var nothing = new MethodSignature(parameters, PhiType.Void, into);
                    iface.Signatures[i] = nothing;
                    return nothing;
                }
                if (iface.Members.Count == 0) { file = was; return null; }   // nothing has it yet: nothing to call
                MethodSymbol? first = FindStructMethod(iface.Members[0], wanted.Name, scope);
                file = was;
                if (first == null) return null;
                result = InterfaceResult(ReturnTypeOf(first));
            }
            var signature = new MethodSignature(parameters, result, into);
            iface.Signatures[i] = signature;
            return signature;
        }

        /// <summary>
        /// The objects a struct owns: its new fields, and those of the structs stored inside it.
        /// A struct that owns objects can't be an array element, because PHI frees and copies
        /// what it owns one slot at a time.
        /// </summary>
        void FindOwnedSlots(StructSymbol s)
        {
            if (!slotsDone.Add(s)) return;
            s.OwnedSlotsFound = true;   // (from here: a struct that holds itself is an error of its layout, and reads what there is so far)
            file = s.Decl.File;
            foreach (FieldSymbol f in s.Fields)
            {
                if (f.Type.IsObject)
                {
                    s.OwnedSlots.Add(new OwnedSlot(f.Offset, f.Type.Struct!));
                    continue;
                }
                if (f.Type.IsHeapText)
                {
                    s.OwnedSlots.Add(new OwnedSlot(f.Offset, StructSymbol.Text));
                    continue;
                }
                if (f.Type.Open)
                {
                    // an array that grows: its room, and the objects in it
                    s.OwnedSlots.Add(new OwnedSlot(f.Offset, f.Type.IsObjectArray ? f.Type.Struct! : StructSymbol.Elements, f.Type.Element));
                    continue;
                }
                if (f.Type.IsObjectArray)
                {
                    // each element is an object the struct owns
                    for (int i = 0; i < f.Type.Length; i++)
                        s.OwnedSlots.Add(new OwnedSlot(f.Offset + PhiType.AddressSize * i, f.Type.Struct!));
                    continue;
                }
                if (f.Type.Kind != TypeKind.Struct) continue;

                StructSymbol inner = f.Type.Struct!;
                FindOwnedSlots(inner);
                file = s.Decl.File;
                if (!inner.OwnsObjects) continue;
                if (f.Type.IsArray)
                {
                    FieldDecl decl = s.Decl.Fields.First(d => d.Name == f.Name);
                    Error(decl.Span, $"{inner.Name} owns objects (new fields, or arrays without a size), so an array of them has to be objects too: new {inner.Name} {f.Name}[...];");
                    continue;
                }
                // (what's there now: one that holds itself, an error of its layout, adds to its own)
                foreach (OwnedSlot inside in inner.OwnedSlots.ToList())
                    s.OwnedSlots.Add(inside with { Offset = f.Offset + inside.Offset });
            }
        }

        /// <summary>
        /// A class's new object is made when its line is reached, unlike its numbers, its text
        /// and its arrays that start with nothing in them, which are there from the start. So one declared below where the class's own code
        /// always ends (an exit, or a while true that nothing breaks out of) is never made, and
        /// the methods that use it would find it empty.
        /// </summary>
        void NewObjectsNeverReached(ClassDecl cls)
        {
            Stmt? ends = null;
            foreach (Stmt statement in cls.Body)
            {
                if (ends == null)
                {
                    if (statement is ExitStmt
                        || statement is WhileStmt { Condition: BoolExpr { Value: true } } forever && !SyntaxWalker.Nodes(forever).Any(n => n is BreakStmt))
                        ends = statement;
                    continue;
                }
                // (an array of objects with a size is made there too; one that starts with none isn't)
                if (statement is not VarDecl { IsNew: true, Unsized: false, Filled: false, AtAddress: null } d) continue;
                if (!structs.TryGetValue(d.Type.Name, out StructSymbol? made) || made.IsInterface) continue;
                int line = cls.File.GetLocation(ends.Span.Start).Line;
                Error(d.Span, $"{d.Name} would never be made: a new object is made when its line is reached, and {cls.Name}'s own code always ends at the {(ends is ExitStmt ? "exit" : "while true")} on line {line}. Move this line above that");
            }
        }

        /// <summary>
        /// Whether a struct will own objects, asked while structs are still being laid out
        /// (OwnedSlots comes after). One whose layout isn't finished is on the way to the
        /// field that asks, which is an array that grows: it owns that.
        /// </summary>
        bool WillOwnObjects(StructSymbol s)
        {
            if (s.OwnedSlotsFound && s.OwnsObjects || layingOut.Contains(s)) return true;
            if (!s.LayoutDone) Layout(s);
            // (two structs that hold each other, an error of their layout, are asked about once)
            if (!askedOwning.Add(s)) return false;
            bool owns = s.Fields.Any(f => f.Type.IsObject || f.Type.IsHeapText || f.Type.Open || f.Type.IsObjectArray
                                          || f.Type.Kind == TypeKind.Struct && WillOwnObjects(f.Type.Struct!));
            askedOwning.Remove(s);
            return owns;
        }

        /// <summary>The structs WillOwnObjects is being asked about.</summary>
        readonly HashSet<StructSymbol> askedOwning = new();

        /// <summary>
        /// The type of one element of an array with more than one size: for int table[3][2] a
        /// row, the struct int[2] with one field, its cells; for [4][3][2] a row of rows. Made
        /// here the first time a size is used, and the same struct every time after. Null (and
        /// an error) when a size isn't a number known when the program is built, or the
        /// elements aren't numbers or plain structs.
        /// </summary>
        PhiType? RowsOf(PhiType element, TypeRef written, List<Expr> sizes, Scope? scope)
        {
            if (element.IsStruct)
            {
                // (one that holds itself this way is an error of its layout, as with one size)
                int said = diagnostics.Count;
                Layout(element.Struct!);
                if (diagnostics.Count > said) return null;
            }
            if (element.IsString || element.IsObject || element.IsArray || element.IsStruct && WillOwnObjects(element.Struct!))
            {
                Error(written.Span, $"an array of more than one size holds numbers, pointers or plain structs, kept in place, and this is {A(element)}");
                return null;
            }
            PhiType type = element;
            TypeRef typeRef = written;
            SourceFile inFile = file;
            for (int i = sizes.Count - 1; i >= 0; i--)
            {
                int? n = ConstantCount(sizes[i], scope);
                if (n == null) return null;
                if (n <= 0 || !FitsMemory(type, n.Value, sizes[i].Span))
                {
                    if (n <= 0) Error(sizes[i].Span, "a size is at least 1");
                    return null;
                }
                string name = $"{type}[{n}]";
                if (!structs.TryGetValue(name, out StructSymbol? row))
                {
                    var decl = new StructDecl { File = inFile, Name = name, Span = sizes[i].Span, IsRow = true };
                    decl.Fields.Add(new FieldDecl { Type = typeRef, Name = RowCells, Count = new NumberExpr { Value = n.Value, Span = sizes[i].Span }, Span = sizes[i].Span, Text = sizes[i].Span });
                    row = new StructSymbol { Name = name, Decl = decl };
                    decl.Symbol = row;
                    structs[name] = row;
                    Layout(row);
                    FindOwnedSlots(row);
                    file = inFile;
                }
                type = PhiType.Of(row);
                typeRef = new TypeRef { Name = name, Span = sizes[i].Span };
            }
            return type;
        }

        /// <summary>The one field of a row (see RowsOf): no program can write this name.</summary>
        const string RowCells = "cells of the row";

        // ================================================================ refs
        //
        // A `ref Node` is a Ref<Node> kept in place (lib/phi/lang/ref.phi): where the object is and
        // the heap's count for it. What's done with one is written here as calls of that struct's
        // methods and uses of the pointer (r.Live) gives, so nothing after the binder knows a ref
        // from any other struct: r.tag is (r.Live).tag, r exists is (r.Live) exists, r is x as ref
        // is call r.To: addr x. One ref copied into another and two compared are a struct's.

        /// <summary>A ref: lang/ref.phi's Ref&lt;Item&gt;, in place or lent to a method.</summary>
        static bool IsRefCell(PhiType t) =>
            !t.IsArray && t.Kind is TypeKind.Struct or TypeKind.Object && t.Struct is StructSymbol s && Parser.IsRefName(s.Name)
            && s.Find("spot") is { Type.IsPointer: true } && s.Find("count") != null;

        /// <summary>The struct a ref refers to: Node, for a ref Node.</summary>
        static StructSymbol? RefersTo(PhiType t) => IsRefCell(t) ? t.Struct!.Find("spot")!.Type.Pointee!.Struct : null;

        /// <summary>
        /// A ref that goes where a ref to wanted does: one to the same struct, or, where wanted is
        /// an interface, one to a struct that has it (ref Node n: number;  with number a ref
        /// Number, and struct.Number has Node). Both are the same two fields, so it goes as it is.
        /// </summary>
        static bool RefFits(StructSymbol? given, StructSymbol? wanted)
        {
            if (given == wanted) return true;
            if (given == null || wanted == null || !Parser.IsRefName(given.Name) || !Parser.IsRefName(wanted.Name)) return false;
            return Has(RefersTo(PhiType.Of(given)), RefersTo(PhiType.Of(wanted)));
        }

        /// <summary>of is iface, or a struct that has it.</summary>
        static bool Has(StructSymbol? of, StructSymbol? iface) =>
            of != null && iface != null && (of == iface || iface.IsInterface && of.Interfaces.Contains(iface));

        /// <summary>
        /// Where the object a ref refers to is, as a pointer to it: (r.Live), which is 0 when the
        /// object has been freed since (or none was set), so using it is the error an empty
        /// object's use is; in unsafe, (r.Trusted), which doesn't ask the heap. A ref to an
        /// interface is asked for (r.Held): what it refers to has to say which struct it is, which
        /// a struct a class keeps in place doesn't.
        /// </summary>
        Expr ThroughRef(Expr cell, Scope scope, bool asInterface = false)
        {
            var live = new MemberExpr
            {
                Target = cell, Member = unsafeDepth > 0 ? "Trusted" : asInterface || RefersTo(cell.Type)!.IsInterface ? "Held" : "Live", MemberSpan = cell.Span, Span = cell.Span, InParens = true, OfRef = true,
            };
            BindExpr(live, scope);
            return live;
        }

        /// <summary>call r.To: addr x;  call r.Clear;  one of the ref's own methods, as a statement.</summary>
        Stmt RefCall(Expr cell, string method, Expr? argument, Span span, Scope scope, bool classLevel)
        {
            var call = new CallStmt
            {
                Callee = method, CalleeSpan = span, Span = span,
                CalleeTarget = new MemberExpr { Target = cell, Member = method, MemberSpan = span, Span = span, OfRef = true },
            };
            if (argument != null) call.Arguments.Add(argument);
            return BindStatement(call, scope, classLevel);
        }

        /// <summary>
        /// r is x as ref;  r is empty;  as calls of the ref's methods. Null for anything else: one
        /// ref copied into another is a struct's copy, and what can't go in a ref is said where
        /// any assignment's wrong value is.
        /// </summary>
        Stmt? BindRefAssign(AssignStmt assign, Scope scope)
        {
            Expr cell = assign.Target;
            if (assign.Values is { Count: > 1 }) return null;
            if (assign.Value is EmptyExpr)
                return RefCall(cell, "Clear", null, assign.Span, scope, classLevel: false);
            StructSymbol wanted = RefersTo(cell.Type)!;
            // r is new Node;  an object made for the ref: nobody's, there until it's freed through a ref (free r;)
            if (assign.Value is NewExpr fresh)
            {
                BindExpr(fresh, scope);
                if (fresh.Type.IsError) return assign;
                if (fresh.Count != null)
                    Error(fresh.Span, $"'{Describe(cell)}' is {A(cell.Type)}, which refers to one {wanted.Name}, and this makes an array of them: a ptr<{wanted.Name}> holds an array from new");
                else if (fresh.Type is not { IsPointer: true, Pointee: { IsStruct: true } made1 } || !Has(made1.Struct, wanted))
                    Error(fresh.Span, $"'{Describe(cell)}' is {A(cell.Type)}, and this makes {A(fresh.Type.Pointee ?? fresh.Type)}: new {wanted.Name} makes what it refers to");
                else
                    return RefCall(cell, "Made", made1.Struct == wanted ? fresh : new CastExpr
                    {
                        Operand = fresh, Span = fresh.Span,
                        TargetType = new TypeRef { Name = "ptr", Pointee = new TypeRef { Name = wanted.Name, Span = fresh.Span }, Span = fresh.Span },
                    }, assign.Span, scope, classLevel: false);
                return assign;
            }
            if (assign.Value is not CastExpr { TargetType.Name: "ref" } made)
            {
                // parent is root;  would copy an object, and a ref holds none: 'as ref' says it refers
                // (a call that gives a ref back is stored here, as one that gives any struct is: it's
                // left for the assignment to bind, once. Bound here as well, a struct's method that
                // takes an argument was given the struct it's called on twice, and didn't build.)
                if (HasCall(assign.Value)) return null;
                allowObjectTemp = true;
                BindExpr(assign.Value, scope);
                allowObjectTemp = false;
                // (a method called with nothing, (Make), is known to be a call only now: the assignment says what's wrong with its new object)
                if (HasWrittenCall(assign.Value)) return null;
                if (!assign.Value.Type.IsError && !IsRefCell(assign.Value.Type) && !assign.Value.Type.IsArray
                    && (assign.Value.Type.IsObject || assign.Value.Type.IsStruct) && Has(assign.Value.Type.Struct, wanted))
                {
                    Error(assign.Value.Span, $"'{Describe(cell)}' is {A(cell.Type)}: write '{SourceText(assign.Value)} as ref' for it to refer to that {assign.Value.Type.Struct!.Name} (is alone copies an object, and a ref holds none)");
                    return assign;
                }
                return null;
            }

            Expr of = made.Operand;
            BindExpr(of, scope);
            if (of.Type.IsError) return assign;
            if (IsRefCell(of.Type))
            {
                Error(made.Span, $"'{Describe(of)}' is a ref already: leave 'as ref' out, and one ref is copied into the other");
                return assign;
            }
            if (!Has(FieldsOf(of.Type), wanted) || of.Type.IsArray)
            {
                Error(of.Span, $"'{Describe(cell)}' is {A(cell.Type)}, which refers to {A(wanted.Name)}, and this is {A(of.Type)}");
                return assign;
            }
            if (of.Type.IsPointer)
            {
                Error(of.Span, $"a ref is made from an object or a class's variable, and '{Describe(of)}' is a pointer: PHI can't tell whether what it points at is still there. "
                    + $"An object can be made for a ref from the start ({cell.Type} {Describe(cell).Split('.')[^1]}: new {wanted.Name};), and freed through it");
                return assign;
            }

            // what it's a reference to: an object the heap handed out (the heap's count goes with
            // it), or what's always there, a class's variable kept in place (no count)
            string? how = RefSource(of, scope, out string? why);
            if (how == null)
            {
                Error(of.Span, why!);
                return assign;
            }
            if (how == "ToFixed" && wanted.IsInterface)
            {
                Error(of.Span, $"'{Describe(cell)}' is {A(cell.Type)}, which refers to an object that says which struct it is, and '{Describe(of)}' is kept in place: make it an object (new {of.Type} {Describe(of).Split('.')[^1]};)");
                return assign;
            }
            Expr address = new AddrExpr { Operand = of, Span = of.Span };
            if (FieldsOf(of.Type) != wanted)
                address = new CastExpr { Operand = address, TargetType = new TypeRef { Name = "ptr", Pointee = new TypeRef { Name = wanted.Name, Span = of.Span }, Span = of.Span }, Span = of.Span };
            return RefCall(cell, how, address, assign.Span, scope, classLevel: false);
        }

        /// <summary>
        /// How a ref to this is made: "To" for an object of the heap's, "ToFixed" for what's always
        /// there; null, and why, for what a ref can't be made of.
        /// </summary>
        string? RefSource(Expr of, Scope scope, out string? why)
        {
            why = null;
            VariableSymbol? root = of switch
            {
                NameExpr { Symbol: VariableSymbol v } => v,
                NameExpr { Symbol: FieldPathSymbol f } => f.Root,
                NameExpr { Symbol: PathSymbol p } => p.Root,
                NameExpr { Symbol: SelfFieldSymbol s } => s.Self,
                _ => null,
            };
            bool whole = of is NameExpr { Symbol: VariableSymbol };

            // an object: a new variable, a new field, an element of an array of objects
            if (of.Type.IsObject)
            {
                // (a struct parameter is an object by its type, but it's lent: the method can't know
                // whether it's the heap's, a method's own, or part of something else)
                if (whole && root is { IsParameter: true })
                {
                    why = $"'{Describe(of)}' is lent to this method for the call, and a ref may outlive that: take a ref parameter instead ([{scope.Method?.Decl.Name}: {of.Type} {Describe(of)};] with ref before the type), and the caller gives it one";
                    return null;
                }
                if (whole && root is { Decl.AtAddress: not null }) return "ToFixed";    // memory that's always there
                return "To";
            }

            // a struct kept in place
            if (of.Type.IsStruct)
            {
                if (root != null && !root.IsLocal && !root.IsParameter && of is NameExpr { Symbol: VariableSymbol or FieldPathSymbol })
                    return "ToFixed";       // a class's variable, or a struct inside one: there as long as the program
                if (of is IndexExpr { Target: NameExpr { Symbol: VariableSymbol { IsLocal: false, IsParameter: false } } })
                    return "ToFixed";       // an element of a class's array of structs
                why = root is { IsLocal: true }
                    ? $"'{Describe(of)}' is this method's own, and is gone when the method ends: a ref refers to an object (new {of.Type} ...) or to a class's variable"
                    : $"'{Describe(of)}' is part of something else, and a ref refers to a whole object (a new {of.Type}) or to a class's variable";
                return null;
            }

            why = $"a ref refers to an object or a class's variable, and this is {A(of.Type)}";
            return null;
        }

        /// <summary>
        /// call Adopt: child as ref root as ref;  For each argument written `x as ref`, a ref of
        /// the binder's own set to it just before the call, which the call is then given: the
        /// statements that go first, or null when no argument is one. Only a call that's a
        /// statement: one inside a condition or a value may run many times for the statement's
        /// once, and its ref would be the one made before the first.
        /// </summary>
        List<Stmt>? RefArgumentsFirst(CallStmt call, Scope scope)
        {
            List<Stmt>? first = null;
            for (int k = 0; k < call.Arguments.Count; k++)
            {
                if (call.Arguments[k] is not CastExpr { TargetType.Name: "ref" } made) continue;
                BindExpr(made.Operand, scope);
                if (made.Operand.Type.IsError || IsRefCell(made.Operand.Type) || FieldsOf(made.Operand.Type) is not StructSymbol of
                    || !structs.ContainsKey($"{Parser.RefStruct}<{of.Name}>"))
                    continue;       // (what's wrong with it is said where the argument is bound)
                string name = $"ref#{made.Span.Start}#{structCalls++}";
                var decl = new VarDecl { Type = new TypeRef { Name = $"{Parser.RefStruct}<{of.Name}>", Span = made.Span }, Name = name, NameSpan = made.Span, Span = made.Span };
                DeclareHidden(decl, scope);
                (first ??= new()).Add(decl);
                first.Add(new AssignStmt { Target = new NameExpr { Name = name, Span = made.Span }, Op = AssignOp.Set, Value = made, Span = made.Span });
                call.Arguments[k] = new NameExpr { Name = name, Span = made.Span };
            }
            return first;
        }

        /// <summary>
        /// if n is Number k  or  when n  where n is a ref to an interface: a pointer of the
        /// binder's own to the object n refers to, asked of the heap once however many structs
        /// it's tried against, which the test and the names it gives then use. The statement that
        /// goes first, or null for a test of anything else.
        /// </summary>
        Stmt? RefTested(Stmt stmt, Scope scope)
        {
            Expr? subject = stmt switch
            {
                IfStmt { Condition: IsTypeExpr test } => test.Value,
                WhenStmt w when w.Branches.Any(b => b.TypeName != null) => w.Subject,
                _ => null,
            };
            if (subject is not (NameExpr or IndexExpr or MemberExpr) || HasCall(subject)) return null;
            BindExpr(subject, scope);
            if (HasWrittenCall(subject) || !IsRefCell(subject.Type) || RefersTo(subject.Type) is not { IsInterface: true } iface)
            {
                boundSubjects.Add(subject);         // (bound once: twice would say what's wrong in it twice)
                return null;
            }
            Span at = subject.Span;
            string name = $"ref#held#{structCalls++}";
            var held = new VarDecl
            {
                Type = new TypeRef { Name = "ptr", Pointee = new TypeRef { Name = iface.Name, Span = at }, Span = at }, Name = name, NameSpan = at, Span = at,
            };
            held.Values.Add(new MemberExpr { Target = subject, Member = unsafeDepth > 0 ? "Trusted" : "Held", MemberSpan = at, Span = at, InParens = true, OfRef = true });
            DeclareHidden(held, scope);
            Expr asks = new NameExpr { Name = name, Span = at };      // (one, bound with the test: the names it gives start from it too)
            void Narrow(List<Stmt> body)
            {
                // (its own: a test's name is declared first in what it leads to. Not by being the same value as
                // the subject: a path through refs, walk.inner.held, was cut in each apart)
                if (body.Count > 0 && body[0] is VarDecl { Narrows: not null } d) d.Narrows = asks;
            }
            if (stmt is IfStmt { Condition: IsTypeExpr asked } i)
            {
                asked.Value = asks;
                Narrow(i.Then);
            }
            else if (stmt is WhenStmt choice)
            {
                choice.Subject = asks;
                foreach (WhenBranch branch in choice.Branches) Narrow(branch.Body);
            }
            return held;
        }

        /// <summary>What <see cref="RefTested"/> bound and left as it was.</summary>
        readonly HashSet<Expr> boundSubjects = new();

        // a method that's lent a ref can set it (found is of.parent;), and one that takes a ref to an
        // interface can put any struct's object in it: a ref to one struct is lent to it only when it doesn't

        /// <summary>The ref parameters a method sets, and each one handed on to another method's.</summary>
        readonly HashSet<VariableSymbol> refsSet = new();
        readonly List<(VariableSymbol From, VariableSymbol To)> refsHandedOn = new();

        /// <summary>Each ref to a struct given to a method that takes a ref to an interface the struct has.</summary>
        readonly List<(SourceFile File, Expr Given, PhiType Type, MethodSymbol Method, int Parameter)> refsWidened = new();

        void NoteRefSet(Expr? target)
        {
            if (target is NameExpr { Symbol: VariableSymbol { IsParameter: true } p } && IsRefCell(p.Type)) refsSet.Add(p);
        }

        void NoteRefGiven(Expr given, MethodSymbol method, int k)
        {
            PhiType wanted = method.Parameters[k].Type;
            if (!IsRefCell(given.Type) || !IsRefCell(wanted)) return;
            if (given is NameExpr { Symbol: VariableSymbol { IsParameter: true } p }) refsHandedOn.Add((p, method.Parameters[k]));
            if (given.Type.Struct != wanted.Struct && RefFits(given.Type.Struct, wanted.Struct)) refsWidened.Add((file, given, given.Type, method, k));
        }

        /// <summary>Once every method is bound: a ref lent as an interface's to a method that sets it.</summary>
        void CheckWidenedRefs()
        {
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (from, to) in refsHandedOn)
                    if (refsSet.Contains(to) && refsSet.Add(from)) more = true;
            }
            foreach (var (at, given, type, method, k) in refsWidened)
            {
                if (!method.IsOutside && !refsSet.Contains(method.Parameters[k])) continue;
                file = at;
                string wanted = Parser.RefWritten(method.Parameters[k].Type.Struct!.Name);
                Error(given.Span, $"'{Describe(given)}' is {A(Parser.RefWritten(type.Struct!.Name))}, and {method.Name} {(method.IsOutside ? "may set" : "sets")} its '{method.Parameters[k].Name}', {A(wanted)}, "
                    + $"which could be another struct's: give it {A(wanted)} ({wanted} any: {Describe(given)};)");
            }
        }

        /// <summary>
        /// free r;  where r is a ref: what's asked of the ref ((r.Free): it frees its object if
        /// that's one made for a ref, `ref Node r: new Node;`, and still there), and an error at
        /// this line for each way it can't be: freed already, an owner's to free, or a class's
        /// own variable. Null when what's freed isn't a ref.
        /// </summary>
        List<Stmt>? RefFree(FreeStmt free, Scope scope)
        {
            // (a call isn't bound twice: free of a call's ref says to store it first, where free is bound)
            if (HasCall(free.Pointer)) return null;
            BindExpr(free.Pointer, scope);
            if (free.Pointer.Type.IsError || !IsRefCell(free.Pointer.Type)) return null;
            Span at = free.Span;
            string what = Describe(free.Pointer);
            string name = $"ref#free#{structCalls++}";
            var asked = new VarDecl { Type = new TypeRef { Name = "int", Span = at }, Name = name, NameSpan = at, Span = at };
            asked.Values.Add(new MemberExpr { Target = free.Pointer, Member = "Free", MemberSpan = at, Span = at, InParens = true, OfRef = true });
            DeclareHidden(asked, scope);
            Stmt Refused(int answer, string why)
            {
                var refused = new IfStmt
                {
                    Condition = new BinaryExpr { Op = BinaryOp.Equal, Left = new NameExpr { Name = name, Span = at }, Right = new NumberExpr { Value = answer, Span = at }, Span = at },
                    Span = at,
                };
                var thrown = new ThrowStmt { Span = at };
                thrown.Values.Add(new StringExpr { Value = why, Span = at });
                refused.Then.Add(thrown);
                return refused;
            }
            return new List<Stmt>
            {
                asked,
                Refused(1, $"the object '{what}' referred to has been freed already"),
                Refused(2, $"'{what}' refers to an object that has an owner, which frees it: only an object made for a ref (ref T r: new T;) is freed through one"),
                Refused(3, $"'{what}' refers to a class's own variable, which is always there and can't be freed"),
            };
        }

        /// <summary>
        /// A ref given where the object it refers to is wanted (a struct parameter, which is lent
        /// it for the call, or a pointer to one): where the object is, asked of the heap first.
        /// </summary>
        Expr RefArgument(Expr argument, PhiType parameter, Scope scope)
        {
            if (argument.Type.IsError || !IsRefCell(argument.Type) || IsRefCell(parameter)) return argument;
            StructSymbol refersTo = RefersTo(argument.Type)!;
            // (lent as an interface it has: what's lent has to say which struct it is)
            if (parameter.IsObject && parameter.Struct is { IsInterface: true } iface && iface != refersTo && Has(refersTo, iface))
            {
                Expr held = ThroughRef(argument, scope, asInterface: true);
                return held.Type.IsError ? held : new CastExpr { Operand = held, TargetType = new TypeRef { Name = "ptr", Span = held.Span }, Span = held.Span, Type = PhiType.PointerTo(PhiType.Of(iface)) };
            }
            bool takesIt = (parameter.IsObject || parameter.IsStruct) && parameter.Struct == refersTo
                           || parameter.IsPointer && (parameter.Pointee!.Struct == refersTo || parameter.Pointee == PhiType.U8);
            return takesIt ? ThroughRef(argument, scope) : argument;
        }

        /// <summary>
        /// A row where an array is wanted (table:r indexed, gone through, measured or handed to
        /// a method that takes an array): its cells, which is the array it stands for.
        /// </summary>
        Expr Cells(Expr e, Scope? scope)
        {
            if (e.Type.IsError || e.Type.IsArray || FieldsOf(e.Type) is not { Decl.IsRow: true } row || row.Find(RowCells) is not FieldSymbol cells) return e;
            // (e is bound already: binding it again would say what's wrong in it twice)
            return new MemberExpr { Target = e, Member = RowCells, MemberSpan = e.Span, Span = e.Span, Field = cells, Type = cells.Type };
        }

        /// <summary>The structs being laid out: one, and those in its fields.</summary>
        readonly HashSet<StructSymbol> layingOut = new();

        /// <summary>Works out field offsets, each on a multiple of its type's alignment.</summary>
        void Layout(StructSymbol s)
        {
            if (s.LayoutDone) return;
            // (a field's struct can be another file's: what's said after it is about this one's)
            SourceFile was = file;
            file = s.Decl.File;
            LayOutFields(s);
            file = was;
        }

        void LayOutFields(StructSymbol s)
        {
            if (!layingOut.Add(s))
            {
                Error(s.Decl.Span, $"struct {s.Name} contains itself; use a new {s.Name} field (an object it owns) or a ptr<{s.Name}> field instead");
                s.LayoutDone = true;
                return;
            }

            // The one rule (Plan.md, "Atomics and struct layout"): each field on a multiple of its
            // alignment (PhiType.Alignment), padding before it if it needs some, and the struct's
            // size a multiple of its largest, as C lays a struct out; so every struct's shape is
            // known from its declaration, and every word in it is aligned.
            // (in 64 bits: each field fits in 32, and together they may not)
            long offset = 0;
            void Place(string name, PhiType type)
            {
                int alignment = type.Alignment;
                offset = (offset + alignment - 1) / alignment * alignment;
                s.Alignment = Math.Max(s.Alignment, alignment);
                s.Fields.Add(new FieldSymbol { Name = name, Type = type, Offset = (int)Math.Min(offset, MaxStructBytes) });
                offset += type.ByteSize;
            }

            foreach (FieldDecl f in s.Decl.Fields)
            {
                volatiles |= f.Volatile;
                file = s.Decl.File;
                if (s.Find(f.Name) != null)
                {
                    Error(f.Span, $"struct {s.Name} already has a field named {f.Name}");
                    continue;
                }

                PhiType type = ResolveType(f.Type, scope: null, allowStr: true);
                // int grid[3][2]: three rows of two
                if (f.MoreSizes.Count > 0 && !type.IsError)
                {
                    if (f.IsNew || RowsOf(type, f.Type, f.MoreSizes, null) is not PhiType rows) continue;
                    type = rows;
                    file = s.Decl.File;
                }
                if (s.Decl.IsForeign && (f.IsNew || f.TextSize != null || type.IsString || f.Unsized))
                {
                    Error(f.Span, $"{f.Name}: a foreign struct holds what C does: numbers, pointers, arrays of them, and other foreign structs");
                    continue;
                }
                if (type.IsChar && f.Count != null && f.TextSize == null && !f.IsNew)
                {
                    // chr name[24]; (or [atmost 24]) is text, the same as str name: [24];
                    int? characters = ConstantCount(f.Count, null);
                    if (characters == null) continue;
                    PhiType chars = PhiType.TextOf(characters.Value);
                    Place(f.Name, chars);
                    continue;
                }
                if (f.TextSize != null && !type.IsString)
                {
                    Error(f.TextSize.Span, $"only text takes a size after ':'; for an array write {f.Name}[...]");
                    continue;
                }
                if (type.IsString && !f.IsNew && !(f.Unsized && f.TextSize == null))
                {
                    if (f.Count != null && f.TextSize != null)
                    {
                        // str lines[8]: [40]; eight texts of up to 40, in the struct
                        int? n = ConstantCount(f.Count, null);
                        int? each = ConstantCount(f.TextSize, null);
                        if (n == null || each == null || !FitsMemory(PhiType.TextOf(each.Value), n.Value, f.Count.Span)) continue;
                        PhiType lines = PhiType.TextOf(each.Value).ArrayOf(n.Value) with { Filled = f.Filled };
                        Place(f.Name, lines);
                        continue;
                    }
                    if (f.Count != null || f.Unsized)
                    {
                        Error(f.Span, $"a str array in a struct needs a size for each text: str {f.Name}[8]: [40];");
                        continue;
                    }
                    if (f.TextSize == null)
                    {
                        Error(f.Span, $"a str field needs a size: str {f.Name}: [24]; holds up to 24 characters in the struct, " +
                                      $"or new str {f.Name}; is text that grows (and makes the struct one PHI manages, declared with new)");
                        continue;
                    }
                    int? characters = ConstantCount(f.TextSize, null);
                    if (characters == null) continue;
                    PhiType text = PhiType.TextOf(characters.Value);
                    Place(f.Name, text);
                    continue;
                }
                if (f.Unsized)
                {
                    // int scores[]; an array that grows, which the struct owns: where its elements
                    // are on the heap, how many there are, and the room (as an array variable without
                    // a size keeps them)
                    if (type.IsError) continue;
                    PhiType element;
                    bool owns = type.IsStruct && (type.Struct!.IsInterface || WillOwnObjects(type.Struct));
                    file = s.Decl.File;
                    if (f.IsNew && !type.IsStruct)
                    {
                        // (the field is there all the same, as numbers: one error, not one for each use of it)
                        Error(f.Type.Span, f.Type.FromParameter
                            ? $"new is for structs, and here the type is {type}: leave out new (without it the elements are objects all the same when the type is a struct PHI manages)"
                            : $"new is for structs; for numbers, leave out new: {type} {f.Name}[];");
                        element = type.Kind == TypeKind.Str ? PhiType.Str : type;
                    }
                    else if (f.IsNew)
                    {
                        element = PhiType.ObjectOf(type.Struct!);
                    }
                    else if (owns)
                    {
                        // One of a struct's own types (Item items[];) is held as what it was given
                        // needs: a struct PHI manages as objects, as new Item items[]; would say.
                        if (!f.Type.FromParameter)
                        {
                            // (and the field is there as that, so this is the only error for it)
                            Error(f.Type.Span, $"{(type.Struct!.IsInterface ? $"{A(type)} holds an object" : $"{type} owns objects (new fields, or arrays without a size)")}, so the elements are new: new {type} {f.Name}[];");
                        }
                        element = PhiType.ObjectOf(type.Struct!);
                    }
                    else if (type.IsChar || type.Kind == TypeKind.Str && f.TextSize != null)
                    {
                        Error(f.Span, $"an array of texts without a size holds texts that grow: str {f.Name}[];");
                        continue;
                    }
                    else element = type.Kind == TypeKind.Str ? PhiType.Str : type;   // str names[]: each element grows too
                    if (element.IsStruct && !layingOut.Contains(element.Struct!)) Layout(element.Struct!);
                    PhiType growing = element.OpenOf();
                    Place(f.Name, growing);
                    continue;
                }
                if (f.IsNew && type.IsString)
                {
                    // new str name; text that grows, owned by the struct
                    if (f.Count != null || f.Unsized || f.TextSize != null)
                    {
                        Error(f.Span, $"new str {f.Name}; is one text that grows; for an array of texts in a struct write str {f.Name}[8]: [40];");
                        continue;
                    }
                    Place(f.Name, PhiType.HeapText);
                    continue;
                }
                if (f.IsNew)
                {
                    // a separate object: the field holds its address
                    if (type.IsError) continue;
                    if (!type.IsStruct)
                    {
                        Error(f.Type.Span, $"new is for structs; {A(type)} field is stored in the struct itself, so leave out new");
                        continue;
                    }
                    PhiType objects = PhiType.ObjectOf(type.Struct!);
                    if (f.Count != null)
                    {
                        // an array of objects the struct owns, each starting empty
                        int? n = ConstantCount(f.Count, null);
                        if (n == null) continue;
                        objects = objects.ArrayOf(n.Value) with { Filled = f.Filled };
                    }
                    Place(f.Name, objects);
                    continue;
                }
                if (type.IsStruct && type.Struct!.IsInterface)
                {
                    Error(f.Type.Span, $"{A(type)} holds an object of whichever struct it is, so the field is new: new {type} {f.Name};");
                    continue;
                }
                if (type.IsStruct) Layout(type.Struct!);

                if (f.Count != null)
                {
                    int? count = ConstantCount(f.Count, null);
                    if (count == null || !FitsMemory(type, count.Value, f.Count.Span)) continue;
                    type = type.ArrayOf(count.Value) with { Filled = f.Filled };
                }

                if (s.Decl.IsForeign && ForeignAlignment(type) == null)
                {
                    Error(f.Type.Span, $"{f.Name} is {A(type)}, but a foreign struct holds what C does: numbers, pointers, arrays of them, and other foreign structs");
                    continue;
                }
                Place(f.Name, type);
            }

            // (so that in an array each one starts on a multiple of its alignment too)
            offset = (offset + s.Alignment - 1) / s.Alignment * s.Alignment;
            if (offset > MaxStructBytes)
            {
                file = s.Decl.File;
                Error(s.Decl.Span, $"struct {s.Name} is {offset} bytes, and a struct holds at most {MaxStructBytes} (2 GB)");
                offset = 0;
            }
            s.Size = (int)offset;
            s.LayoutDone = true;
            layingOut.Remove(s);
        }

        /// <summary>What a foreign struct's field of this type starts on a multiple of; null if it can't be in one.</summary>
        static int? ForeignAlignment(PhiType t)
        {
            if (t.IsError) return 1;
            if (t.Kind == TypeKind.Struct) return t.Struct is { Decl.IsForeign: true } s ? s.Alignment : null;
            if (t.Kind == TypeKind.Str || t.IsObject || t.Open || t.Filled) return null;
            return t.IsArray ? t.ElementSize : t.ByteSize;
        }

        /// <summary>Turns a written type into a PhiType. str is only allowed for variables.</summary>
        PhiType ResolveType(TypeRef t, Scope? scope, bool allowStr)
        {
            switch (t.Name)
            {
                case "int":
                case "i32": return PhiType.I32;
                case "byt":
                case "u8": return PhiType.U8;
                case "bln": return PhiType.Bool;
                case "chr": return PhiType.Chr;
                case "u16": return PhiType.U16;
                case "u32": return PhiType.U32;
                case "lock":
                    if (scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Span, "lock needs 32-bit code (a Kernel or a Program): 16-bit code has one core");
                        return PhiType.Error;
                    }
                    return PhiType.Lock;
                case "f16":
                case "f32":
                case "f64":
                    if (scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Span, $"{t.Name} needs 32-bit code (a Kernel or a Program)");
                        return PhiType.Error;
                    }
                    return t.Name == "f16" ? PhiType.F16 : t.Name == "f32" ? PhiType.F32 : PhiType.F64;
                case "i64":
                case "u64":
                    if (scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Span, $"{t.Name} needs 32-bit code (a Kernel or a Program)");
                        return PhiType.Error;
                    }
                    return t.Name == "i64" ? PhiType.I64 : PhiType.U64;
                case "isz":
                case "usz":
                    // C's ptrdiff_t and size_t: as wide as an address is in the program
                    // (64 bits in 64-bit code and on macOS, 32 elsewhere)
                    if (host.Is64()) return t.Name == "isz" ? PhiType.I64 : PhiType.U64;
                    return t.Name == "isz" ? PhiType.I32 : PhiType.U32;
                case "lng":
                case "ulng":
                    // C's long and unsigned long, as the system the program is for has them:
                    // 64 bits on macOS and 64-bit Linux, 32 on Windows (64-bit too) and the rest
                    if (!(host.IsMacOS() || host == Host.Linux64)) return t.Name == "lng" ? PhiType.I32 : PhiType.U32;
                    if (scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Span, $"{t.Name} needs 32-bit code (a Kernel or a Program)");
                        return PhiType.Error;
                    }
                    return t.Name == "lng" ? PhiType.I64 : PhiType.U64;
                case "i8": return PhiType.I8;
                case "i16": return PhiType.I16;
                case "str":
                    if (allowStr) return PhiType.Str;
                    Error(t.Span, "str can't be used here; use a u8 array (u8 name[16]) or ptr<u8>");
                    return PhiType.Error;
                case "var":
                    Error(t.Span, "var needs a value to work out its type");
                    return PhiType.Error;
                case "ptr":
                {
                    PhiType pointee = ResolveType(t.Pointee!, scope, allowStr: false);
                    return pointee.IsError ? PhiType.Error : PhiType.PointerTo(pointee);
                }
                case "vec":
                {
                    PhiType lane = ResolveType(t.Pointee!, scope, allowStr: false);
                    if (lane.IsError) return PhiType.Error;
                    if (!PhiType.CanBeLane(lane))
                    {
                        Error(t.Pointee!.Span, $"a vec's lanes are whole numbers (u8 to u64, int) or f32 or f64, and this is {A(lane)}");
                        return PhiType.Error;
                    }
                    // (the intermediate form is what writes vector code: 64-bit programs, for now)
                    if (PhiType.AddressSize != 8 || scope != null && scope.Unit != UnitKind.Program)
                    {
                        Error(t.Span, "vec is in 64-bit programs for now (--target linux64, windows64 or macos)");
                        return PhiType.Error;
                    }
                    return PhiType.VecOf(lane);
                }
                case "method":
                {
                    // a struct parameter is the caller's object
                    var parameters = t.Parameters.Select(p => ResolveType(p, scope, allowStr: true))
                        .Select(p => p.IsStruct ? PhiType.ObjectOf(p.Struct!) : p).ToList();
                    PhiType result = t.Result == null ? PhiType.Void : ResolveType(t.Result, scope, allowStr: true);
                    if (parameters.Any(p => p.IsError) || result.IsError) return PhiType.Error;
                    if (result.IsStruct) result = PhiType.ObjectOf(result.Struct!);   // a new object, handed to the caller
                    for (int i = 0; i < parameters.Count; i++)
                        if (t.ParameterInto[i] && !parameters[i].IsString)
                        {
                            Error(t.Parameters[i].Span, $"into is for a str parameter (the caller's own text), and this is {A(parameters[i])}");
                            return PhiType.Error;
                        }
                    if (t.ParameterInto.Any(x => x) && scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Span, "a str into parameter needs 32-bit code (a Kernel or a Program)");
                        return PhiType.Error;
                    }
                    if (parameters.Any(p => p.IsArray))
                    {
                        Error(t.Span, "a method called through a variable can't take an array yet");
                        return PhiType.Error;
                    }
                    if (result.IsString && scope?.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(t.Result!.Span, "a method called through a variable returns a str only in 32-bit code (a Kernel or a Program); return a number");
                        return PhiType.Error;
                    }
                    if (!result.IsNumeric && !result.IsWide && !result.IsFloat && !result.IsString && !result.IsObject && !result.IsVec && result.Kind != TypeKind.Void)
                    {
                        Error(t.Result!.Span, $"a method returns a number, a str or an object, not {A(result)}");
                        return PhiType.Error;
                    }
                    // (a number comes back as an int, whatever its size; a pointer or a method value stays
                    // what it is, which in 64-bit code is 64 bits)
                    return PhiType.MethodOf(new MethodSignature(parameters, ResultKind(result), t.ParameterInto.ToList()));
                }
            }

            if (structs.TryGetValue(t.Name, out StructSymbol? s) || structAliases.TryGetValue(t.Name, out s)) return PhiType.Of(s);
            if (enums.TryGetValue(t.Name, out EnumSymbol? e)) return PhiType.EnumOf(e);

            if (templates.TryGetValue(t.Name, out StructTemplate? template))
            {
                string takes = string.Join(" ", template.Parameters.Select(p => p.Name));
                Error(t.Span, $"{t.Name} takes {(template.Parameters.Count == 1 ? "a type" : $"{template.Parameters.Count} types")}: say which, as in {t.Name}<{string.Join(" ", template.Parameters.Select(_ => "int"))}> (it's declared struct.{t.Name}<{takes}>)");
                return PhiType.Error;
            }
            Error(t.Span, $"unknown type '{t.Name}'");
            return PhiType.Error;
        }

        /// <summary>
        /// A struct's method made from one that takes types of its own. A call on an object
        /// (stack.Convert&lt;f64&gt;) has it made in every struct with such a method, so the ones
        /// nothing calls are left out as an unused method of a struct that takes types is.
        /// </summary>
        static bool OnObject(MethodDecl m) => m.OwnFile != null && m.Owner.ForStruct != null;

        /// <summary>The methods of structs made from templates, and what was found wrong in each (taken back out of the errors).</summary>
        readonly List<MethodSymbol> templateMethods = new();
        readonly Dictionary<MethodSymbol, List<Diagnostic>> wrongInTemplateMethod = new();

        /// <summary>
        /// For a method of a struct made from a template: takes what's been said to be wrong in
        /// it since there were <paramref name="said"/> errors back out, to wait and see whether
        /// anything uses the method.
        /// </summary>
        void HoldTemplateMethodErrors(ClassDecl cls, MethodDecl m, int said)
        {
            if (m.Symbol == null) return;
            // (what's wrong with the types a call on an object gave: the called struct's method's to say)
            if (m.HeldErrors.Count > 0)
            {
                if (!wrongInTemplateMethod.TryGetValue(m.Symbol, out List<Diagnostic>? types)) wrongInTemplateMethod[m.Symbol] = types = new List<Diagnostic>();
                foreach (var (inFile, span, message) in m.HeldErrors) types.Add(new Diagnostic(Severity.Error, inFile, span, message));
                m.HeldErrors.Clear();
            }
            if ((diagnostics.RealOf(cls.File) ?? (OnObject(m) ? diagnostics.RealOf(m.File) : null)) is not SourceFile template) return;
            int last = m.Parameters.Cast<Stmt>().Concat(m.Body).SelectMany(SyntaxWalker.Nodes)
                .Concat(m.Result != null ? SyntaxWalker.Nodes(m.Result) : Enumerable.Empty<Node>())
                .Select(n => n.Span.End).DefaultIfEmpty(m.Span.End).Max();
            var wrong = diagnostics.Take(said, d => d.Severity == Severity.Error && d.File == template && d.Span.Start >= m.Span.Start && d.Span.Start <= last);
            if (wrong.Count == 0) return;
            if (!wrongInTemplateMethod.TryGetValue(m.Symbol, out List<Diagnostic>? held)) wrongInTemplateMethod[m.Symbol] = held = new List<Diagnostic>();
            held.AddRange(wrong);
        }

        /// <summary>
        /// A struct that takes types is written for any type, and not every method suits every
        /// one: Stack&lt;Spot&gt;'s Pop starts an Item variable with a value, which a struct can't. So
        /// a method of such a struct that nothing uses is left out of the program with whatever
        /// was wrong in it, and with it any other unused one that calls it. One that is used
        /// (from a class's own code, another struct's or class's method, through an interface, or
        /// by a method of the same struct that's used) has its errors said as any method's are.
        /// </summary>
        void LeaveOutUnusedTemplateMethods()
        {
            if (wrongInTemplateMethod.Count == 0) return;
            var ofTemplates = templateMethods.ToHashSet();

            var used = new HashSet<MethodSymbol>();
            for (bool more = true; more;)
            {
                more = false;
                foreach (MethodSymbol m in templateMethods)
                    if (!used.Contains(m) && (m.UsedOutsideMethods || m.UsedBy.Any(by => !ofTemplates.Contains(by) || used.Contains(by))))
                    {
                        used.Add(m);
                        more = true;
                    }
            }

            // out go the unused ones with something wrong, then the unused ones that call those
            var left = wrongInTemplateMethod.Keys.Where(m => !used.Contains(m)).ToHashSet();
            for (bool more = true; more;)
            {
                more = false;
                foreach (MethodSymbol m in templateMethods)
                    if (!used.Contains(m) && !left.Contains(m) && left.Any(gone => gone.UsedBy.Contains(m)))
                    {
                        left.Add(m);
                        more = true;
                    }
            }
            foreach (MethodSymbol m in left)
            {
                units[m.Unit].Methods.Remove(m);
                methodsByFullName.Remove((m.Unit, m.Name));
                m.Decl.Owner.Methods.Remove(m.Decl);
                m.Decl.Symbol = null;
            }
            foreach (var (m, wrong) in wrongInTemplateMethod)
                if (used.Contains(m))
                    foreach (Diagnostic d in wrong) diagnostics.Add(d);
        }

        /// <summary>
        /// lang.float, which a program gets whole when it calls any of it (Float.Log), keeps only
        /// what it uses: the methods called from outside it, and what they call. One Float.Log
        /// was all of fdlibm (42 KB more in a PHI OS program, 93 KB in a Mac's). A compiled
        /// library keeps it whole, as what uses the library may call any of it.
        /// </summary>
        void LeaveOutUnusedFloatMethods()
        {
            var floats = units.Values.SelectMany(u => u.Methods).Where(m => IsFloatLibrary(m.Decl.File)).ToList();
            if (floats.Count == 0) return;
            var mine = floats.ToHashSet();
            var used = new HashSet<MethodSymbol>();
            for (bool more = true; more;)
            {
                more = false;
                foreach (MethodSymbol m in floats)
                    if (!used.Contains(m) && (m.UsedOutsideMethods || m.UsedBy.Any(by => !mine.Contains(by) || used.Contains(by))))
                    {
                        used.Add(m);
                        more = true;
                    }
            }
            foreach (MethodSymbol m in floats.Where(m => !used.Contains(m)))
            {
                units[m.Unit].Methods.Remove(m);
                methodsByFullName.Remove((m.Unit, m.Name));
                m.Decl.Owner.Methods.Remove(m.Decl);
                m.Decl.Symbol = null;
            }
        }

        static bool IsFloatLibrary(SourceFile file) => file.Compiled == null && file.Path.Replace('\\', '/').EndsWith("lib/phi/lang/float.phi");

        /// <summary>The structs that take types, by name: each use of one is a struct of its own by now (Templates.Expand).</summary>
        readonly Dictionary<string, StructTemplate> templates = new();

        /// <summary>
        /// The most elements of an array, or bytes of a str, kept in place: in a 16-bit program,
        /// whose memory is 64 KB, and elsewhere. (A class's variable is in the program's file,
        /// zeros and all, so a big one there makes a big file.)
        /// </summary>
        const int MaxCount16 = 0x4000, MaxCount = 0x1000000;

        /// <summary>The most bytes one array takes: sizes are worked out in 32 bits.</summary>
        const long MaxBytes = 0x40000000;

        /// <summary>The most bytes a struct takes, all its fields together: 2 GB, less a page for what's kept beside an object.</summary>
        const long MaxStructBytes = 0x7FFFF000;

        /// <summary>Is count of these a size that can be? (Each fits; together they may not.)</summary>
        bool FitsMemory(PhiType element, int count, Span span)
        {
            long bytes = (long)element.ElementSize * count;
            if (bytes <= MaxBytes) return true;
            Error(span, $"{count} of {A(element)} is {bytes} bytes, and an array holds at most {MaxBytes} (1 GB)");
            return false;
        }

        /// <summary>An element count that must be known when the program is built.</summary>
        int? ConstantCount(Expr e, Scope? scope)
        {
            int most = scope?.Unit is UnitKind.Boot or UnitKind.Os ? MaxCount16 : MaxCount;
            if (scope != null) BindExpr(e, scope);
            else if (e is NumberExpr) e.Type = PhiType.Int;

            long? value = ConstantFolder.Evaluate(e);
            if (value == null)
            {
                if (!e.Type.IsError) Error(e.Span, "a size must be a number or a const known when the program is built");
                return null;
            }
            if (value > most)
            {
                Error(e.Span, most == MaxCount16
                    ? $"an array or str written in place holds at most {most} in a 16-bit program"
                    : $"an array or str written in place holds at most {most}; put a bigger one on the heap, like ptr<u8> buffer: new u8[{value}];");
                return null;
            }
            if (value < 1)
            {
                Error(e.Span, $"a size must be between 1 and {most}");
                return null;
            }
            return (int)value;
        }

        // ---------------------------------------------------------------- variables and methods

        /// <summary>Every declaration in a body, including those nested in blocks.</summary>
        IEnumerable<Stmt> CollectDeclarations(IEnumerable<Stmt> body)
        {
            foreach (Stmt s in body)
            {
                switch (s)
                {
                    case VarDecl or ConstDecl:
                        yield return s;
                        break;
                    case IfStmt i:
                        // (if call ... throws err has a variable of its own for the call's answer)
                        if (i.Condition is ThrowsExpr { Answer: VarDecl answered }) yield return answered;
                        foreach (Stmt v in CollectDeclarations(i.Then)) yield return v;
                        if (i.Else != null)
                            foreach (Stmt v in CollectDeclarations(i.Else)) yield return v;
                        break;
                    case WhenStmt w:
                        foreach (WhenBranch branch in w.Branches)
                            foreach (Stmt v in CollectDeclarations(branch.Body)) yield return v;
                        if (w.Else != null)
                            foreach (Stmt v in CollectDeclarations(w.Else)) yield return v;
                        break;
                    case UnsafeStmt u:
                        foreach (Stmt v in CollectDeclarations(u.Body)) yield return v;
                        break;
                    case LockedStmt l:
                        foreach (Stmt v in CollectDeclarations(l.Body)) yield return v;
                        break;
                    case WhileStmt w:
                        if (w.Init != null)
                        {
                            loopCounters.Add(w.Init);
                            yield return w.Init;
                        }
                        foreach (Stmt v in CollectDeclarations(w.Body)) yield return v;
                        break;
                    case WhileEachStmt e:
                        yield return e.Index;
                        yield return e.Element;
                        foreach (Stmt v in CollectDeclarations(e.Body)) yield return v;
                        break;
                }
            }
        }

        /// <summary>A block of a method (its body, a branch of an if, a loop), for which declarations can see each other.</summary>
        sealed class Block
        {
            public Block? Parent { get; init; }
            public bool Within(Block other) => this == other || (Parent?.Within(other) ?? false);
        }

        /// <summary>Like CollectDeclarations, with the block each declaration is in. A loop's counter is in the loop.</summary>
        IEnumerable<(Stmt Decl, Block Block)> CollectBlockDeclarations(IEnumerable<Stmt> body, Block block)
        {
            foreach (Stmt s in body)
            {
                switch (s)
                {
                    case VarDecl or ConstDecl:
                        yield return (s, block);
                        break;
                    case IfStmt i:
                        if (i.Condition is ThrowsExpr { Answer: VarDecl answered }) yield return (answered, block);
                        foreach (var d in CollectBlockDeclarations(i.Then, new Block { Parent = block })) yield return d;
                        if (i.Else != null)
                            foreach (var d in CollectBlockDeclarations(i.Else, new Block { Parent = block })) yield return d;
                        break;
                    case WhenStmt w:
                        foreach (WhenBranch branch in w.Branches)
                            foreach (var d in CollectBlockDeclarations(branch.Body, new Block { Parent = block })) yield return d;
                        if (w.Else != null)
                            foreach (var d in CollectBlockDeclarations(w.Else, new Block { Parent = block })) yield return d;
                        break;
                    case UnsafeStmt u:
                        foreach (var d in CollectBlockDeclarations(u.Body, block)) yield return d;
                        break;
                    case LockedStmt l:
                        foreach (var d in CollectBlockDeclarations(l.Body, block)) yield return d;
                        break;
                    case WhileStmt w:
                        var loop = new Block { Parent = block };
                        if (w.Init != null)
                        {
                            loopCounters.Add(w.Init);
                            yield return (w.Init, loop);
                        }
                        foreach (var d in CollectBlockDeclarations(w.Body, loop)) yield return d;
                        break;
                    case WhileEachStmt e:
                        // (one that finds an element for an if keeps it in sight for the if's statements)
                        var eachLoop = e.Finds ? block : new Block { Parent = block };
                        yield return (e.Index, eachLoop);
                        yield return (e.Element, eachLoop);
                        foreach (var d in CollectBlockDeclarations(e.Body, eachLoop)) yield return d;
                        break;
                }
            }
        }

        /// <summary>
        /// A method's own variables. A name can be declared again where the earlier declaration
        /// is out of sight (its block has ended); each declaration is then a variable of its own.
        /// </summary>
        void DeclareLocals(Scope scope, List<Stmt> body)
        {
            var declaredIn = new Dictionary<string, List<(VariableSymbol Symbol, Block Block)>>();
            var methodLevel = new Block();
            // the later loops that share a counter with the first loop to declare it: the counter is
            // in sight inside each of them too
            var sharedBy = new Dictionary<VariableSymbol, List<Block>>();
            bool InsideALoopOf(VariableSymbol counter, Block block) => sharedBy.TryGetValue(counter, out var loops) && loops.Any(block.Within);
            // while each x in list, where list is declared again in another branch: the one in
            // sight where the loop is (what's gone through is worked out here, for x's type)
            void ShowInSight(Stmt stmt, Block block)
            {
                blockNames.Clear();
                if (stmt is not VarDecl { EachOf: not null }) return;
                var inSight = new Dictionary<string, VariableSymbol>();
                foreach (var (name, list) in declaredIn)
                    foreach (var (symbol, its) in list)
                        if (blockScoped.Contains(symbol) && (block.Within(its) || InsideALoopOf(symbol, block))) inSight[name] = symbol;
                blockNames.Add(inSight);
            }
            // (a method can be declared while another is: see MethodNamed)
            var outerNames = blockNames.ToList();
            var (outerMethod, outerClass) = (blockMethod, blockClass);
            blockMethod = scope.Method;
            blockClass = scope.Method == null ? scope.Class : null;

            foreach (var (stmt, block) in CollectBlockDeclarations(body, methodLevel).ToList())
            {
                ShowInSight(stmt, block);
                if (stmt is not VarDecl decl || !declaredIn.TryGetValue(decl.Name, out var earlier))
                {
                    DeclareNames(scope, new[] { stmt }, isParameter: false);
                    if (stmt is VarDecl { Symbol: VariableSymbol first } d && !first.IsParameter)
                        declaredIn[d.Name] = new() { (first, block) };
                    continue;
                }

                // two loops can each declare the same counter: while int i: 0; ... One after the
                // other, that is: a loop inside the other's would reset the outer loop's counter, so
                // that's the error below like any other name declared again in sight of the first.
                // (Inside any loop that has the counter, not only the first to declare it: until
                // 2026-11-29 a loop inside the second of two such loops still took its counter.)
                if (loopCounters.Contains(decl) && earlier.FirstOrDefault(e => loopCounters.Contains(e.Symbol.Decl)
                        && e.Symbol.Decl.Type.ToString() == decl.Type.ToString() && e.Symbol.Decl.BufferSize == null
                        && !block.Within(e.Block)).Symbol is VariableSymbol counter && !InsideALoopOf(counter, block))
                {
                    decl.Symbol = counter;
                    counter.NeedsInitCode = true;
                    if (!sharedBy.TryGetValue(counter, out var loops)) sharedBy[counter] = loops = new();
                    loops.Add(block);
                    continue;
                }

                if (earlier.Any(e => block.Within(e.Block) || InsideALoopOf(e.Symbol, block)))
                {
                    Error(decl.NameSpan, $"'{decl.Name}' is already declared in {ScopeName(scope)}; a name can be declared again only in a separate block (another branch or loop)");
                    continue;
                }

                // the earlier declarations' blocks have ended: this one is a variable of its own
                if (blockScoped.Add(earlier[0].Symbol))
                {
                    scope.Names.Remove(decl.Name);
                    scope.Names[$"{decl.Name}#0"] = earlier[0].Symbol;
                }
                var symbol = new VariableSymbol { Name = decl.Name, Decl = decl, Unit = scope.Unit };
                volatiles |= decl.Volatile || decl.AtAddress != null;
                symbol.IsOutside = IsOutside(scope.Class.File);
                decl.Symbol = symbol;
                scope.Names[$"{decl.Name}#{earlier.Count}"] = symbol;
                blockScoped.Add(symbol);
                earlier.Add((symbol, block));
                units[scope.Unit].Variables.Add(symbol);
                DetermineStorage(symbol, scope);
            }
            blockNames.Clear();
            blockNames.AddRange(outerNames);
            (blockMethod, blockClass) = (outerMethod, outerClass);

            // what's in sight at the method's end: the one declared at its own level, for each name
            // that's declared again (one declared once is in the method's scope by name)
            if (scope.Method != null)
            {
                var atEnd = new Dictionary<string, VariableSymbol>();
                foreach (var (name, list) in declaredIn)
                    foreach (var (symbol, block) in list)
                        if (block == methodLevel && blockScoped.Contains(symbol))
                            atEnd[name] = symbol;
                endNames[scope.Method.Decl] = atEnd;
            }
        }

        /// <summary>A block-scoped variable comes into sight where it's declared, until its block ends.</summary>
        void ShowInBlock(VarDecl decl)
        {
            if (decl.Symbol is VariableSymbol v && blockScoped.Contains(v) && blockNames.Count > 0)
                blockNames[^1][decl.Name] = v;
        }

        void BindBlock(List<Stmt> body, Scope scope)
        {
            blockNames.Add(new());
            BindStatements(body, scope, classLevel: false);
            blockNames.RemoveAt(blockNames.Count - 1);
        }

        void DeclareNames(Scope scope, IEnumerable<Stmt> decls, bool isParameter)
        {
            foreach (Stmt stmt in decls)
            {
                if (stmt is ConstDecl c)
                {
                    DeclareConstant(scope, c);
                    continue;
                }

                var decl = (VarDecl)stmt;
                if (Parser.ReservedWords.Contains(decl.Name))
                {
                    Error(decl.NameSpan, Parser.KeywordNameMessage(decl.Name, "variable"));
                    continue;
                }

                // (a name declared again in a separate block doesn't come here: see DeclareLocals)
                if (scope.Names.ContainsKey(decl.Name))
                {
                    Error(decl.NameSpan, $"'{decl.Name}' is already declared in {ScopeName(scope)}");
                    continue;
                }

                var symbol = new VariableSymbol { Name = decl.Name, Decl = decl, Unit = scope.Unit, IsParameter = isParameter };
                volatiles |= decl.Volatile || decl.AtAddress != null;
                symbol.IsOutside = IsOutside(scope.Class.File);
                decl.Symbol = symbol;
                scope.Names[decl.Name] = symbol;
                units[scope.Unit].Variables.Add(symbol);
                DetermineStorage(symbol, scope);

                if (isParameter) scope.Method!.Parameters.Add(symbol);
            }
        }

        void DeclareConstant(Scope scope, ConstDecl c)
        {
            if (Parser.ReservedWords.Contains(c.Name))
            {
                Error(c.NameSpan, Parser.KeywordNameMessage(c.Name, "constant"));
                return;
            }
            if (scope.Names.ContainsKey(c.Name))
            {
                Error(c.NameSpan, $"'{c.Name}' is already declared in {ScopeName(scope)}");
                return;
            }

            PhiType type = ResolveType(c.Type, scope, allowStr: false);
            int said = diagnostics.Count;
            BindExpr(c.Value, scope);
            // (until its value is known: what's wrong with it is said here, and not again wherever it's used)
            scope.Names[c.Name] = new VariableSymbol { Name = c.Name, Type = PhiType.Error, Label = "" };
            if (type.IsError || c.Value.Type.IsError) return;

            // const f64 HALF: 0.5; : where it's used is the number, as if written there
            if (type.IsFloat && !type.IsArray)
            {
                differs = null;
                if (FloatValue(c.Value) is not double number)
                {
                    Error(c.Value.Span, $"the value of constant '{c.Name}' must be known when the program is built: numbers, other constants, and + - * / among them");
                    return;
                }
                if (!double.IsFinite(number))
                {
                    Error(c.Value.Span, $"the value of constant '{c.Name}' isn't a number: is it divided by zero?");
                    return;
                }
                if (differs != null)
                {
                    // (one that's too big has been said)
                    if (diagnostics.Count == said) Error(differs.Span, "both sides are whole numbers, so this is worked out in whole numbers and loses what doesn't fit one (1 / 2 is 0): write one of them with a point, as in 1.0 / 2");
                    return;
                }
                // (kept as exactly what its type holds, so it's the same number wherever it's used)
                if (type.Kind == TypeKind.F32) number = (float)number;
                else if (type.Kind == TypeKind.F16) number = (double)(Half)number;
                c.KnownFloat = number;
                scope.Names[c.Name] = new FloatConstantSymbol { Name = c.Name, Value = number, Type = type };
                return;
            }

            // (an i64 or u64 too: the folder works them out whole, as 64 bits)
            if (!type.IsNumeric && !type.IsWide)
            {
                Error(c.Type.Span, "constants must be numbers");
                return;
            }

            // (a number that's known is held to what any other value going in is: const u8 C: -1 was 255;
            // a character, ':', is a number once it's converted)
            Expr value = ConstantFolder.Evaluate(c.Value, casts: true) != null
                ? ConvertChecked(c.Value, type, $"constant '{c.Name}'")
                : Convert(c.Value, type, $"constant '{c.Name}'");
            long? known = ConstantFolder.Evaluate(value, casts: true);
            if (known == null)
            {
                Error(c.Value.Span, $"the value of constant '{c.Name}' must be known when the program is built");
                return;
            }

            c.KnownValue = known.Value;
            c.KnownUnsigned = type.Kind == TypeKind.U64;
            scope.Names[c.Name] = new ConstantSymbol { Name = c.Name, Value = known.Value, Type = type };
        }

        /// <summary>The first sum between whole numbers in a float constant's value that isn't what it would be with a point.</summary>
        Expr? differs;

        /// <summary>A number with a point that's known when the program is built, or null: for a float constant's value.</summary>
        double? FloatValue(Expr e)
        {
            switch (e)
            {
                case DecimalExpr d: return d.Value;
                case NameExpr { Symbol: FloatConstantSymbol k }: return k.Value;
                case UnaryExpr { Op: UnaryOp.Negate } u: return -FloatValue(u.Operand);
                case BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply or BinaryOp.Divide } b:
                {
                    if (FloatValue(b.Left) is not double l || FloatValue(b.Right) is not double r) return null;
                    double exact = b.Op switch { BinaryOp.Add => l + r, BinaryOp.Subtract => l - r, BinaryOp.Multiply => l * r, _ => l / r };
                    if (b.Type.IsFloat || ConstantFolder.Evaluate(b, casts: true) is not long its) return exact;
                    // (between whole numbers: 1 / 2 is 0)
                    double held = AsFloat(its, b.Type);
                    if (Math.Abs(held - exact) > Math.Abs(exact) * 1e-12) differs ??= b;
                    return held;
                }
                default:
                    return e.Type.IsFloat || ConstantFolder.Evaluate(e, casts: true) is not long whole ? null : AsFloat(whole, e.Type);
            }
        }

        /// <summary>A whole number that's known, as a float: a u64 is kept in a long's bits, so one of 2^63 or more is below 0 there.</summary>
        static double AsFloat(long whole, PhiType type) => type.Kind == TypeKind.U64 ? (double)(ulong)whole : whole;

        static string ScopeName(Scope scope) =>
            scope.Method != null ? $"method {scope.Method.Name}" : $"class {scope.Class.Name}";

        void DeclareMethod(Scope classScope, MethodDecl method)
        {
            string name = method.Name;
            bool dotted = name.Contains('.');
            HookInfo? hook = dotted ? Builtins.FindHook(name) : null;

            if (dotted && hook == null)
            {
                string hooks = string.Join(", ", Builtins.Hooks.Select(h => h.Name));
                Error(method.Span, $"'{name}' isn't an event PHI knows; method names can't contain '.' unless they are one of: {hooks}");
                return;
            }

            if (!dotted && Parser.ReservedWords.Contains(name))
            {
                Error(method.Span, Parser.KeywordNameMessage(name, "method"));
                return;
            }

            if (method.IsInterruptHandler)
            {
                if (classScope.Unit == UnitKind.Program) Error(method.Span, "user programs can't handle interrupts");
                if (dotted) Error(method.Span, "an event can't also be an isr");
                if (method.Parameters.Count > 0) Error(method.Parameters[0].Span, "interrupt handlers can't take parameters");
                if (method.Result != null) Error(method.Result.Span, "interrupt handlers can't return a value");
            }

            if (hook != null && method.Parameters.Count > 0)
                Error(method.Parameters[0].Span, "events can't take parameters; the library calls them without any");

            UnitKind unit = classScope.Unit;
            string fullName = dotted ? name : $"{classScope.Class.Name}.{name}";
            string label = hook?.Label ?? $"M_{Templates.LabelOwner(classScope.Class.Name)}_{Templates.LabelEnd(name)}";

            var symbol = new MethodSymbol
            {
                Name = fullName,
                Label = label,
                Decl = method,
                Unit = unit,
                IsHook = hook != null,
                IsInterruptHandler = method.IsInterruptHandler,
                // (one made from a compiled library's method that takes types is the program's own
                // code, as a struct made from the library's is; a library that has one made leaves
                // it to the program too: see CompiledTarget.MadeMethods)
                IsOutside = method.OwnFile != null && classScope.Class.File.Compiled != null ? library != null : IsOutside(classScope.Class.File),
            };

            if (method.IsCompiled)
            {
                // nothing to work out what it returns from: the library's interface says
                symbol.ResultBound = true;
                symbol.ResultCapacity = method.DeclaredRoom;
            }
            if (method.DeclaredResult != null)
            {
                PhiType result = ResolveType(method.DeclaredResult, null, allowStr: true);
                symbol.ReturnType = result.IsString ? PhiType.Str : result.IsStruct ? PhiType.ObjectOf(result.Struct!) : result;
                // (a call's result is at least 32 bits, so a smaller number would need cutting at each return)
                if (!method.IsCompiled && result.Kind is TypeKind.U8 or TypeKind.I8 or TypeKind.U16 or TypeKind.I16)
                    Error(method.DeclaredResult.Span, $"a method returns a whole number as an int or a u32, not {A(result)}; say int or u32, and store it in {A(result)} if it's wanted");
            }

            if (!methodsByFullName.TryAdd((unit, fullName), symbol))
            {
                Error(method.Span, $"method {fullName} is already defined");
                return;
            }

            method.Symbol = symbol;
            units[unit].Methods.Add(symbol);

            var scope = new Scope { Class = classScope.Class, Unit = unit, Method = symbol };
            methodScopes[method] = scope;
            DeclareNames(scope, method.Parameters, isParameter: true);
            DeclareLocals(scope, method.Body);
        }

        /// <summary>Decides type, element count and str capacity from the declaration.</summary>
        void DetermineStorage(VariableSymbol v, Scope scope)
        {
            VarDecl d = v.Decl;
            PhiType type;

            if (d.EachOf != null)
            {
                DetermineEachElement(v, scope);
                return;
            }

            if (d.Type.Name == "var")
            {
                if (d.Values.Count == 0)
                {
                    Error(d.Type.Span, "var needs a value to work out its type");
                    return;
                }
                type = d.Values.All(e => e is StringExpr) ? PhiType.Str : PhiType.Int;
            }
            else
            {
                type = ResolveType(d.Type, scope, allowStr: true);
            }

            if (type.IsError)
            {
                v.Type = PhiType.Error;
                return;
            }

            // int table[3][2]: three rows, each a struct of its own with two cells
            if (d.MoreSizes.Count > 0)
            {
                if (d.IsNew || v.IsParameter || d.Values.Count > 0)
                {
                    Error(d.MoreSizes[0].Span, v.IsParameter ? $"a parameter takes one row of an array like this (int {d.Name}[]), or a pointer to it"
                        : d.IsNew ? "an array of more than one size holds numbers or plain structs in place, so it's declared without new"
                        : $"an array of more than one size starts as zeros; set its cells one at a time, like {d.Name}:0:0 is 5;");
                    v.Type = PhiType.Error;
                    return;
                }
                if (RowsOf(type, d.Type, d.MoreSizes, scope) is not PhiType rows)
                {
                    v.Type = PhiType.Error;
                    return;
                }
                type = rows;
            }

            if (d.IsNew)
            {
                DetermineObject(v, type, scope);
                return;
            }

            if (type.IsStruct && v.IsParameter && !d.Unsized)
            {
                // a struct parameter borrows the caller's struct for the call: no copy
                if (d.Values.Count > 0) Error(d.Values[0].Span, $"{A(type)} parameter can't have a default; leave out the ':' and value");
                v.Type = PhiType.ObjectOf(type.Struct!);
                v.Ownership = Ownership.Borrowed;
                return;
            }

            if (type.IsStruct && type.Struct!.IsInterface)
            {
                Error(d.Type.Span, $"{A(type)} holds an object of whichever struct it is, so declare it with new, like new {type} {d.Name}{(d.Unsized ? "[]" : d.BufferSize != null ? "[...]" : "")};");
                v.Type = PhiType.Error;
                return;
            }

            if (type.IsStruct && type.Struct!.OwnsObjects)
            {
                Error(d.Type.Span, $"{type} owns objects (new fields, or arrays without a size), so PHI has to manage it: declare it with new, like new {type} {d.Name}{(d.Unsized ? "[]" : d.BufferSize != null ? "[...]" : "")};");
                v.Type = PhiType.Error;
                return;
            }

            if (d.Unsized && !v.IsParameter)
            {
                // an array that grows as it's added to, with no most
                if (scope.Unit is not (UnitKind.Kernel or UnitKind.Program))
                    Error(d.NameSpan, "an array without a size grows on the heap, which needs 32-bit code (a Kernel or a Program); give it a size");
                else if (type.IsString)
                {
                    // laid out like what a str rows[] parameter sees: each element's text address,
                    // then each one's room, so it can be passed to one
                    v.Type = PhiType.Str.OpenOf();
                    v.GrowingArray = true;
                    return;
                }
                else if (type.IsStruct && type.Struct!.OwnsObjects)
                    Error(d.Type.Span, $"{type} owns objects, so an array of them is objects: new {type} {d.Name}[];");
                else
                {
                    v.Type = type.OpenOf();
                    v.GrowingArray = true;
                    return;
                }
                v.Type = PhiType.Error;
                return;
            }
            // str into; and chr into[]; as parameters: the caller's own text, to read or fill in
            if (v.IsParameter && d.Values.Count == 0 && d.BufferSize == null && (type.IsString && !d.Unsized || type.IsChar && d.Unsized))
            {
                if (scope.Unit is not (UnitKind.Kernel or UnitKind.Program))
                    Error(d.NameSpan, $"a str parameter that's the caller's own text needs 32-bit code (a Kernel or a Program); give it a default to get a copy (str {d.Name}: '';)");
                v.Type = PhiType.Str;
                v.TextRef = true;
                v.Capacity = StrMax + 1;
                // (it needs the heap, which is checked once every class's methods are declared:
                // see BindProgram, since the heap's class may come after this one)
                return;
            }

            if (d.Unsized)
            {
                if (type.IsString && scope.Unit is not (UnitKind.Kernel or UnitKind.Program))
                {
                    Error(d.NameSpan, $"a str array parameter needs 32-bit code (a Kernel or a Program)");
                    v.Type = PhiType.Error;
                    return;
                }
                if (type.IsStruct && type.Struct!.OwnsObjects)
                {
                    Error(d.Type.Span, $"{type} owns objects, so an array of them is objects: new {type} {d.Name}[]");
                    v.Type = PhiType.Error;
                    return;
                }
                v.Type = type.OpenOf();
                return;
            }

            if (d.BufferSize != null)
            {
                int? size = ConstantCount(d.BufferSize, scope);
                if (size == null || !FitsMemory(type, size.Value, d.BufferSize.Span)) return;

                if (type.IsString && !d.SizeAfterColon && !v.IsParameter)
                {
                    if (d.TextSize != null)
                    {
                        // str lines[8]: [40]; eight texts of up to 40, each kept in place
                        int? characters = ConstantCount(d.TextSize, scope);
                        if (characters == null || !FitsMemory(PhiType.TextOf(characters.Value), size.Value, d.BufferSize.Span)) return;
                        v.Type = PhiType.TextOf(characters.Value).ArrayOf(size.Value) with { Filled = d.Filled };
                        return;
                    }
                    // str names[8]; or str names[atmost 64]; texts that each grow, starting empty
                    if (scope.Unit is not (UnitKind.Kernel or UnitKind.Program))
                    {
                        Error(d.NameSpan, $"texts that grow need 32-bit code (a Kernel or a Program); give each a size: str {d.Name}[{size.Value}]: [20];");
                        v.Type = PhiType.Error;
                        return;
                    }
                    v.Type = PhiType.Str.ArrayOf(size.Value) with { Filled = d.Filled };
                    v.Capacity = 1;
                    v.GrowingElements = true;
                    return;
                }

                // str name: [24];, str name: [atmost 24]; and chr name[24]; are all text of up to 24
                if (type.IsString || type.IsChar && !v.IsParameter)
                {
                    v.Type = PhiType.Str;
                    v.Capacity = size.Value + 1;
                }
                else if (d.Filled && v.IsParameter)
                {
                    Error(d.BufferSize.Span, "a parameter can't be an array filled as it goes; pass a pointer to its elements and its .len");
                    v.Type = PhiType.Error;
                }
                else
                {
                    v.Type = type.ArrayOf(size.Value) with { Filled = d.Filled };
                }
                return;
            }

            // Sound own: other;  is the struct zeroed and then given the other's values (see BindVarDecl)
            if (type.IsStruct && d.Values.Count > 1)
            {
                Error(d.Values[0].Span, $"{A(type)} starts as all zeros, or as another {type}'s values ({type} {d.Name}: other;); set its fields one at a time, like {d.Name}.field is 5;");
                v.Type = PhiType.Error;
                return;
            }

            if (type.IsString)
            {
                if (d.Values.Count == 0)
                {
                    Error(d.NameSpan, $"str '{d.Name}' needs a value or a size, like str {d.Name}: [40];");
                    v.Type = PhiType.Error;
                    return;
                }

                if (d.Values.Count > 1)
                {
                    // every element gets the same room to start with, so any element can be replaced
                    // by index; with a heap, each grows from there
                    v.Type = PhiType.Str.ArrayOf(d.Values.Count);
                    v.Capacity = d.Values.Max(e => e is StringExpr s ? s.Value.Length + 1 : e is TextExpr ? DefaultStrCapacity : IntTextCapacity);
                    v.GrowingElements = scope.Unit is UnitKind.Kernel or UnitKind.Program && !v.IsParameter;
                    return;
                }

                v.Type = PhiType.Str;
                if (scope.Unit is UnitKind.Kernel or UnitKind.Program)
                {
                    // no size: it grows as it's written, up to the most a str can be
                    v.Grows = true;
                    v.Capacity = StrMax + 1;
                    return;
                }
                v.Capacity = d.Values[0] switch
                {
                    StringExpr s => s.Value.Length + 1,
                    NameExpr n when Lookup(n.Name, scope) is VariableSymbol { Type.IsString: true } source =>
                        source.Capacity > 0 ? source.Capacity : DefaultStrCapacity,
                    NameExpr n when Lookup(n.Name, scope) is VariableSymbol { Type: { IsPointer: true, Pointee: var p } } && p == PhiType.U8 =>
                        DefaultStrCapacity, // the text a ptr<u8> points at
                    IndexExpr => DefaultStrCapacity, // could be an element of a str array
                    TextExpr => DefaultStrCapacity,  // ('Hello ' name): text built from several values
                    _ => IntTextCapacity,            // a number, written out as text
                };
                return;
            }

            // (a vec's values are its lanes)
            v.Type = d.Values.Count > 1 && !type.IsVec ? type.ArrayOf(d.Values.Count) : type;
        }

        /// <summary>
        /// The x of while each x in list: a copy of an element (a str one grows, where there's a
        /// heap), or for an array of objects the element itself, borrowed.
        /// </summary>
        void DetermineEachElement(VariableSymbol v, Scope scope)
        {
            v.Type = PhiType.Error;
            Expr array = v.Decl.EachOf!;
            BindExpr(array, scope);
            if (array.Type.IsError) return;
            // (while each x in table:r goes through the row's cells)
            array = v.Decl.EachOf = Cells(array, scope);
            // text, a character at a time: as text itself (as str, or nothing said), as the
            // character's number (as int), or a byte at a time (as u8, as chr)
            bool text = array.Type.IsString && !array.Type.IsArray || array.Type.IsPointer && !array.Type.IsArray && array.Type.Pointee == PhiType.U8;
            if (text && !v.Decl.EachFinds)
            {
                string given = v.Decl.EachAs?.Name ?? "str";
                if (array is not (NameExpr or MemberExpr or IndexExpr))
                {
                    Error(array.Span, "while each goes through text that's in a variable, a field or an element; store this first");
                    return;
                }
                switch (given)
                {
                    case "str":
                        v.Type = PhiType.Str;
                        v.Capacity = 5;        // a character is 1 to 4 bytes
                        break;
                    case "int": v.Type = PhiType.Int; break;
                    case "u8" or "byt": v.Type = PhiType.U8; break;
                    case "chr": v.Type = PhiType.Chr; break;
                    default:
                        Error(v.Decl.EachAs!.Span, $"text is gone through as str (each character, the default), as int (each character's number), or as u8, byt or chr (each byte), not as {given}");
                        return;
                }
                v.Decl.EachOfText = given == "byt" ? "u8" : given;   // (byt is u8 by another name)
                return;
            }
            if (v.Decl.EachAs != null)
            {
                Error(v.Decl.EachAs.Span, $"`as` after while each is for text (while each c in name as int); this is {A(array.Type)}, whose elements come as they are");
                return;
            }
            // a vec's lanes, one at a time
            if (array.Type.IsVec && !v.Decl.EachFinds)
            {
                v.Type = array.Type.Lane!;
                return;
            }
            if (!array.Type.IsArray)
            {
                Error(array.Span, v.Decl.EachFinds ? $"`has ... when` looks through an array for an element, and this is {A(array.Type)}"
                                                   : $"while each goes through an array, and this is {A(array.Type)}");
                return;
            }
            PhiType element = array.Type.Element;
            v.Type = EachElementType(element);
            if (v.Type.IsObject)
            {
                // the element itself (an object, or a struct stored in the array), borrowed
                v.Ownership = Ownership.Borrowed;
                return;
            }
            if (element.IsString)
            {
                if (scope.Unit is UnitKind.Kernel or UnitKind.Program)
                {
                    v.Grows = true;
                    v.Capacity = StrMax + 1;
                }
                else v.Capacity = array is NameExpr { Symbol: VariableSymbol { Capacity: > 0 } source } ? source.Capacity : DefaultStrCapacity;
            }
        }

        /// <summary>
        /// while each c in text (a str, or a ptr&lt;u8&gt; to one), as the statements it stands for.
        /// i is the loop's own count of bytes; c is fetched and i moved on before the loop's
        /// statements, so a continue among them goes on to the next character.
        ///
        ///   as u8, as chr (a byte at a time)      as int (each character's number)
        ///     while text:i is not 0                 while text:i is not 0
        ///         c is text:i;                          c is text:i;
        ///         i++;                                  i++;
        ///         ...                                   if c >= 0xC0
        ///     ;;                                            c is c &amp; 7, 15 or 31 (by how many bytes follow);
        ///                                                   while text:i &amp; 0xC0 is 0x80
        ///   as str (each character, as text)                    c is c &lt;&lt; 6 | text:i &amp; 0x3F;
        ///     while text:i is not 0                             i++;
        ///         c is '';                                  ;;
        ///         c++ text:i as chr;                    ;;
        ///         i++;                                  ...
        ///         if text:(i - 1) >= 0xC0           ;;
        ///             while text:i &amp; 0xC0 is 0x80 and c.len &lt; 4
        ///                 c++ text:i as chr;
        ///                 i++;
        ///             ;;
        ///         ;;
        ///         ...
        ///     ;;
        ///
        /// Bytes that aren't a character come one at a time, and nothing reads past the zero
        /// at the text's end (a zero is no byte that follows another).
        /// </summary>
        Stmt BindTextLoop(WhileEachStmt each, string given, Scope scope)
        {
            Span at = each.Array.Span;
            VariableSymbol c = each.Element.Symbol!, count = each.Index.Symbol!;
            Expr C() => new NameExpr { Name = c.Name, Span = each.Element.NameSpan };
            Expr I() => new NameExpr { Name = count.Name, Span = at };
            Expr N(long n) => new NumberExpr { Value = n, Span = at };
            Expr Op(Expr l, BinaryOp op, Expr r) => new BinaryExpr { Left = l, Op = op, Right = r, Span = at };
            Expr As(Expr e, string type) => new CastExpr { Operand = e, TargetType = new TypeRef { Name = type, Span = at }, Span = at };
            Expr Byte(Expr? back = null) => As(new IndexExpr { Target = each.Array, Index = back ?? I(), Span = at }, "int");
            Stmt Set(Expr target, Expr value, AssignOp op = AssignOp.Set) => new AssignStmt { Target = target, Op = op, Value = value, Span = at };
            Stmt Next() => Set(I(), N(1), AssignOp.Add);
            Expr Follows() => Op(Op(Byte(), BinaryOp.BitAnd, N(0xC0)), BinaryOp.Equal, N(0x80));

            var loop = new WhileStmt { Condition = Op(Byte(), BinaryOp.NotEqual, N(0)), Span = each.Span };
            switch (given)
            {
                case "u8" or "chr":
                    loop.Body.Add(Set(C(), As(Byte(), given)));
                    loop.Body.Add(Next());
                    break;
                case "int":
                {
                    loop.Body.Add(Set(C(), Byte()));
                    loop.Body.Add(Next());
                    var two = new IfStmt { Condition = Op(C(), BinaryOp.GreaterEqual, N(0xE0)), Span = at };
                    two.Then.Add(Set(C(), Op(C(), BinaryOp.BitAnd, N(15))));
                    two.Else = new List<Stmt> { Set(C(), Op(C(), BinaryOp.BitAnd, N(31))) };
                    var three = new IfStmt { Condition = Op(C(), BinaryOp.GreaterEqual, N(0xF0)), Span = at };
                    three.Then.Add(Set(C(), Op(C(), BinaryOp.BitAnd, N(7))));
                    three.Else = new List<Stmt> { two };
                    var rest = new WhileStmt { Condition = Follows(), Span = at };
                    rest.Body.Add(Set(C(), Op(Op(C(), BinaryOp.ShiftLeft, N(6)), BinaryOp.BitOr, Op(Byte(), BinaryOp.BitAnd, N(0x3F)))));
                    rest.Body.Add(Next());
                    var more = new IfStmt { Condition = Op(C(), BinaryOp.GreaterEqual, N(0xC0)), Span = at };
                    more.Then.Add(three);
                    more.Then.Add(rest);
                    loop.Body.Add(more);
                    break;
                }
                default:
                {
                    loop.Body.Add(Set(C(), new StringExpr { Value = "", Span = at }));
                    loop.Body.Add(Set(C(), As(Byte(), "chr"), AssignOp.Add));
                    loop.Body.Add(Next());
                    Expr room = Op(new MemberExpr { Target = C(), Member = "len", MemberSpan = at, Span = at }, BinaryOp.Less, N(4));
                    var rest = new WhileStmt { Condition = Op(Follows(), BinaryOp.And, room), Span = at };
                    rest.Body.Add(Set(C(), As(Byte(), "chr"), AssignOp.Add));
                    rest.Body.Add(Next());
                    var more = new IfStmt { Condition = Op(Byte(Op(I(), BinaryOp.Subtract, N(1))), BinaryOp.GreaterEqual, N(0xC0)), Span = at };
                    more.Then.Add(rest);
                    loop.Body.Add(more);
                    break;
                }
            }
            loop.Body.AddRange(each.Body);

            // in a block of its own, with the loop's two variables declared in it
            var block = new IfStmt { Condition = new BoolExpr { Value = true, Span = at }, Span = each.Span };
            BindCondition(block.Condition, scope);
            block.Then.Add(each.Index);
            block.Then.Add(each.Element);
            block.Then.Add(BindStatement(Set(I(), N(0)), scope, classLevel: false));
            block.Then.Add(BindStatement(loop, scope, classLevel: false));
            return block;
        }

        /// <summary>The type of x in while each x in list: an element's, or for a struct, the struct itself.</summary>
        static PhiType EachElementType(PhiType element) =>
            element.IsObject || element.IsStruct ? PhiType.ObjectOf(element.Struct!) : element;

        /// <summary>new T name ...: an object, which PHI allocates and frees, or one that's already at an address.</summary>
        void DetermineObject(VariableSymbol v, PhiType type, Scope scope)
        {
            VarDecl d = v.Decl;
            v.Type = PhiType.Error;

            // if thing is Player p: p borrows the object thing holds (checked with the test)
            if (d.Narrows != null)
            {
                if (!type.IsStruct || type.Struct!.IsInterface) return;
                v.Ownership = Ownership.Borrowed;
                v.Type = PhiType.ObjectOf(type.Struct);
                return;
            }

            if (!type.IsStruct)
            {
                Error(d.Type.Span, $"new is for structs; {A(type)} is stored where it's declared, so leave out new: {type} {d.Name};");
                return;
            }
            if (d.Unsized)
            {
                // new T name[]: an array of objects that grows, or a parameter that borrows the
                // caller's array of them
                if (!v.IsParameter)
                {
                    if (scope.Unit is not (UnitKind.Kernel or UnitKind.Program)) return;
                    v.Ownership = Ownership.Owned;
                    v.GrowingArray = true;
                    v.Type = PhiType.ObjectOf(type.Struct!).OpenOf();
                    return;
                }
                v.Ownership = Ownership.Borrowed;
                v.Type = PhiType.ObjectOf(type.Struct!).OpenOf();
                return;
            }
            if (d.BufferSize != null)
            {
                // new T name[N]: N objects; new T name[atmost N]: none until they're added
                if (v.IsParameter)
                {
                    Error(d.BufferSize.Span, $"an array parameter takes an array of any length; leave out the size: new {type} {d.Name}[]");
                    return;
                }
                int? count = ConstantCount(d.BufferSize, scope);
                if (count == null) return;
                v.Ownership = Ownership.Owned;
                v.Type = PhiType.ObjectOf(type.Struct!).ArrayOf(count.Value) with { Filled = d.Filled };
                return;
            }

            if (d.AtAddress != null)
            {
                if (scope.Unit == UnitKind.Program)
                {
                    Error(d.AtAddress.Span, "a user program can't place an object at an address; only the kernel reaches memory directly");
                    return;
                }
                if (type.Struct!.OwnsObjects || type.Struct.IsInterface)
                {
                    Error(d.AtAddress.Span, type.Struct.IsInterface ? $"{A(type)} holds an object PHI allocated, not memory at an address"
                                                                    : $"{type} owns objects (new fields, or arrays without a size), which PHI can't manage in memory it didn't allocate");
                    return;
                }
                v.Ownership = Ownership.At;
            }
            else v.Ownership = Ownership.Owned;

            v.Type = PhiType.ObjectOf(type.Struct!);
        }

        /// <summary>
        /// Class variables are VALUE_Class_name, which nothing else in the program can change, so
        /// code compiled apart (a library) can use them by that name; asm blocks use {name}.
        /// Method variables are qualified too.
        /// </summary>
        void AssignVariableLabels()
        {
            foreach (BoundUnit unit in units.Values)
            {
                foreach (var (cls, scope) in classScopes.Where(p => p.Value.Unit == unit.Kind))
                    foreach (var (key, symbol) in scope.Names)
                    {
                        if (symbol is not VariableSymbol v) continue;
                        // by the name it's under: one declared again in a separate block is name#1, ...
                        v.Label = Templates.LabelVariable(cls.Name, key);
                    }

                foreach (var (method, scope) in methodScopes.Where(p => p.Value.Unit == unit.Kind))
                    foreach (var (key, symbol) in scope.Names)
                    {
                        if (symbol is not VariableSymbol v) continue;
                        // the code generator gives it a place in the method's stack frame
                        v.Label = Templates.LabelLocal(method.Symbol!.Label, key);
                        v.IsLocal = true;
                        if (!v.IsParameter) method.Symbol.Locals.Add(v);
                    }
            }
        }

        /// <summary>Called once everything is declared and nothing is bound: tools/port/dump looks at it there, by reflection.</summary>
        readonly Action? declared = null;

        // ================================================================ lookup

        Symbol? LookupSimple(string name, Scope scope)
        {
            Symbol? here = LookupHere(name, scope);
            if (here != null) return here;

            if (OtherClassWith(name, scope) is ClassDecl other)
                return classScopes[other].Names[name];

            if (Builtins.Constants.TryGetValue(name, out long value))
                return new ConstantSymbol { Name = name, Value = value };

            // ClassName.name
            int dot = name.IndexOf('.');

            // EnumName.VALUE
            if (dot > 0 && enums.TryGetValue(name[..dot], out EnumSymbol? owner))
            {
                foreach (var (member, number) in owner.Members)
                    if (member == name[(dot + 1)..])
                        return new ConstantSymbol { Name = name, Value = number, Type = PhiType.EnumOf(owner) };
            }

            if (dot > 0)
            {
                ClassDecl? cls = classScopes.Keys.FirstOrDefault(c => c.Name == name[..dot] && classScopes[c].Unit == scope.Unit);
                // (while the classes are being declared, one that's still to come is declared here, when
                // it's asked for: while each n in Later.list, whichever class comes first)
                if (cls != null && declaring && !bodiesDeclared.Contains(cls))
                {
                    SourceFile was = file;
                    DeclareBody(classScopes[cls]);
                    file = was;
                }
                if (cls != null && classScopes[cls].Names.TryGetValue(name[(dot + 1)..], out Symbol? qualified))
                    return qualified;
            }

            return null;
        }

        /// <summary>A name from another class in the same unit, if only one class has it.</summary>
        ClassDecl? OtherClassWith(string name, Scope scope)
        {
            var others = classScopes.Where(c => c.Value.Unit == scope.Unit && c.Key != scope.Class && c.Value.Names.ContainsKey(name)).ToList();
            return others.Count == 1 ? others[0].Key : null;
        }

        /// <summary>
        /// A name written without its class that is found in another file's class: convenient,
        /// but a typo or a missing declaration binds to it without a word, so it's a warning.
        /// Once per name in each class.
        /// </summary>
        void WarnOtherClass(string name, Span span, Scope scope)
        {
            string head = name.Split('.')[0];
            if (LookupHere(head, scope) != null || OtherClassWith(head, scope) is not ClassDecl other) return;
            if (other.File == file || classScopes[other].Names[head] is not VariableSymbol) return;
            if (!otherClassWarned.Add((scope.Class, head))) return;
            diagnostics.Warning(file, span, $"'{head}' is a variable of {other.Name}, in {Path.GetFileName(other.File.Path)}; write {other.Name}.{head} to say so");
        }

        readonly HashSet<(ClassDecl, string)> otherClassWarned = new();

        /// <summary>A name in the block, the method, self's fields or the class: everything but other classes.</summary>
        Symbol? LookupHere(string name, Scope scope)
        {
            if (scope.Method != null ? scope.Method == blockMethod : scope.Class == blockClass)
                for (int i = blockNames.Count - 1; i >= 0; i--)
                    if (blockNames[i].TryGetValue(name, out VariableSymbol? inBlock))
                        return inBlock;

            if (scope.Method != null && methodScopes.TryGetValue(scope.Method.Decl, out Scope? ms)
                && ms.Names.TryGetValue(name, out Symbol? local))
                return local;

            // in a struct's method, its fields by name
            if (scope.Class.ForStruct?.Symbol is StructSymbol owner && scope.Method is { Parameters.Count: > 0 } method
                && owner.Find(name) is FieldSymbol field)
                return new SelfFieldSymbol { Name = name, Self = method.Parameters[0], Offset = field.Offset, Type = field.Type };

            if (classScopes[scope.Class].Names.TryGetValue(name, out Symbol? member))
                return member;

            return null;
        }

        /// <summary>Names, plus x.len and struct fields reached by name (task.id, a.b.c).</summary>
        Symbol? Lookup(string name, Scope scope)
        {
            Symbol? direct = LookupSimple(name, scope);
            if (direct != null) return direct;

            string[] parts = name.Split('.');
            for (int split = parts.Length - 1; split >= 1; split--)
            {
                Symbol? head = LookupSimple(string.Join('.', parts[..split]), scope);
                if (head is SelfFieldSymbol sf) return ResolveSelfMembers(sf, parts[split..]);
                if (head is not VariableSymbol root) continue;
                return ResolveMembers(root, parts[split..]);
            }

            return null;
        }

        /// <summary>inner.x or items.len, where inner and items are fields of self.</summary>
        Symbol? ResolveSelfMembers(SelfFieldSymbol start, string[] members) =>
            // self holds the struct's address: one hop to the field, then on from there
            ResolvePath(start.Self, start.Name, start.Type, 0, new List<int> { start.Offset }, members);

        Symbol? ResolveMembers(VariableSymbol root, string[] members) =>
            ResolvePath(root, root.Name, root.Type, 0, null, members);

        /// <summary>
        /// Follows fields by name from a variable. Inside a struct a field is at a fixed offset;
        /// reaching into an object means reading the address it's at first (a hop).
        /// </summary>
        Symbol? ResolvePath(VariableSymbol root, string name, PhiType type, int offset, List<int>? hops, string[] members)
        {
            for (int i = 0; i < members.Length; i++)
            {
                string m = members[i];
                bool last = i == members.Length - 1;

                // a struct's own field named len or max comes first
                StructSymbol? fields = FieldsOf(type);
                if (m is "len" or "max" && last && fields?.Find(m) == null && type.Open && offset == 0 && hops == null && root.Type.Open)
                    return new LengthSymbol { Name = m, Open = root, Max = m == "max" };
                if (m is "len" or "max" && last && fields?.Find(m) == null && type.Open)
                {
                    // a field without a size: its count (or room) is where the field is
                    Symbol place = hops != null
                        ? new PathSymbol { Name = name, Root = root, BaseOffset = offset, Hops = new List<int>(hops), Type = type }
                        : new FieldPathSymbol { Name = name, Root = root, Offset = offset, Type = type };
                    return new LengthSymbol { Name = m, View = new NameExpr { Name = name, Symbol = place, Type = type }, Max = m == "max" };
                }
                if (m == "len" && last && fields?.Find(m) == null)
                {
                    // where the array or text is, for what's read when it runs
                    NameExpr Place()
                    {
                        Symbol place = hops != null
                            ? new PathSymbol { Name = name, Root = root, BaseOffset = offset, Hops = new List<int>(hops), Type = type }
                            : new FieldPathSymbol { Name = name, Root = root, Offset = offset, Type = type };
                        return new NameExpr { Name = name, Symbol = place, Type = type };
                    }
                    // counted as it's filled: read the count where the array is
                    if (type.Filled) return new LengthSymbol { Name = m, Filled = Place() };
                    if (type.IsInlineText || type.IsHeapText) return new LengthSymbol { Name = m, Text = Place() };
                    if (type.IsArray) return new LengthSymbol { Name = m, Count = type.Length };
                    if (type.IsVec) return new LengthSymbol { Name = m, Count = type.Lanes };
                    if (type.IsString && offset == 0 && hops == null) return new LengthSymbol { Name = m, Str = root };
                    return null;
                }
                if (m == "max" && last && fields?.Find(m) == null)
                {
                    // the most it can hold: elements for an array, characters for a str
                    if (type.IsArray) return new LengthSymbol { Name = m, Count = type.Length };
                    if (type.IsInlineText) return new LengthSymbol { Name = m, Count = type.Room - 1 };
                    if (type.IsHeapText) return new LengthSymbol { Name = m, Count = StrMax };
                    if (type.IsString && offset == 0 && hops == null && root.TextRef) return new LengthSymbol { Name = m, TextRef = root, Max = true };
                    if (type.IsString && offset == 0 && hops == null && root.Capacity > 0) return new LengthSymbol { Name = m, Count = root.Capacity - 1, Str = root };
                    return null;
                }

                // an object, or a pointer to a struct (p.x is p:0.x), holds the address its fields are at
                if (type.IsObject || type.IsPointer)
                {
                    hops ??= new List<int>();
                    hops.Add(0);
                }

                FieldSymbol? field = fields?.Find(m);
                if (field == null) return null;
                if (hops != null) hops[^1] += field.Offset;
                else offset += field.Offset;
                type = field.Type;
            }

            if (hops != null) return new PathSymbol { Name = name, Root = root, BaseOffset = offset, Hops = hops, Type = type };
            return new FieldPathSymbol { Name = name, Root = root, Offset = offset, Type = type };
        }

        /// <summary>A name used as a value that is really a method: how to call it there.</summary>
        string? MethodHint(string name, string arguments, Scope scope)
        {
            if (ResolveCallee(name, scope) is not MethodSymbol and not BuiltinFunction && !IsStructMethodName(name, scope)) return null;
            return $"'{name}' is a method; to use its result as a value, put the call in parentheses: ({name}{arguments})";
        }

        string SourceText(Expr e) => file.Text[e.Span.Start..e.Span.End];

        /// <summary>An expression as it's written, if that's short enough to quote; else what it is.</summary>
        string Written(Expr e)
        {
            if (e.Span.End > e.Span.Start && e.Span.End <= file.Text.Length)
            {
                // (an expression's span ends where its last part does, before the brackets that close
                // round that part, `3 * (2 << (f & 7))`, and starts after those that open round its first:
                // they're taken in, as far as they're the brackets it leaves open)
                int start = e.Span.Start, end = e.Span.End;
                int depth = 0, lowest = 0;
                for (int i = start; i < end; i++)
                {
                    if (file.Text[i] == '(') depth++;
                    else if (file.Text[i] == ')') lowest = Math.Min(lowest, --depth);
                }
                // (lowest below 0: brackets closed that opened before it, `a) + (a` of `(a) + (a)`)
                int before = -lowest, after = depth + before;
                while (before > 0)
                {
                    int k = start - 1;
                    while (k >= 0 && file.Text[k] is ' ' or '\t') k--;
                    if (k < 0 || file.Text[k] != '(') break;
                    start = k;
                    before--;
                }
                while (after > 0)
                {
                    int k = end;
                    while (k < file.Text.Length && file.Text[k] is ' ' or '\t') k++;
                    if (k >= file.Text.Length || file.Text[k] != ')') break;
                    end = k + 1;
                    after--;
                }
                string text = file.Text[start..end].Trim();
                if (before == 0 && after == 0 && text.Length is > 0 and <= 30 && !text.Contains('\n')) return text;
            }
            return Describe(e);
        }

        /// <summary>`e as T` as a fix to write: e in brackets when it's more than one part (a sum, a
        /// shift ...), as `as` takes only the part beside it (`3 * 2 as u32` is 3 * (2 as u32)).</summary>
        string WrittenAs(Expr e, string type)
        {
            string text = Written(e);
            return OnePart(text) ? $"{text} as {type}" : $"({text}) as {type}";
        }

        string WrittenAs(Expr e, PhiType type) => WrittenAs(e, type.ToString());

        /// <summary>e as one part of a sum it's put in: in brackets when it's more than one itself.</summary>
        string WrittenPart(Expr e)
        {
            string text = Written(e);
            return OnePart(text) ? text : $"({text})";
        }

        /// <summary>Whether text is one part: nothing outside brackets but a name, a number or an index
        /// (`n`, `xc:best`, `(a + b)`), not `a + b` or `(a) + (a)`, whose parts are apart.</summary>
        static bool OnePart(string text)
        {
            int depth = 0;
            bool quoted = false;
            foreach (char c in text)
            {
                if (c == '\'') quoted = !quoted;
                else if (quoted) continue;
                else if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && c is ' ' or '\t') return false;
            }
            return true;
        }

        string DescribeMissing(string name, Scope scope)
        {
            UnitKind other = scope.Unit == UnitKind.Boot ? UnitKind.Os : UnitKind.Boot;
            string head = name.Split('.')[0];
            if (scope.Method != null && methodScopes[scope.Method.Decl].Names.ContainsKey(head + "#0")
                || scope.Method == null && classScopes[scope.Class].Names.ContainsKey(head + "#0"))
                return $"'{head}' is declared only inside blocks (if, else, while) that have ended here; declare it before them to use it here";
            if (name.Contains('.') && LookupSimple(head, scope) is VariableSymbol v)
            {
                if (v.Type.IsVec)
                    return $"'{head}' is {A(v.Type)}, which has no method {name[(head.Length + 1)..]}; it has .len (its lanes) and " +
                           $"{string.Join(", ", VecMethodNames.Order(StringComparer.Ordinal))}";
                // (a ref the name goes through, which wasn't seen before the binder: see RefPaths)
                if (IsRefCell(v.Type))
                    return $"'{head}' is {A(v.Type)}, and what's after it is in the object it refers to: write ({head}).{name[(head.Length + 1)..]}";
                return FieldsOf(v.Type) is StructSymbol fields ? $"{fields.Name} has no field '{name[(head.Length + 1)..]}'" : $"'{head}' is {A(v.Type)}, which has no '{name[(head.Length + 1)..]}'";
            }

            if (OnlyElsewhere(name) is string elsewhere) return elsewhere;
            // a name without its class is found in another class only while one class has it
            var having = classScopes.Where(c => c.Value.Unit == scope.Unit && c.Key != scope.Class && c.Value.Names.ContainsKey(head))
                                    .Select(c => c.Key.Name).Distinct().Order(StringComparer.Ordinal).ToList();
            if (!name.Contains('.') && having.Count > 1)
                return $"'{name}' is in {having.Count} classes ({string.Join(", ", having)}), so it needs its class: write " +
                       string.Join(" or ", having.Take(3).Select(c => $"{c}.{name}"));
            if (scope.Unit == UnitKind.Kernel) return $"unknown name '{name}'";
            bool inOtherUnit = classScopes.Values.Any(s => s.Unit == other && s.Names.ContainsKey(head));
            if (inOtherUnit)
            {
                string where = other == UnitKind.Boot ? $"the {BootBase} class" : $"an {KernelBase} class";
                return $"'{head}' is declared in {where}; the boot sector and the OS classes are built separately and can't share variables";
            }

            return $"unknown name '{name}'";
        }

        // ================================================================ statements

        void BindStatements(List<Stmt> body, Scope scope, bool classLevel)
        {
            for (int i = 0; i < body.Count; i++)
            {
                if (outsideStructs.Count > 0 && StructCallsFirst(body[i], scope) is var (first, now))
                {
                    body[i] = now;
                    body.InsertRange(i, first);     // (each bound in its turn, then the statement)
                }
                // free r;  with r a ref: the ref's own Free, and an error here if it says it couldn't
                if (body[i] is FreeStmt throughRef && RefFree(throughRef, scope) is List<Stmt> steps)
                {
                    body.RemoveAt(i);
                    body.InsertRange(i, steps);     // (each bound in its turn)
                }
                // call Adopt: child as ref root as ref;  a ref made for each, just before the call
                if (body[i] is CallStmt withRefs && RefArgumentsFirst(withRefs, scope) is List<Stmt> refsFirst)
                    body.InsertRange(i, refsFirst);     // (each bound in its turn, then the call)
                // if n is Number k, when n: n a ref to an interface: where its object is, asked once, just before
                if (RefTested(body[i], scope) is Stmt found)
                    body.Insert(i, found);              // (bound now, and the test on the next round)
                List<Stmt> before = settled;
                settled = new();
                body[i] = BindOne(body[i], scope, classLevel);
                body.InsertRange(i, settled);       // (bound already)
                i += settled.Count;
                settled = before;
                if (body[i] is VarDecl { Then: Stmt then } decl)
                {
                    decl.Then = null;
                    body.Insert(i + 1, then);   // bound on the next round
                }
            }
        }

        /// <summary>
        /// A struct C gives back by value is written into a variable (call place is Lib.F: ...;).
        /// Where a statement uses such a call as a value ((Ray.Fade: red 0.5) given to another
        /// function, a field of what one gives, a variable declared from one) the call is made
        /// first, into a variable of the binder's own, which the statement then names. Gives the
        /// statements that go first and the statement as it is then; null when it has none.
        /// A value that may not be worked out at all (the right of and / or) is left as it is.
        /// </summary>
        (List<Stmt> First, Stmt Now)? StructCallsFirst(Stmt stmt, Scope scope)
        {
            var first = new List<Stmt>();
            OutsideFunctionDecl? GivesStruct(Expr e) =>
                e is CallExpr { CalleeTarget: null } c && outsideFunctions.TryGetValue(c.Callee, out OutsideFunctionDecl? f)
                && (f.StructResult != null || f.ResultType is { IsStruct: true }) && f.Result != null ? f : null;    // (StructResult once it's lowered)
            CallStmt Into(Expr place, CallExpr call)
            {
                var made = new CallStmt { ResultTarget = place, Callee = call.Callee, CalleeSpan = call.CalleeSpan, Span = call.Span };
                made.Arguments.AddRange(call.Arguments);
                return made;
            }
            Expr Lift(Expr e)
            {
                switch (e)
                {
                    case BinaryExpr { Op: BinaryOp.And or BinaryOp.Or } or ThrowsExpr:
                        return e;
                    case NameExpr named when outsideFunctions.TryGetValue(named.Name, out OutsideFunctionDecl? plain) && plain.Parameters.Count == 0
                                             && Lookup(named.Name, scope) == null:
                        // ((Ray.Vector2Zero) is the call, of a function that takes nothing)
                        return Lift(new CallExpr { Callee = named.Name, CalleeSpan = named.Span, Span = named.Span });
                    case CallExpr call:
                        for (int k = 0; k < call.Arguments.Count; k++) call.Arguments[k] = Lift(call.Arguments[k]);
                        if (call.CalleeTarget != null) call.CalleeTarget = Lift(call.CalleeTarget);
                        if (GivesStruct(call) is not OutsideFunctionDecl f) return e;
                        string name = $"given#{call.Span.Start}#{structCalls++}";
                        var decl = new VarDecl { Type = new TypeRef { Name = f.Result!.Name, Span = call.Span }, Name = name, NameSpan = call.Span, Span = call.Span };
                        DeclareHidden(decl, scope);
                        first.Add(decl);
                        first.Add(Into(new NameExpr { Name = name, Span = call.Span }, call));
                        return new NameExpr { Name = name, Span = call.Span };
                }
                foreach (var property in e.GetType().GetProperties())
                {
                    if (!property.CanWrite || property.GetIndexParameters().Length > 0) continue;
                    if (typeof(Expr).IsAssignableFrom(property.PropertyType) && property.GetValue(e) is Expr inner)
                    {
                        Expr lifted = Lift(inner);
                        if (!ReferenceEquals(lifted, inner)) property.SetValue(e, lifted);
                    }
                }
                foreach (var property in e.GetType().GetProperties())
                    if (property.GetIndexParameters().Length == 0 && property.GetValue(e) is List<Expr> list)
                        for (int k = 0; k < list.Count; k++) list[k] = Lift(list[k]);
                return e;
            }

            Stmt now = stmt;
            switch (stmt)
            {
                case CallStmt call:
                    for (int k = 0; k < call.Arguments.Count; k++) call.Arguments[k] = Lift(call.Arguments[k]);
                    break;
                case VarDecl { Values.Count: 1, Then: null } decl when GivesStruct(decl.Values[0]) != null && decl.Type.Name == GivesStruct(decl.Values[0])!.Result!.Name:
                {
                    // Color half: (Ray.Fade: red 0.5);  is the variable, then the call into it
                    var call = (CallExpr)decl.Values[0];
                    for (int k = 0; k < call.Arguments.Count; k++) call.Arguments[k] = Lift(call.Arguments[k]);
                    decl.Values.Clear();
                    decl.Then = Into(new NameExpr { Name = decl.Name, Span = decl.NameSpan }, call);
                    break;
                }
                case VarDecl decl:
                    for (int k = 0; k < decl.Values.Count; k++) decl.Values[k] = Lift(decl.Values[k]);
                    break;
                case AssignStmt { Op: AssignOp.Set, Values: null } assign when GivesStruct(assign.Value) != null:
                {
                    var call = (CallExpr)assign.Value;
                    for (int k = 0; k < call.Arguments.Count; k++) call.Arguments[k] = Lift(call.Arguments[k]);
                    now = Into(assign.Target, call);
                    break;
                }
                case AssignStmt assign:
                    assign.Value = Lift(assign.Value);
                    if (assign.Values != null)
                        for (int k = 0; k < assign.Values.Count; k++) assign.Values[k] = Lift(assign.Values[k]);
                    break;
                case LogStmt log:
                    for (int k = 0; k < log.Values.Count; k++) log.Values[k] = Lift(log.Values[k]);
                    break;
                case ReturnStmt { Value: Expr value } back:
                    back.Value = Lift(value);
                    break;
                case IfStmt { Condition: not ThrowsExpr } test:
                {
                    Expr lifted = Lift(test.Condition);
                    if (!ReferenceEquals(lifted, test.Condition)) typeof(IfStmt).GetProperty(nameof(IfStmt.Condition))!.SetValue(test, lifted);
                    break;
                }
            }
            return first.Count > 0 || !ReferenceEquals(now, stmt) ? (first, now) : null;
        }
        int structCalls;

        /// <summary>One statement on its own (a loop's step): with what's to be worked out before it, in a block.</summary>
        Stmt BindStatement(Stmt stmt, Scope scope, bool classLevel)
        {
            List<Stmt> before = settled;
            settled = new();
            Stmt bound = BindOne(stmt, scope, classLevel);
            if (settled.Count > 0)
            {
                var block = new IfStmt { Condition = new BoolExpr { Value = true, Type = PhiType.Bool, Span = stmt.Span }, Span = stmt.Span };
                block.Then.AddRange(settled);
                block.Then.Add(bound);
                bound = block;
            }
            settled = before;
            return bound;
        }

        /// <summary>What's worked out before the statement being bound: the indexes <see cref="Settle(Expr, Scope, Func{Expr, bool}?)"/> kept.</summary>
        List<Stmt> settled = new();

        /// <summary>
        /// A place that's read more than once by what's done with it (added to, gone through, compared,
        /// given to a method): an index in it that calls something is worked out before, once, and kept in
        /// a variable of the binder's own. So is one that what's done could change (moves says which).
        /// </summary>
        void Settle(Expr place, Scope scope, Func<Expr, bool>? moves = null) => settled.AddRange(Settled(place, scope, moves));

        /// <summary>The same inside an expression: it's worked out just before the expression is.</summary>
        void SettleIn(Expr whole, Expr place, Scope scope)
        {
            List<Stmt> first = Settled(place, scope, null);
            if (first.Count > 0) (whole.First ??= new()).AddRange(first);
        }

        /// <summary>
        /// A struct (or its sized text) given to a method out of an array that grows: the call asks where that array is
        /// as well (see <see cref="Moves"/>), so an index on the way to it that calls something is worked out before, once.
        /// </summary>
        void SettlePlace(Expr argument, Scope scope)
        {
            if (argument is not AddrExpr { CodeLabel: null } && !argument.Type.IsInlineText) return;
            Expr place = argument is AddrExpr addr ? addr.Operand : argument;
            Expr e = place;
            while (e is IndexExpr or MemberExpr { Call: null })
            {
                Expr of = e is IndexExpr ix ? ix.Target : ((MemberExpr)e).Target;
                if (e is IndexExpr && of.Type.Open)
                {
                    if (HasWrittenCall(of)) SettleIn(argument, place, scope);
                    return;
                }
                if (of.Type.IsPointer || of.Type.IsObject) return;
                e = of;
            }
        }

        List<Stmt> Settled(Expr place, Scope scope, Func<Expr, bool>? moves)
        {
            var first = new List<Stmt>();
            Expr Keep(Expr value)
            {
                string name = $"kept#{structCalls++}";
                var decl = new VarDecl { Type = new TypeRef { Name = "int", Span = value.Span }, Name = name, NameSpan = value.Span, Span = value.Span };
                DeclareHidden(decl, scope);
                if (decl.Symbol is not VariableSymbol kept) return value;
                kept.Type = value.Type;
                Expr Kept() => new NameExpr { Name = name, Span = value.Span, Symbol = kept, Type = kept.Type };
                first.Add(new AssignStmt { Target = Kept(), Op = AssignOp.Set, Value = value, Span = value.Span });
                return Kept();
            }
            // (with one that calls something, those before it are kept as well: they're worked out first to last)
            Expr Walk(Expr e, bool before = false)
            {
                switch (e)
                {
                    case IndexExpr index:
                        // (a character's, of a text that was settled as a value is)
                        if (index.First != null) first.AddRange(index.First);
                        index.First = null;
                        bool calls = !index.Index.Type.IsError && HasWrittenCall(index.Index);
                        index.Target = Walk(index.Target, before || calls);
                        if (!index.Index.Type.IsError && (calls || moves != null && moves(index.Index) || before && ConstantFolder.Evaluate(index.Index) == null)) index.Index = Keep(index.Index);
                        return index;
                    case MemberExpr { Call: null } member:
                        member.Target = Walk(member.Target, before);
                        return member;
                    case MemberExpr { OfRef: true } live:
                        live.Target = Walk(live.Target, before);
                        return live;
                    default:
                        // (a pointer a call gave)
                        return e.Type.IsPointer && HasWrittenCall(e) ? Keep(e) : e;
                }
            }
            // (an element or a field: what else there may be isn't a place, and is worked out once as it is)
            if (place is IndexExpr or MemberExpr { Call: null } or MemberExpr { OfRef: true }) Walk(place);
            return first;
        }

        /// <summary>
        /// Whether what's added to a place in turn could change an index in it: one that reads a length or a
        /// text's character, or anything a method one of the values calls could set.
        /// </summary>
        static Func<Expr, bool> MovedBy(List<Expr> values)
        {
            bool calls = values.SelectMany(SyntaxWalker.Nodes).Any(CouldCall);
            return index => SyntaxWalker.Nodes(index).Any(n =>
                n is NameExpr { Symbol: LengthSymbol } or MemberExpr { TextLength: true } or MemberExpr { FilledLength: true }
                || n is IndexExpr { Target.Type: { IsString: true } or { IsTextPointer: true } }
                || calls && (n is IndexExpr or MemberExpr or NameExpr { Symbol: FieldPathSymbol or SelfFieldSymbol or PathSymbol }
                             || n is NameExpr { Symbol: VariableSymbol { IsLocal: false, IsParameter: false } }));
        }

        /// <summary>A call, in what may not be bound yet: (Name) is one with nothing given.</summary>
        static bool CouldCall(Node n) => n is CallStmt or CallExpr or NameExpr { InParens: true } or MemberExpr { InParens: true };

        /// <summary>Whether a loop's body could change an index in the array it goes through: it's the array it was when the loop began.</summary>
        Func<Expr, bool> MovedIn(List<Stmt> body, Scope scope)
        {
            var nodes = body.SelectMany(SyntaxWalker.Nodes).ToList();
            bool calls = nodes.Any(CouldCall);
            return index => SyntaxWalker.Nodes(index).Any(n =>
                n is IndexExpr or MemberExpr or NameExpr { Symbol: LengthSymbol or FieldPathSymbol or SelfFieldSymbol or PathSymbol }
                || n is NameExpr { Symbol: VariableSymbol v } && (nodes.Any(s => Names(SetBy(s), v.Name)) || !v.IsLocal && !v.IsParameter && calls && SetByAMethod(v, scope.Class)));
        }

        Stmt BindOne(Stmt stmt, Scope scope, bool classLevel)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
            statementAtClassLevel = classLevel;
            switch (stmt)
            {
                case VarDecl decl:
                    // ref Node walk: list as ref;  ref Node also: walk;  the declaration, then the value set
                    if (Parser.IsRefName(decl.Type.Name) && !decl.IsNew && decl.Values.Count == 1 && decl.BufferSize == null && decl.Then == null)
                    {
                        decl.Then = new AssignStmt
                        {
                            Target = new NameExpr { Name = decl.Name, Span = decl.NameSpan }, Op = AssignOp.Set, Value = decl.Values[0],
                            Span = decl.Span,
                        };
                        decl.Values.Clear();
                    }
                    BindVarDecl(decl, scope, classLevel);
                    ShowInBlock(decl);
                    return decl;

                case ConstDecl:
                    return stmt; // handled when names were declared

                case LogStmt log:
                    for (int i = 0; i < log.Values.Count; i++)
                    {
                        Expr value = log.Values[i];
                        BindExpr(value, scope);
                        log.Values[i] = value = ErrorMessage(value, scope);
                        KeepTextPointer(value);
                        if (value.Type.IsArray && value.Type.Element == PhiType.U8 && value is NameExpr or MemberExpr)
                            Error(value.Span, $"can't print a u8 array; to print the text in it (up to a zero byte), write addr {Describe(value)}");
                        else if (!value.Type.IsError && !value.Type.IsNumeric && !value.Type.IsWide && !value.Type.IsFloat && !value.Type.IsString && !value.Type.IsVec)
                            Error(value.Span, $"can't print {A(value.Type)}; print one element or field at a time");
                    }
                    return log;

                case AskStmt ask:
                    // (who.name, who a ref: a name isn't found through one, and this one can't be written another way)
                    bool throughRef = ask.Target.Name.IndexOf('.') is int dot and > 0 && Lookup(ask.Target.Name, scope) == null
                                      && Lookup(ask.Target.Name[..dot], scope) is VariableSymbol head && IsRefCell(head.Type);
                    if (!throughRef) BindExpr(ask.Target, scope);
                    if (throughRef || !ask.Target.Type.IsError && (!ask.Target.Type.IsString || ask.Target.Symbol is not VariableSymbol))
                        Error(ask.Target.Span, "ask needs a str variable to store the answer in, like: str name:[40]; ask name;");
                    else if (ask.Target.Symbol is VariableSymbol { TextRef: true } caller)
                        Error(ask.Target.Span, $"ask into a str of this method's own, then copy it: str answer: [80]; ask answer; {caller.Name} is answer;");
                    return ask;

                case ExitStmt exit:
                    if (exit.Code != null)
                    {
                        BindExpr(exit.Code, scope);
                        RequireNumeric(exit.Code, "exit code");
                    }
                    return exit;

                case OutStmt o:
                    if (scope.Unit == UnitKind.Program)
                        Error(o.Span, "user programs can't use ports; only the kernel can talk to hardware");
                    BindExpr(o.Port, scope);
                    BindExpr(o.Value, scope);
                    o.Port = Convert(o.Port, PhiType.U16, "the port");
                    o.Value = Convert(o.Value, PhiType.U32, "the value");
                    return o;

                case FreeStmt f:
                    BindExpr(f.Pointer, scope);
                    // (a ref by its name went to the ref's own Free before this: see RefFree)
                    if (IsRefCell(f.Pointer.Type) && saidStoreFirst.Contains(f.Pointer)) { }      // (said already)
                    else if (IsRefCell(f.Pointer.Type))
                        Error(f.Pointer.Span, $"free takes a ref by its name: store this one first (ref {RefersTo(f.Pointer.Type)!.Name} found: ...;) and free that");
                    else if (f.Pointer.Type.IsObject)
                        Error(f.Pointer.Span, $"PHI frees {Describe(f.Pointer)} itself when it goes away; to empty a new field now, write {Describe(f.Pointer)} is empty;");
                    else if (!f.Pointer.Type.IsError && !f.Pointer.Type.IsNumeric)
                        Error(f.Pointer.Span, $"free needs a pointer from new, not {A(f.Pointer.Type)}");
                    else if (f.Pointer.Type is { IsPointer: true, Pointee: { IsStruct: true } pointee }
                             && (pointee.Struct!.IsInterface || pointee.Struct.Typed || pointee.Struct.OwnsObjects))
                        f.Owner = pointee.Struct; // its objects go with it
                    f.Releaser = HeapMethod("Heap.Free", f.Span, scope, "free");
                    return f;

                case TakesStmt takes:
                    BindTakes(takes, scope);
                    return takes;

                case UnsafeStmt u:
                    unsafeDepth++;
                    BindStatements(u.Body, scope, classLevel: false);
                    unsafeDepth--;
                    return u;

                case LockedStmt locked:
                    BindExpr(locked.Lock, scope);
                    if (!locked.Lock.Type.IsError)
                    {
                        if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                            Error(locked.Span, "locked needs 32-bit code (a Kernel or a Program): 16-bit code has one core");
                        else if (locked.Lock.Type.Kind != TypeKind.Lock || locked.Lock.Type.IsArray || !IsAssignable(locked.Lock))
                            Error(locked.Lock.Span, $"locked needs a lock, and '{Describe(locked.Lock)}' is {A(locked.Lock.Type)}; declare one like lock guard;");
                    }
                    BindStatements(locked.Body, scope, classLevel: false);
                    return locked;

                case AtomicStmt atomic:
                {
                    Expr value = atomic.Value;
                    Expr? expected = atomic.Expected;
                    BindAtomic(atomic.Target, ref value, ref expected, atomic.Op is AtomicOp.Add or AtomicOp.Subtract, atomic.Span, scope);
                    atomic.Value = value;
                    atomic.Expected = expected;
                    return atomic;
                }

                case CallStmt call:
                    BindCall(call, scope);
                    if (call.ResultTarget is { Type: { IsArray: true } or { IsString: true } }) Settle(call.ResultTarget, scope);
                    // a whole number answered into a target of another type goes in as any value does
                    if (AnswerConverted(call) is Stmt converted) return converted;
                    // an answer that could say it failed, and nothing to hear it
                    if (call.ResultTarget == null && FailsOf(call.Resolved) is FailTest dropped)
                        diagnostics.Warning(file, call.CalleeSpan, $"{CalleeName(call.Resolved, call)} can fail ({FailingAnswer(dropped)} says it did), and its answer is dropped here; " +
                            $"guard it (if call {call.Callee} ... throws err), or keep its answer and test it");
                    return call;

                case ThrowStmt t:
                {
                    if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                        Error(t.Span, "throw needs 32-bit code (a Kernel or a Program)");
                    if (t.Values is [StringExpr literal])
                        t.Text = literal;
                    else
                    {
                        // several values (or one that isn't a literal) are one text, as ('a' b) is
                        var text = new TextExpr { Span = t.Values[0].Span.To(t.Values[^1].Span) };
                        text.Parts.AddRange(t.Values);
                        t.Text = text;
                    }
                    BindExpr(t.Text, scope);
                    return t;
                }

                case IfStmt ifs:
                    BindCondition(ifs.Condition, scope);
                    BindBlock(ifs.Then, scope);
                    if (ifs.Else != null) BindBlock(ifs.Else, scope);
                    return ifs;

                case WhenStmt w:
                    BindWhen(w, scope);
                    return w;

                case WhileStmt loop:
                    blockNames.Add(new()); // the counter is in sight only in the loop
                    if (loop.Init != null)
                    {
                        BindVarDecl(loop.Init, scope, classLevel: false);
                        ShowInBlock(loop.Init);
                    }
                    BindCondition(loop.Condition, scope);
                    if (loop.Step != null) loop.Step = BindStatement(loop.Step, scope, classLevel: false);
                    loopDepth++;
                    var counted = CountedRange(loop, scope);
                    if (counted != null) counterRanges.Add(counted.Value);
                    VariableSymbol? measured = counted is var (counter, least, _) && least >= 0 ? BelowLength(loop, counter) : null;
                    if (measured != null) counterBelowLengths.Add((counted!.Value.Item1, measured));
                    BindBlock(loop.Body, scope);
                    if (measured != null) counterBelowLengths.RemoveAt(counterBelowLengths.Count - 1);
                    if (counted != null) counterRanges.RemoveAt(counterRanges.Count - 1);
                    loopDepth--;
                    blockNames.RemoveAt(blockNames.Count - 1);
                    return loop;

                case WhileEachStmt each:
                {
                    if (!each.Finds) blockNames.Add(new()); // the element is in sight only in the loop
                    BindVarDecl(each.Index, scope, classLevel: false);
                    ShowInBlock(each.Index);
                    BindVarDecl(each.Element, scope, classLevel: false);
                    ShowInBlock(each.Element);
                    if (each.Element.EachOf != null) each.Array = each.Element.EachOf;
                    if (!each.Array.Type.IsError) Settle(each.Array, scope, MovedIn(each.Body, scope));
                    var element = each.Element.Symbol;
                    var index = each.Index.Symbol;
                    if (element != null && index != null && !element.Type.IsError && each.Array.Type.IsVec)
                    {
                        Stmt vecLoop = BindVecLoop(each, scope);
                        blockNames.RemoveAt(blockNames.Count - 1);
                        return vecLoop;
                    }
                    if (element != null && index != null && !element.Type.IsError && each.Element.EachOfText is string given)
                    {
                        Stmt textLoop = BindTextLoop(each, given, scope);
                        blockNames.RemoveAt(blockNames.Count - 1);
                        return textLoop;
                    }
                    if (element != null && index != null && !element.Type.IsError)
                    {
                        var current = new IndexExpr
                        {
                            Target = each.Array,
                            Index = new NameExpr { Name = index.Name, Span = each.Array.Span, Symbol = index, Type = index.Type },
                            Span = each.Array.Span,
                        };
                        BindExpr(current, scope);
                        each.Current = current;
                        if (!element.Type.IsObject)   // (objects and structs are the element itself)
                        {
                            var target = new NameExpr { Name = element.Name, Span = each.Element.NameSpan, Symbol = element, Type = element.Type };
                            each.Fetch = BindStatement(new AssignStmt { Target = target, Op = AssignOp.Set, Value = current, Span = each.Span }, scope, classLevel: false);
                        }
                    }
                    loopDepth++;
                    BindBlock(each.Body, scope);
                    loopDepth--;
                    if (!each.Finds) blockNames.RemoveAt(blockNames.Count - 1);
                    return each;
                }

                case BreakStmt or ContinueStmt:
                    if (loopDepth == 0)
                        Error(stmt.Span, $"{(stmt is BreakStmt ? "break" : "continue")} can only be used inside a while loop");
                    return stmt;

                case ReturnStmt ret:
                    BindReturn(ret, scope);
                    return ret;

                case AssignStmt assign:
                    return BindAssign(assign, scope);

                case AppendArrayStmt bytes:
                    // (made by AppendWholeArrays, its arrays bound already: its count is its own variable)
                    BindExpr(bytes.Count, scope);
                    return bytes;
            }

            throw new InvalidOperationException($"unexpected statement {stmt.GetType().Name}");
        }

        /// <summary>
        /// The parts of an atomic step: a variable, field or element in memory, a number or bln
        /// of up to 32 bits or a pointer, and values that fit it (an amount, for ++ and --).
        /// </summary>
        void BindAtomic(Expr target, ref Expr value, ref Expr? expected, bool amount, Span span, Scope scope)
        {
            BindExpr(target, scope);
            BindExpr(value, scope);
            if (expected != null) BindExpr(expected, scope);
            if (target.Type.IsError || value.Type.IsError || expected is { Type.IsError: true }) return;
            if (scope.Unit is UnitKind.Boot or UnitKind.Os)
            {
                Error(span, "atomic needs 32-bit code (a Kernel or a Program): 16-bit code has one core");
                return;
            }
            if (!IsAssignable(target))
            {
                Error(target.Span, "atomic works on a variable, a field or an array element");
                return;
            }
            // (a pointer is as wide as an address: 8 bytes in 64-bit code)
            bool pointer = target.Type.IsPointer && !target.Type.IsArray;
            if (!target.Type.IsNumeric || !pointer && target.Type.ElementSize is not (1 or 2 or 4))
            {
                Error(target.Span, $"atomic works on a pointer, or a number or bln of up to 32 bits, and '{Describe(target)}' is {A(target.Type)}");
                return;
            }
            value = Convert(value, amount ? PhiType.Int : target.Type, "the value");
            if (expected != null) expected = Convert(expected, target.Type, "the value it's compared with");
        }

        void BindVarDecl(VarDecl decl, Scope scope, bool classLevel)
        {
            VariableSymbol? v = decl.Symbol;
            if (v == null) return;          // already reported (e.g. a duplicate name)
            if (v.Type.IsError) return;     // already reported (e.g. dec isn't supported)
            if (v.Type.Kind == TypeKind.Lock && decl.Values.Count > 0)
            {
                Error(decl.Span, $"a lock starts free: declare it without a value, like lock {decl.Name};");
                return;
            }

            if (decl.IsNew)
            {
                BindNewDecl(decl, v, scope);
                return;
            }

            if (v.Type.IsVec)
            {
                BindVecDecl(decl, v, scope, classLevel);
                return;
            }

            // Sound own: other;  the struct as it always starts, then own is other; (which
            // BindStatements puts after it, so it's bound and built as if it were written)
            if (v.Type.IsStruct && !v.Type.IsArray && decl.Values.Count == 1)
            {
                decl.Then = new AssignStmt
                {
                    Target = new NameExpr { Name = decl.Name, Span = decl.NameSpan },
                    Op = AssignOp.Set,
                    Value = decl.Values[0],
                    Span = decl.Span,
                };
                decl.Values.Clear();
            }

            for (int i = 0; i < decl.Values.Count; i++)
            {
                Expr value = decl.Values[i];
                BindExpr(value, scope);
                CheckNotKeepingResult(value, v.Type.Element, $"'{decl.Name}'");
                // str s: f; writes a float or 64-bit number out as text, like s is f;
                if (v.Type.IsString && !v.Type.IsArray && (value.Type.IsFloat || value.Type.IsWide)) continue;
                decl.Values[i] = ConvertChecked(value, v.Type.Element, $"'{decl.Name}'");
            }

            // str path: home '/DOCS'; reads like text being built, but several values make an array:
            // one text is written in parentheses, and an array of anything but literals says so too
            if (v.Type.Kind == TypeKind.Str && v.Type.IsArray && decl.BufferSize == null && decl.Values.Count > 1
                && decl.Values.Any(e => e is not (StringExpr or TextExpr or NameExpr { InParens: true } or MemberExpr { InParens: true })))
                Error(decl.NameSpan,
                    $"several values make '{decl.Name}' a str array of {decl.Values.Count}; for one text built from them, put them in parentheses: " +
                    $"str {decl.Name}: ({string.Join(" ", decl.Values.Select(DescribeValue))}); for an array, put each value that isn't a literal in its own: ({DescribeValue(decl.Values.First(e => e is not StringExpr))})");

            // text for a ptr<u8> is the address of the string, which only the generated code knows
            // and a float or 64-bit number in a str is written out as text by code, too
            var constants = decl.Values.Select(e => e.Type.IsString && !v.Type.Element.IsString
                                                    || v.Type.Element.IsString && (e.Type.IsFloat || e.Type.IsWide) ? null
                                                    : v.Type.Element.IsFloat && ConstantValue(e) is long whole ? AsFloat(whole, e.Type)
                                                    // (a chr's is its character, not its number)
                                                    : v.Type.Element.IsString && e.Type.IsChar && ConstantValue(e) is long code ? code == 0 ? "" : ((char)(byte)code).ToString()
                                                    : ConstantValue(e)).ToList();
            bool allConstant = constants.All(c => c != null);

            if (allConstant)
                v.StaticValues = constants.Select(c => c!).ToList();

            // a method or loop variable is set every time its declaration runs (to zero if it
            // has no value); a class variable with constant values is simply stored that way
            if (!classLevel || v.IsParameter || !allConstant)
                v.NeedsInitCode = true;

            if (v.GrowingArray)
            {
                if (decl.Values.Count > 0)
                    Error(decl.Values[0].Span, $"an array without a size starts empty; add to it with {decl.Name}++ ...;");
                HeapMethod("Heap.Alloc", decl.NameSpan, scope, $"array '{decl.Name}' (it grows)");
                HeapMethod("Heap.Free", decl.NameSpan, scope, $"array '{decl.Name}' (it grows)");
            }
            if (v.GrowingElements)
            {
                HeapMethod("Heap.Alloc", decl.NameSpan, scope, $"str array '{decl.Name}' (its elements grow)");
                HeapMethod("Heap.Free", decl.NameSpan, scope, $"str array '{decl.Name}' (its elements grow)");
            }

            // a str that grows keeps its text on the heap; a class variable's constant starts in the
            // program's data (so it's there before any class starts), and moves when it outgrows it
            if (v.Grows)
            {
                if (!classLevel || !allConstant)
                {
                    v.StaticValues = null;
                    v.NeedsInitCode = true;
                }
                HeapMethod("Heap.Alloc", decl.NameSpan, scope, $"str '{decl.Name}' (no size, so it grows)");
                HeapMethod("Heap.Free", decl.NameSpan, scope, $"str '{decl.Name}' (no size, so it grows)");
            }
        }

        /// <summary>
        /// new T x;  new T x: 1 2;  new T x: other;  new T x at 0xB8000;
        /// The declaration runs every time it's reached: it allocates the object the first time,
        /// and after that empties and reuses it (so a loop doesn't allocate on every round).
        /// </summary>
        void BindNewDecl(VarDecl decl, VariableSymbol v, Scope scope)
        {
            v.NeedsInitCode = true;
            StructSymbol type = v.Type.Struct!;
            if (decl.Narrows != null) return;   // the object the if or when found

            if (v.Type.IsObjectArray)
            {
                if (decl.Values.Count > 0)
                    Error(decl.Values[0].Span, $"an array of objects starts with each one zeroed (or, with atmost or no size, none); set them after, like {decl.Name}:0.field is ...;");
                HeapMethod("Heap.Alloc", decl.Span, scope, "new");
                HeapMethod("Heap.Free", decl.Span, scope, "new");
                return;
            }

            if (decl.AtAddress != null)
            {
                BindExpr(decl.AtAddress, scope);
                if (decl.AtAddress.Type.IsError) return;
                if (!decl.AtAddress.Type.IsNumeric)
                    Error(decl.AtAddress.Span, $"at needs an address (a number or a pointer), not {A(decl.AtAddress.Type)}");
                else
                    decl.AtAddress = Convert(decl.AtAddress, PhiType.U32, "the address");
                return;
            }

            if (HeapMethod("Heap.Alloc", decl.Span, scope, "new") == null) return;
            var target = new NameExpr { Name = decl.Name, Span = decl.NameSpan, Symbol = v, Type = v.Type };

            // new Point b: a;  new Point p: (Make: 1 2);  new Node first: empty;  the whole object from one value
            if (decl.Values.Count == 1)
            {
                Expr only = decl.Values[0];
                allowObjectTemp = true;
                BindExpr(only, scope);
                allowObjectTemp = false;
                if (only.Type.IsError) return;
                if (only.Type.IsObject || only.Type.IsStruct || only is EmptyExpr)
                {
                    decl.Source = BindObjectAssign(target, only, decl.Span, scope);
                    return;
                }
            }
            else foreach (Expr value in decl.Values) BindExpr(value, scope);

            // new Point p: 1 2;  the fields in order; any left over start at zero
            List<FieldSymbol> fields = type.Fields;
            if (decl.Values.Count > fields.Count)
            {
                Error(decl.Values[fields.Count].Span, $"{type.Name} has {Plural(fields.Count, "field")}, but {decl.Values.Count} values were given");
                return;
            }
            for (int i = 0; i < decl.Values.Count; i++)
            {
                FieldSymbol field = fields[i];
                Expr value = decl.Values[i];
                if (value.Type.IsError) continue;
                if (!field.Type.IsNumeric && !field.Type.IsMethod)
                {
                    Error(value.Span, $"{type.Name}.{field.Name} is {A(field.Type)}, which can't be given in a list of values; set it after, like {decl.Name}.{field.Name} is ...;");
                    continue;
                }
                var fieldTarget = new NameExpr
                {
                    Name = $"{decl.Name}.{field.Name}",
                    Span = value.Span,
                    Symbol = new PathSymbol { Name = decl.Name, Root = v, Hops = new List<int> { field.Offset }, Type = field.Type },
                    Type = field.Type,
                };
                CheckNotKeepingResult(value, field.Type, $"{type.Name}.{field.Name}");
                Expr converted = ConvertChecked(value, field.Type, $"{type.Name}.{field.Name}");
                decl.FieldValues.Add(new AssignStmt { Target = fieldTarget, Op = AssignOp.Set, Value = converted, Span = value.Span });
            }
        }

        /// <summary>
        /// x is value, where x is an object or a struct: the values are copied (never the
        /// address), a call's new object is handed over, and empty frees an owned object.
        /// </summary>
        ObjectAssignStmt? BindObjectAssign(Expr target, Expr value, Span span, Scope scope)
        {
            StructSymbol type = target.Type.Struct!;
            bool owned = IsOwnedPlace(target);
            ObjectAssignKind kind;

            if (value is EmptyExpr)
            {
                if (!owned)
                {
                    Error(value.Span, $"only a new variable or new field can be emptied, and '{Describe(target)}' isn't one");
                    return null;
                }
                kind = ObjectAssignKind.Clear;
            }
            else if (value.Type.IsPointer && value.Type.Pointee?.Struct == type)
            {
                Error(value.Span, $"this is a pointer; to copy what it points at, write {Describe(value)}:0");
                return null;
            }
            else if (type.IsInterface && !owned)
            {
                Error(target.Span, $"'{Describe(target)}' borrows its {type.Name}, which can't be replaced; only a new variable, field or element gets another");
                return null;
            }
            else if (type.IsInterface && value.Type.Struct != type)
            {
                // a struct's object, into an interface it has
                if (InterfaceValueError(value, type) is string why)
                {
                    Error(value.Span, why);
                    return null;
                }
                kind = IsObjectCall(value) ? ObjectAssignKind.Move : ObjectAssignKind.Copy;
            }
            else if (!(value.Type.IsObject || value.Type.IsStruct) || !RefFits(value.Type.Struct, type))
            {
                // (a ref given what a call made: a new object that nothing would own)
                if (Parser.IsRefName(type.Name) && value.Type.IsObject && RefersTo(target.Type) == value.Type.Struct && HasCall(value))
                    Error(value.Span, $"'{Describe(target)}' is {A(Parser.RefWritten(type.Name))}, which refers to {A(value.Type.Struct!.Name)} something else owns, and this call gives a new one that nothing would: "
                        + $"store it first (new {value.Type.Struct.Name} kept: {(value is NameExpr { InParens: true } ? $"({SourceText(value)})" : SourceText(value))};) and refer to that ({Describe(target)} is kept as ref;)");
                else
                    Error(value.Span, $"'{Describe(target)}' is {A(Parser.RefWritten(type.Name))}, so it can only be given another {Parser.RefWritten(type.Name)}, not {A(value.Type)}");
                return null;
            }
            else kind = IsObjectCall(value) ? ObjectAssignKind.Move : ObjectAssignKind.Copy;

            if (kind == ObjectAssignKind.Copy && !(value is NameExpr or IndexExpr or MemberExpr))
            {
                Error(value.Span, $"can't copy {A(type.Name)} from this; use a variable, field or element");
                return null;
            }
            if (scope.Unit is UnitKind.Boot or UnitKind.Os)
            {
                Error(span, "copying a whole struct needs 32-bit code (a Kernel or a Program); set its fields one at a time");
                return null;
            }

            // whatever may allocate or free needs the heap
            if (owned || kind != ObjectAssignKind.Copy || type.OwnsObjects)
            {
                if (HeapMethod("Heap.Alloc", span, scope, $"copying {A(type.Name)}") == null) return null;
            }

            return new ObjectAssignStmt { Target = target, Value = value, Kind = kind, Struct = type, TargetOwned = owned, Span = span };
        }

        /// <summary>
        /// Why a value can't go where an interface goes, or null when it can: a struct that has
        /// it, as a call's new object or one a new variable, field or element owns (an object
        /// keeps its type table just before it, which a struct stored in place doesn't have).
        /// </summary>
        string? InterfaceValueError(Expr value, StructSymbol iface)
        {
            if (value.Type.IsError) return null;
            StructSymbol? s = value.Type.IsObject || value.Type.IsStruct ? value.Type.Struct : null;
            if (s == iface && value.Type.IsObject) return null;
            if (s == null || s.IsInterface || !s.Interfaces.Contains(iface))
                return $"{A(iface.Name)} holds an object of a struct that has {iface.Name}, and this is {A(value.Type)}" +
                       (s is { IsInterface: false } && iface.Members.Count > 0 ? $" (struct.{s.Name} has {iface.Name} {{ ... }} would give it one)" : "");
            if (value.Type.IsObject && (IsObjectCall(value) || IsOwnedPlace(value))) return null;
            return $"{A(iface.Name)} takes {A(s.Name)} that's an object: this one is {(value.Type.IsStruct ? "stored in place" : "borrowed")}, so declare it with new (new {s.Name} {Describe(value)};)";
        }

        /// <summary>A call whose result is a new object, which the caller takes over.</summary>
        internal static bool IsObjectCall(Expr e) => e.Type.IsObject && e is CallExpr or NameExpr { Call: not null } or MemberExpr { Call: not null };

        /// <summary>Set just before binding a value that may be a call returning an object (the only places those can go).</summary>
        bool allowObjectTemp;

        /// <summary>A long, a string, or null if the value isn't known at compile time.</summary>
        static object? ConstantValue(Expr e) => e switch
        {
            StringExpr s when e.Type.IsString => s.Value,
            DecimalExpr d => d.Value,
            NameExpr { Symbol: FloatConstantSymbol k } => k.Value,
            _ => ConstantFolder.Evaluate(e),
        };

        static bool IsAssignable(Expr target) => target switch
        {
            NameExpr { Symbol: VariableSymbol or FieldPathSymbol or SelfFieldSymbol or PathSymbol } => true,
            IndexExpr or MemberExpr => true,
            _ => false,
        };

        Stmt BindAssign(AssignStmt assign, Scope scope)
        {
            BindExpr(assign.Target, scope);
            if (assign.Value is not EmptyExpr) NoteRefSet(assign.Target);
            // parent is root as ref;  parent is empty;
            if (IsRefCell(assign.Target.Type) && assign.Op == AssignOp.Set && !assign.Bare && BindRefAssign(assign, scope) is Stmt forRef) return forRef;
            if (!IsRefCell(assign.Target.Type) && !assign.Target.Type.IsError && assign.Value is CastExpr { TargetType.Name: "ref" } notHeld)
            {
                PhiType into = assign.Target.Type;
                Error(notHeld.Span, into.IsObject || into.IsStruct
                    ? $"'{Describe(assign.Target)}' is {(into.IsObject ? "an object of its own" : "a struct kept in place")}, so it can't refer to another: a reference goes in a ref (ref {into} name;). To copy, leave 'as ref' out"
                    : $"a reference goes in a ref (ref Node name;), and '{Describe(assign.Target)}' is {A(into)}");
                return assign;
            }
            // (a number, a pointer or a character set is written once, and its place is read once)
            if (assign.Op != AssignOp.Set || assign.Target.Type is { IsArray: true } or { IsString: true } || FilledArrayOf(assign.Target) != null)
                Settle(assign.Target, scope, MovedBy(assign.Values ?? new List<Expr> { assign.Value }));
            if (assign.Target.Type.IsArray && assign.Op == AssignOp.Set && !assign.Bare) return BindArrayAssign(assign, scope);
            if (assign.Target.Type.Filled || IsGrowingArray(assign.Target)) return BindAppend(assign, scope);
            if (FilledArrayOf(assign.Target) is Expr counted) return BindSetLength(assign, counted, scope);
            bool toStr = assign.Target.Type.IsString && !assign.Target.Type.IsArray;
            if (assign.Target.Type.IsVec && assign.Values is { Count: > 1 } lanes && assign.Op == AssignOp.Set)
            {
                // v is 1.0 2.0 3.0 4.0;  a lane each
                foreach (Expr lane in lanes) BindExpr(lane, scope);
                if (lanes.Any(l => l.Type.IsError)) return assign;
                assign.Value = MakeVec(assign.Target.Type, lanes, assign.Span, $"'{Describe(assign.Target)}'");
                assign.Values = null;
                return assign;
            }
            if ((assign.Values is { Count: > 1 } && (toStr || !assign.ValueIsWhole)) || (toStr && assign.Op == AssignOp.Add))
                return BindStringBuild(assign, scope);

            allowObjectTemp = assign.Target.Type.IsObject || assign.Target.Type.IsStruct;
            BindExpr(assign.Value, scope);
            allowObjectTemp = false;
            if (toStr) assign.Value = ErrorMessage(assign.Value, scope);    // text = err; is its message

            Expr target = assign.Target;
            if (target.Type.IsError || assign.Value.Type.IsError) return assign;

            // objects (and whole structs) are copied, never shared
            if ((target.Type.IsObject || target.Type.IsStruct) && IsAssignable(target))
            {
                if (assign.Op != AssignOp.Set)
                {
                    Error(assign.Span, $"{OpText(assign.Op)} only works on numbers, and '{Describe(target)}' is {A(target.Type)}");
                    return assign;
                }
                return BindObjectAssign(target, assign.Value, assign.Span, scope) ?? (Stmt)assign;
            }

            if (!IsAssignable(target))
            {
                Error(target.Span, "only variables, fields and array elements can be assigned");
                return assign;
            }

            if (target.Type.IsArray && assign.Op == AssignOp.Add)
            {
                string n = Describe(target);
                Error(target.Span, $"'{n}' always has {target.Type.Length} elements, so ++ can't add to it: declare it {n}[atmost {target.Type.Length}] to fill it as it goes, or {n}[] to let it grow");
                return assign;
            }
            if (target.Type.IsArray)
            {
                Error(target.Span, $"can't assign a whole array; set one element at a time, like {Describe(target)}:0 is 5;");
                return assign;
            }

            if (target.Type.IsStruct)
            {
                Error(target.Span, $"can't assign a whole {target.Type}; set its fields one at a time");
                return assign;
            }

            // x^^ 3 for a 64-bit or a floating point number: x multiplied by itself that many
            // times, written out, so the power is a number known when the program is built
            // (a whole number of up to 32 bits takes any power: the generator has a loop for it)
            if (assign.Op == AssignOp.Power && (target.Type.IsWide || target.Type.IsFloat))
            {
                BindExpr(assign.Value, scope);
                if (assign.Value.Type.IsError) return assign;
                if (ConstantFolder.Evaluate(assign.Value) is not long power || power < -MostPower || power > MostPower)
                {
                    Error(assign.Value.Span, $"'{Describe(target)}' is {A(target.Type)}, whose power is a whole number written here, from -{MostPower} to {MostPower} (x^^ 3); for one worked out as the program runs, multiply in a loop");
                    return assign;
                }
                Expr One(long n) => Convert(new NumberExpr { Value = n, Span = assign.Value.Span, Type = PhiType.Int }, target.Type, "the power");
                Expr Times(long count)
                {
                    Expr product = target;
                    for (long i = 1; i < count; i++)
                        product = new BinaryExpr { Op = BinaryOp.Multiply, Left = product, Right = target, Span = assign.Span, Type = target.Type };
                    return product;
                }
                // to the power 0 is 1; below 0 it's 1 over that many (and 0 in whole numbers, as an int's is)
                Expr powered = power == 0 ? One(1)
                    : power > 0 ? Times(power)
                    : target.Type.IsFloat ? new BinaryExpr { Op = BinaryOp.Divide, Left = One(1), Right = Times(-power), Span = assign.Span, Type = target.Type }
                    : One(0);
                return new AssignStmt { Target = target, Op = AssignOp.Set, Value = powered, Span = assign.Span };
            }

            Expr value = assign.Value;

            if (assign.Op != AssignOp.Set)
            {
                if (!target.Type.IsNumeric && !target.Type.IsWide && !target.Type.IsFloat)
                {
                    Error(assign.Span, $"{OpText(assign.Op)} only works on numbers, and '{Describe(target)}' is {A(target.Type)}");
                    return assign;
                }

                // (a 64-bit value added to a smaller variable: what doesn't fit is the variable's to say)
                value = target.Type.IsWide || target.Type.IsFloat ? Convert(value, target.Type, "the right side")
                    : value.Type.IsWide && !target.Type.IsPointer ? Convert(value, target.Type, $"'{Describe(target)}'")
                    : Convert(value, PhiType.Int, "the right side");
                var op = assign.Op switch
                {
                    AssignOp.Add => BinaryOp.Add,
                    AssignOp.Subtract => BinaryOp.Subtract,
                    AssignOp.Multiply => BinaryOp.Multiply,
                    AssignOp.Divide => BinaryOp.Divide,
                    AssignOp.Power => BinaryOp.Power,
                    _ => BinaryOp.Modulo,
                };
                var combined = new BinaryExpr { Op = op, Left = target, Right = value, Span = assign.Span };
                combined.Type = target.Type.IsFloat ? FloatType(target.Type, value.Type) : ArithmeticType(target.Type, value.Type);
                value = combined;
                if (!target.Type.IsWide && !target.Type.IsFloat && WholeNumber(target.Type) && WholeNumber(combined.Right.Type) && op != BinaryOp.Power)
                    value = MixedCompound(combined, target, assign, scope);
            }
            // a float or 64-bit number is written out as text the way s is '' v; does
            else if (target.Type.IsString && (value.Type.IsFloat || value.Type.IsWide))
            {
                var build = new StringBuildStmt { Target = target, Span = assign.Span };
                build.Parts.Add(value);
                return build;
            }
            else
            {
                if (value is StringExpr literal && target.Type.IsString) CheckLiteralFits(literal, target);
                CheckNotKeepingResult(value, target.Type, $"'{Describe(target)}'");
                value = ConvertChecked(value, target.Type, $"'{Describe(target)}'");
            }

            return new AssignStmt { Target = target, Op = AssignOp.Set, Value = value, Span = assign.Span };
        }

        /// <summary>
        /// x++ v (and --, **, //, %%) of a signed number and an unsigned one, by the rule x is x + v
        /// follows (C#'s, with what the compiler can see): as before where the signed one can't be
        /// below 0; worked out as the signed type where the unsigned one is below its top, and put back
        /// with a check; otherwise as an i64, which goes back into x only when it's seen to fit, and
        /// is an error when it isn't (as C# refuses uint x; x += i; for an int i).
        /// </summary>
        Expr MixedCompound(BinaryExpr combined, Expr target, AssignStmt assign, Scope scope)
        {
            Expr left = combined.Left, right = combined.Right;
            PhiType? wider = MixedSigns(combined, 32, scope);
            if (wider == null)
            {
                if (ReferenceEquals(left, combined.Left) && ReferenceEquals(right, combined.Right)) return combined;
                // (the unsigned side made signed: the sum is signed, and back in x it's checked)
                combined.Type = ArithmeticType(combined.Left.Type, combined.Right.Type);
                return combined.Type == target.Type ? combined : ConvertChecked(combined, target.Type, $"'{Describe(target)}'");
            }
            combined.Left = Recast(combined.Left, wider);
            combined.Right = Recast(combined.Right, wider);
            combined.Type = wider;
            var (low, high) = ValueRange(combined);
            var (least, most) = WholeRange(target.Type);
            if (low >= least && high <= most) return Recast(combined, target.Type);
            bool unsignedTarget = !target.Type.IsSigned;
            string op = OpText(assign.Op);
            string fix = unsignedTarget
                ? $"if it's never below 0, have it in {A(target.Type)} (putting it in one is checked as it runs); `{WrittenAs(right, target.Type)}` keeps its low bits, as 1.1 did; or keep '{Describe(target)}' in an i64"
                : $"if it's never past {WholeRange(target.Type).high}, have it in {A(target.Type)} (putting it in one is checked as it runs); `{WrittenAs(right, target.Type)}` keeps its low bits, as 1.1 did; or keep '{Describe(target)}' in an i64";
            string plain = assign.Op switch { AssignOp.Add => "+", AssignOp.Subtract => "-", AssignOp.Multiply => "*", AssignOp.Divide => "/", _ => "%" };
            Error(assign.Span, $"'{Describe(target)}' is {A(target.Type)} and {Written(right)} is {A(right.Type)}: `{Describe(target)}{op} {Written(right)}` works them out " +
                               $"together as an i64, as `{Describe(target)} is {Describe(target)} {plain} {WrittenPart(right)}` does, and that may not go back into {A(target.Type)}; {fix}");
            return combined;
        }

        /// <summary>The largest power a 64-bit or floating point number is raised to with ^^ (it's written out as that many multiplications).</summary>
        const int MostPower = 64;

        /// <summary>
        /// when x / is a b / else: x is a number, an enum or text, and each value has to be the same
        /// kind. A value written twice is an error, and so is an enum's value left out with no else
        /// (a warning: the when does nothing for it).
        /// </summary>
        void BindWhen(WhenStmt w, Scope scope)
        {
            if (w.Branches.Any(b => b.TypeName != null))
            {
                BindTypeWhen(w, scope);
                return;
            }
            BindExpr(w.Subject, scope);
            PhiType t = w.Subject.Type;
            bool text = t.IsString || t.IsTextPointer;
            if (!t.IsError && !text && !t.IsNumeric && !t.IsWide && !t.IsFloat)
                Error(w.Subject.Span, $"when needs a number, an enum or text, and this is {A(t)}");

            var seen = new Dictionary<long, Expr>();
            var seenText = new Dictionary<string, Expr>();
            foreach (WhenBranch branch in w.Branches)
            {
                for (int i = 0; i < branch.Values.Count; i++)
                {
                    Expr value = branch.Values[i];
                    BindExpr(value, scope);
                    if (t.IsError || value.Type.IsError) continue;

                    if (text)
                    {
                        if (!value.Type.IsString && !value.Type.IsTextPointer)
                            Error(value.Span, $"this when is on text, so each value is text too, and this is {A(value.Type)}");
                        else if (value is StringExpr s && !seenText.TryAdd(s.Value, value))
                            Error(value.Span, $"'{s.Value}' is already a value of this when (line {LineOf(seenText[s.Value])})");
                        continue;
                    }

                    if (t.IsEnum != value.Type.IsEnum || (t.IsEnum && value.Type != t))
                    {
                        Error(value.Span, t.IsEnum
                            ? $"this when is on {A(t)}, so each value is one of {t}'s (like {t}.{t.Enum!.Members[0].Name}), and this is {A(value.Type)}"
                            : $"this when is on {A(t)}, and this is {A(value.Type)}; write `as {t}` if that's meant");
                        continue;
                    }
                    value = Convert(value, t.IsEnum || t.IsWide || t.IsFloat ? t : PhiType.Int, "each value of this when");
                    branch.Values[i] = value;
                    if (ConstantFolder.Evaluate(value) is long k && !seen.TryAdd(k, value))
                        Error(value.Span, $"{(value is NameExpr n ? n.Name : k.ToString())} is already a value of this when (line {LineOf(seen[k])})");
                }
                BindBlock(branch.Body, scope);
            }
            if (w.Else != null) BindBlock(w.Else, scope);

            if (t.IsEnum && w.Else == null)
            {
                var missing = t.Enum!.Members.Where(m => !seen.ContainsKey(m.Value)).Select(m => $"{t}.{m.Name}").ToList();
                if (missing.Count > 0)
                    diagnostics.Warning(file, w.Span, $"this when does nothing for {string.Join(", ", missing)}; add {(missing.Count == 1 ? "it" : "them")}, or an else");
            }
        }

        /// <summary>when shape  /  is Circle c ... ;;  /  is Rect r ... ;;  the struct an interface value holds.</summary>
        void BindTypeWhen(WhenStmt w, Scope scope)
        {
            if (!boundSubjects.Remove(w.Subject)) BindExpr(w.Subject, scope);
            var seen = new HashSet<StructSymbol>();
            foreach (WhenBranch branch in w.Branches)
            {
                if (branch.TypeName == null)
                {
                    Error(branch.Span, "this when picks a branch by the struct it holds, so each is names one, like is Player p");
                    continue;
                }
                branch.Struct = TypeTested(w.Subject, branch.TypeName, branch.TypeSpan);
                if (branch.Struct != null && !seen.Add(branch.Struct))
                    Error(branch.TypeSpan, $"{branch.TypeName} already has a branch in this when");
                BindBlock(branch.Body, scope);
            }
            if (w.Else != null) BindBlock(w.Else, scope);
        }

        int LineOf(Node n) => file.GetLocation(n.Span.Start).Line;

        /// <summary>
        /// b is a; with both arrays: the same kind of element, and room for it: a fixed array takes
        /// one of the same length, an atmost one any that can't hold more than it can.
        /// </summary>
        Stmt BindArrayAssign(AssignStmt assign, Scope scope)
        {
            Expr target = assign.Target;
            if (assign.Values is { Count: > 1 })
            {
                Error(assign.Values[1].Span, $"'{Describe(target)}' takes a whole array, or one element at a time ({Describe(target)}:0 is ...)");
                return assign;
            }
            Expr source = assign.Value;
            BindExpr(source, scope);
            if (target.Type.IsError || source.Type.IsError) return assign;
            Settle(source, scope);
            if (!IsAssignable(target))
            {
                Error(target.Span, "only variables, fields and array elements can be assigned");
                return assign;
            }
            if (CheckArrayPair(target, source, assign.Span, "copied into") is false) return assign;
            if (target.Type.IsObjectArray)
                HeapMethod("Heap.Alloc", assign.Span, scope, "copying objects");
            // one inside the other, or the same one (as far as can be told here): tree.kids:0.kids is tree.kids
            bool overlaps = Steps(target) is { } into && Steps(source) is { } from && SameStart(into, from) != Same.No;
            return new ArrayAssignStmt { Target = target, Source = source, Overlaps = overlaps, Span = assign.Span };
        }

        /// <summary>
        /// Two arrays that can be copied (into: the left can hold the right) or compared: the same
        /// kind of element, and lengths that fit. False after reporting why not.
        /// </summary>
        bool CheckArrayPair(Expr left, Expr right, Span span, string how)
        {
            PhiType a = left.Type, b = right.Type;
            if (!b.IsArray || !a.IsArray)
            {
                Expr other = a.IsArray ? right : left;
                Expr array = a.IsArray ? left : right;
                Error(other.Span, how == "copied into"
                    ? $"'{Describe(array)}' is an array, so it takes another whole array, and this is {A(other.Type)}; for one element, write {Describe(array)}:0 is ..."
                    : $"an array is compared with another whole array, and this is {A(other.Type)}");
                return false;
            }
            if (a.Element != b.Element)
            {
                Error(span, $"'{Describe(left)}' holds {A(a.Element)} and '{Describe(right)}' {A(b.Element)}; they have to hold the same kind");
                return false;
            }
            if (how == "copied into" && !a.Open && !b.Open)
            {
                if (!a.Filled && (b.Filled || a.Length != b.Length))
                {
                    Error(span, b.Filled
                        ? $"'{Describe(left)}' always has {a.Length} elements, and '{Describe(right)}' has as many as were added; make it [atmost {a.Length}] to take that"
                        : $"'{Describe(left)}' has {a.Length} elements and '{Describe(right)}' {b.Length}; a whole array is copied into one of the same length (or an atmost one with room)");
                    return false;
                }
                if (a.Filled && b.Length > a.Length)
                {
                    Error(span, $"'{Describe(right)}' can hold {b.Length}, more than '{Describe(left)}' has room for ({a.Length})");
                    return false;
                }
            }
            return true;
        }

        /// <summary>A variable that's an array without a size: it grows.</summary>
        internal static bool IsGrowingArray(Expr e) => e is NameExpr { Symbol: VariableSymbol { GrowingArray: true } } || IsFieldView(e);

        /// <summary>A struct's array field without a size (scores[] in a struct): it grows, as its struct's.</summary>
        internal static bool IsFieldView(Expr e) => e.Type.Open && e is NameExpr { Symbol: FieldPathSymbol or PathSymbol or SelfFieldSymbol } or MemberExpr { Call: null };

        /// <summary>The [atmost N] array whose count this .len reads, or null.</summary>
        internal static Expr? FilledArrayOf(Expr e) => e switch
        {
            NameExpr { Symbol: LengthSymbol { Filled: Expr array } } => array,
            NameExpr { Symbol: LengthSymbol { View: Expr view, Max: false } } => view,
            NameExpr { Symbol: LengthSymbol { Open: VariableSymbol { GrowingArray: true } v, Max: false } } length =>
                new NameExpr { Name = v.Name, Span = length.Span, Symbol = v, Type = v.Type },
            MemberExpr { FilledLength: true } m => m.Target,
            _ => null,
        };

        /// <summary>Whether the statement being bound is in a class's own code (for one the binder writes in its place).</summary>
        bool statementAtClassLevel;

        /// <summary>list++ a b; adds each value at the end; list++; adds one element of zeros.</summary>
        Stmt BindAppend(AssignStmt assign, Scope scope)
        {
            Expr target = assign.Target;
            string name = Describe(target);
            if (assign.Op != AssignOp.Add)
            {
                Error(assign.Span, $"'{name}' is filled as it goes: add to its end with {name}++ value; set one that's in it with {name}:i is value;");
                return assign;
            }
            if (!assign.Bare && AppendWholeArrays(assign, scope) is Stmt whole) return whole;

            var append = new AppendStmt { Target = target, Span = assign.Span };
            if (target.Type.IsObjectArray || IsGrowingArray(target))
            {
                HeapMethod("Heap.Alloc", assign.Span, scope, $"adding to '{name}'");
                HeapMethod("Heap.Free", assign.Span, scope, $"adding to '{name}'");
            }
            if (assign.Bare) return append;

            PhiType element = target.Type.Element;
            if (element.IsObject)
            {
                // list++ a b; adds copies of a and b; list++ (Make: 1); takes the call's new object
                foreach (Expr value in assign.Values ?? new List<Expr> { assign.Value })
                {
                    allowObjectTemp = true;
                    BindExpr(value, scope);
                    allowObjectTemp = false;
                    if (value.Type.IsError) continue;
                    bool place = value is NameExpr or IndexExpr or MemberExpr && !IsObjectCall(value);
                    if (element.Struct!.IsInterface && value.Type.Struct != element.Struct && InterfaceValueError(value, element.Struct) is string why)
                        Error(value.Span, why);
                    else if (!element.Struct.IsInterface && (!(value.Type.IsObject || value.Type.IsStruct) || value.Type.Struct != element.Struct))
                        Error(value.Span, $"'{name}' holds {element.Struct!.Name} objects, so it takes another {element.Struct.Name} (a copy of a variable, field or element, or a call's new one), not {A(value.Type)}");
                    else if (!place && !IsObjectCall(value))
                        Error(value.Span, $"'{name}' takes a copy of {A(element.Struct.Name)} from a variable, field or element, or a call's new one");
                    else append.Values.Add(value);
                }
                return append;
            }
            if (element.IsStruct)
            {
                // list++ a b; adds copies of a and b, byte for byte
                foreach (Expr value in assign.Values ?? new List<Expr> { assign.Value })
                {
                    BindExpr(value, scope);
                    if (value.Type.IsError) continue;
                    if (!(value.Type.IsStruct || value.Type.IsObject) || value.Type.IsArray || !RefFits(value.Type.Struct, element.Struct) || value is not (NameExpr or IndexExpr or MemberExpr))
                        Error(value.Span, $"'{name}' holds {element.Struct!.Name}s, so it takes a copy of another {element.Struct.Name} (a variable, field or element), not {A(value.Type)}");
                    else append.Values.Add(value);
                }
                return append;
            }
            if (element.IsString)
            {
                // names++ 'Ann' 'Bob'; adds each as text (numbers written out)
                foreach (Expr value in assign.Values ?? new List<Expr> { assign.Value })
                {
                    BindExpr(value, scope);
                    if (value.Type.IsError) continue;
                    KeepTextPointer(value);
                    if (!value.Type.IsNumeric && !value.Type.IsString && !value.Type.IsTextPointer)
                        Error(value.Span, $"'{name}' holds text, so it takes text or a number, not {A(value.Type)}");
                    else append.Values.Add(value);
                }
                return append;
            }
            if (!element.IsNumeric && !element.IsMethod && !element.IsWide && !element.IsFloat)
            {
                Error(assign.Value.Span, $"{A(element)} is added with {name}++; on its own (an element of zeros), then set its fields through {name}:({name}.len - 1)");
                return assign;
            }

            foreach (Expr value in assign.Values ?? new List<Expr> { assign.Value })
            {
                BindExpr(value, scope);
                if (value.Type.IsError) continue;
                append.Values.Add(ConvertChecked(value, element, $"an element of '{name}'"));
            }
            return append;
        }

        /// <summary>
        /// list++ other; adds every element of another array (or of itself), as list++ would add
        /// each one, in the order the values are written: list++ 1 other 2; adds 1, other's
        /// elements, then 2. How many each array has is read before anything is added, as what
        /// ++ adds always is, so list++ list; doubles it. Written as the statements it stands
        /// for, which every compiler then builds as it builds those: in a block of its own, each
        /// array's count kept first, then a loop for each. Null when no value is a whole array.
        /// </summary>
        Stmt? AppendWholeArrays(AssignStmt assign, Scope scope)
        {
            Expr target = assign.Target;
            List<Expr> values = assign.Values ?? new List<Expr> { assign.Value };
            // (only a variable, field or element can be a whole array: anything else is one element)
            var arrays = new List<Expr>();
            foreach (Expr value in values)
            {
                if (value is not (NameExpr { Call: null } or MemberExpr { Call: null } or IndexExpr)) continue;
                BindExpr(value, scope);
                if (value.Type.IsArray) arrays.Add(value);
            }
            if (arrays.Count == 0) return null;
            foreach (Expr array in arrays) Settle(array, scope, MovedBy(values));

            PhiType element = target.Type.Element;
            foreach (Expr array in arrays)
            {
                PhiType other = array.Type.Element;
                bool same = other == element || other.IsString && element.IsString
                            || other.IsStruct && element.IsStruct && other.Struct == element.Struct
                            || (other.IsObject || other.IsStruct) && element.IsObject && other.Struct == element.Struct;
                if (!same)
                {
                    Error(array.Span, $"'{Describe(target)}' holds {A(element)} and '{Describe(array)}' {A(other)}; an array added whole has to hold the same kind");
                    return assign;
                }
            }

            Span at = assign.Span;
            NameExpr Name(string n) => new() { Name = n, Span = at };
            var block = new IfStmt { Condition = new BoolExpr { Value = true, Span = at }, Span = at };
            var counts = new Dictionary<Expr, string>();
            for (int j = 0; j < arrays.Count; j++)
            {
                // (# is in no name a program can write)
                string count = $"count#{at.Start}#{j}";
                counts[arrays[j]] = count;
                var decl = new VarDecl { Type = new TypeRef { Name = "u32", Span = at }, Name = count, NameSpan = at, Span = at };
                decl.Values.Add(new MemberExpr { Target = arrays[j], Member = "len", MemberSpan = at, Span = at });
                block.Then.Add(decl);
            }
            var single = new List<Expr>();
            void AddSingles()
            {
                if (single.Count == 0) return;
                block.Then.Add(new AssignStmt { Target = target, Op = AssignOp.Add, Value = single[0], Values = single.Count > 1 ? new List<Expr>(single) : null, ValueIsWhole = single.Count == 1, Span = at });
                single.Clear();
            }
            foreach (Expr value in values)
            {
                if (!counts.TryGetValue(value, out string? count))
                {
                    single.Add(value);
                    continue;
                }
                AddSingles();
                if (BytesAppend(target, value))
                {
                    // its elements are their bytes: one copy, after making room once
                    block.Then.Add(new AppendArrayStmt { Target = target, Source = value, Count = Name(count), Span = at });
                    continue;
                }
                string k = $"each#{at.Start}#{count}";
                var loop = new WhileStmt
                {
                    Init = new VarDecl { Type = new TypeRef { Name = "u32", Span = at }, Name = k, NameSpan = at, Span = at },
                    Condition = new BinaryExpr { Op = BinaryOp.Less, Left = Name(k), Right = Name(count), Span = at },
                    Step = new AssignStmt { Target = Name(k), Op = AssignOp.Add, Value = new NumberExpr { Value = 1, Span = at }, Bare = true, Span = at },
                    Span = at,
                };
                ((VarDecl)loop.Init).Values.Add(new NumberExpr { Value = 0, Span = at });
                loop.Body.Add(new AssignStmt { Target = target, Op = AssignOp.Add, Value = new IndexExpr { Target = value, Index = Name(k), Span = at }, Span = at });
                block.Then.Add(loop);
            }
            AddSingles();
            foreach (Stmt hidden in block.Then.OfType<VarDecl>().Concat(block.Then.OfType<WhileStmt>().Select(w => (Stmt)w.Init!)))
                DeclareHidden((VarDecl)hidden, scope);
            return BindStatement(block, scope, statementAtClassLevel);
        }

        /// <summary>
        /// Whether list++ other; can copy other's elements as their bytes: numbers, pointers,
        /// method values and structs (which ++ copies byte for byte anyway), into an array that
        /// grows or an atmost one. Objects and text are added one at a time, each a copy of its own.
        /// </summary>
        static bool BytesAppend(Expr target, Expr source)
        {
            PhiType element = target.Type.Element;
            bool bytes = element.IsNumeric || element.IsWide || element.IsFloat || element.IsMethod || element.IsStruct && !element.IsObject;
            return bytes && source.Type.Element == element && !target.Type.TextTable
                   && (IsGrowingArray(target) || target.Type.Filled && !target.Type.Open);
        }

        /// <summary>
        /// A variable the binder writes while it binds (a name with # in it, which no program can
        /// write): declared, and given its place as AssignVariableLabels gives a written one, which
        /// ran before any body was bound.
        /// </summary>
        void DeclareHidden(VarDecl decl, Scope scope)
        {
            DeclareNames(scope, new Stmt[] { decl }, isParameter: false);
            if (decl.Symbol is not VariableSymbol v) return;
            if (scope.Method is MethodSymbol method)
            {
                v.Label = Templates.LabelLocal(method.Label, decl.Name);
                v.IsLocal = true;
                method.Locals.Add(v);
            }
            else v.Label = Templates.LabelVariable(scope.Class.Name, decl.Name);
        }

        /// <summary>list.len is n; keeps the first n elements (it can only shrink).</summary>
        Stmt BindSetLength(AssignStmt assign, Expr array, Scope scope)
        {
            BindExpr(assign.Value, scope);
            if (assign.Value.Type.IsError) return assign;
            if (assign.Op is not (AssignOp.Set or AssignOp.Subtract))
            {
                Error(assign.Span, $"'{Describe(assign.Target)}' can only be made smaller, with is or --; add elements with {Describe(array)}++ value;");
                return assign;
            }

            Expr value = Convert(assign.Value, PhiType.Int, "the new length");
            if (assign.Op == AssignOp.Subtract)
                value = new BinaryExpr { Op = BinaryOp.Subtract, Left = assign.Target, Right = value, Span = assign.Span, Type = PhiType.Int };
            return new SetLengthStmt { Array = array, Value = value, Span = assign.Span };
        }

        /// <summary>s is a b c; or s++ a b; with s a str: each value written in as text, one after another.</summary>
        Stmt BindStringBuild(AssignStmt assign, Scope scope)
        {
            Expr target = assign.Target;
            bool append = assign.Op == AssignOp.Add;
            List<Expr> parts = assign.Values ?? new List<Expr> { assign.Value };
            for (int i = 0; i < parts.Count; i++)
            {
                BindExpr(parts[i], scope);
                parts[i] = ErrorMessage(parts[i], scope);
                KeepTextPointer(parts[i]);
            }

            if (target.Type.IsError) return assign;
            if (!target.Type.IsString || target.Type.IsArray || !IsAssignable(target))
            {
                Error(parts.Count > 1 ? parts[1].Span : assign.Span,
                      $"'{Describe(target)}' ({target.Type}) takes one value; only a str can be built from several");
                return assign;
            }
            if (assign.Bare)
            {
                Error(assign.Span, $"'{Describe(target)}' is a str: write what to add to its end, like {Describe(target)}++ ' more';");
                return assign;
            }

            if (!append && parts.Count == 1 && parts[0] is StringExpr literal) CheckLiteralFits(literal, target);

            var build = new StringBuildStmt { Target = target, Append = append, Span = assign.Span };
            for (int i = 0; i < parts.Count; i++)
            {
                Expr part = parts[i];
                if (part.Type.IsError) continue;
                if (part.Type.IsArray && part.Type.Element == PhiType.U8 && part is NameExpr or MemberExpr)
                    Error(part.Span, $"can't write a u8 array into a str; for the text in it (up to a zero byte), write addr {Describe(part)}");
                else if (!part.Type.IsNumeric && !part.Type.IsWide && !part.Type.IsFloat && !part.Type.IsString)
                    Error(part.Span, $"can't write {A(part.Type)} into a str; write one element or field at a time");

                build.Parts.Add(part);
            }
            ReadAsItWas(build);
            return build;
        }

        /// <summary>
        /// A str's values are read as they were before the statement: s++ s; doubles s, and
        /// s is 'x' s; puts an x in front. Values are written into the str one after another, so
        /// one that reads the str after the first has been written would read the new text. When
        /// a value names the str (or what it's in, or part of it), all of them are built into a
        /// text of their own first, as ('x' s) is, and that is stored. When only indexes that
        /// aren't numbers could make it the str (texts:i++ texts:j), that's decided as it runs.
        ///
        /// The first value is read before anything is written, so it only counts when it's
        /// added straight to the str's end (s++ s; reads s while it grows). A method called for
        /// a later value counts as naming the str when it could read it.
        ///
        /// Two names can be one str as well (a caller's own given to two parameters, a field of one
        /// object through two refs): that's decided as it runs too, by where their texts are.
        /// </summary>
        void ReadAsItWas(StringBuildStmt build)
        {
            if (Steps(build.Target) is not { } target) return;
            bool aside = false;
            var when = new List<Expr>();

            // a method called for a later value can read the str too, by a class variable, the caller's
            // own name for it or another way to its object, unless it's this method's own str
            bool reachable = Within(build.Target) is not { IsLocal: true, Type.Kind: TypeKind.Str };

            for (int i = 0; i < build.Parts.Count; i++)
            {
                Expr part = build.Parts[i];
                if (i == 0 && !(build.Append && Steps(part) != null)) continue;
                if (reachable && HasWrittenCall(part)) aside = true;
                foreach (Expr place in Places(part))
                {
                    List<object> steps = Steps(place)!;
                    Same same = SameStart(steps, target);
                    if (same == Same.No)
                    {
                        // (one that's only read on some runs, after an and or an or, can't be asked for ahead)
                        if (TextIn(place) is not Expr text || !CouldBeOne(text, build.Target)) continue;
                        if (HasWrittenCall(text) || HasWrittenCall(build.Target) || HasEither(part)) aside = true;
                        else when.Add(text);
                        continue;
                    }
                    if (same == Same.Maybe && steps.Count == target.Count && !HasWrittenCall(place) && !HasWrittenCall(build.Target)) when.Add(place);
                    else aside = true;
                }
            }

            if (aside)
            {
                var text = new TextExpr { Span = build.Span, Type = PhiType.Str };
                text.Parts.AddRange(build.Parts);
                build.Parts.Clear();
                build.Parts.Add(text);
            }
            else build.AsideWhen.AddRange(when);
        }

        /// <summary>The str that a place is or is in: b, for b:0 and b.len. Null when it's in none.</summary>
        static Expr? TextIn(Expr e)
        {
            while (true)
                switch (e)
                {
                    case { Type.IsString: true }:
                        return e;
                    case NameExpr { Symbol: LengthSymbol { Text: Expr text } }:
                        return text;
                    case NameExpr { Symbol: LengthSymbol { Str: VariableSymbol str } }:
                        return new NameExpr { Name = str.Name, Symbol = str, Type = str.Type, Span = e.Span };
                    case IndexExpr index:
                        e = index.Target;
                        break;
                    case MemberExpr { Call: null } member:
                        e = member.Target;
                        break;
                    default:
                        return null;
                }
        }

        static bool HasEither(Expr e) => SyntaxWalker.Nodes(e).Any(n => n is BinaryExpr { Op: BinaryOp.And or BinaryOp.Or });

        /// <summary>
        /// The variable whose own storage a place is in. Null for one reached through an object, a
        /// pointer or a parameter that's the caller's own, which others can reach as well.
        /// </summary>
        static VariableSymbol? Within(Expr e)
        {
            while (true)
                switch (e)
                {
                    case NameExpr { Symbol: VariableSymbol v }:
                        return v.TextRef || v.IsParameter && (v.Type.IsArray || v.Type.IsStruct) ? null : v;
                    case NameExpr { Symbol: FieldPathSymbol f }:
                        return f.Root.IsParameter ? null : f.Root;
                    case IndexExpr index when index.Target.Type.IsArray:
                        e = index.Target;
                        break;
                    case MemberExpr { Call: null } member when member.Target.Type.IsStruct:
                        e = member.Target;
                        break;
                    default:
                        return null;
                }
        }

        /// <summary>A field's own name, for a place that is one: name, for p.name and list:i.name.</summary>
        static string? FieldName(Expr e) => e switch
        {
            MemberExpr { Call: null } member => member.Member,
            NameExpr { Symbol: FieldPathSymbol or SelfFieldSymbol or PathSymbol } name => name.Name[(name.Name.LastIndexOf('.') + 1)..],
            _ => null,
        };

        /// <summary>
        /// Whether two strs (or arrays of them) that aren't written the same way could be one all the
        /// same: a caller's own (str into;) is any but this method's own, a field is that field of
        /// another object, which can be the same object, and an element is one of the same array.
        /// </summary>
        static bool CouldBeOne(Expr a, Expr b)
        {
            VariableSymbol? x = Within(a), y = Within(b);
            // (one variable by two names: list, and Class.list)
            if (x != null && y != null) return x == y && !Equals(Steps(a)?[0], Steps(b)?[0]);

            static bool Lent(Expr e) => e is NameExpr { Symbol: VariableSymbol { IsParameter: true } };
            if (Lent(a) && x == null || Lent(b) && y == null) return x is not { IsLocal: true } && y is not { IsLocal: true };

            if (a is IndexExpr i && b is IndexExpr j)
                return !(ConstantFolder.Evaluate(i.Index) is long p && ConstantFolder.Evaluate(j.Index) is long q && p != q) && CouldBeOne(i.Target, j.Target);
            return FieldName(a) is string field && field == FieldName(b);
        }

        /// <summary>The variable a place starts from: nodes for nodes:i.left.name.</summary>
        static VariableSymbol? RootVariable(Expr e)
        {
            while (e is IndexExpr or MemberExpr) e = e is IndexExpr index ? index.Target : ((MemberExpr)e).Target;
            return e is NameExpr name
                ? name.Symbol switch { VariableSymbol v => v, FieldPathSymbol f => f.Root, PathSymbol path => path.Root, _ => null }
                : null;
        }

        /// <summary>
        /// One of a method's parameters taking from another: [Hang: Node under; Node from;] with
        /// under.left takes from.left; is parameter 0 at .left taking parameter 1 at .left. The
        /// steps are those after the parameter's name; an index that isn't a number is a step
        /// that matches nothing, since only what's certain is refused.
        /// </summary>
        sealed record LentTake(int Into, List<object> IntoSteps, int From, List<object> FromSteps, TakesStmt Takes, MethodSymbol In, int Line);

        /// <summary>
        /// call Hang: x.left.left x; lends an object and something inside it to a method that
        /// has one take from the other: x.left would end up inside itself, owned by nothing and
        /// never freed. Inside Hang nothing says the two are related, so it's found here, at
        /// the call, where the two values are written: an error when what's taken certainly
        /// holds what takes it. A method that passes its parameters on to one that does this
        /// does it too. (Not found: a method in a compiled library, whose code isn't here, and
        /// values whose indexes aren't numbers.)
        /// </summary>
        void CheckLentTwice()
        {
            var methods = classScopes.Keys.SelectMany(c => c.Methods.Where(m => m.Symbol != null).Select(m => (c.File, Method: m))).ToList();
            var takes = new Dictionary<MethodSymbol, List<LentTake>>();

            static List<object> Certain(IEnumerable<object> steps) =>
                steps.Select(step => step is Expr e && ConstantFolder.Evaluate(e) == null ? new object() : step).ToList();
            static (MethodSymbol? Method, List<Expr> Arguments) CallOf(Node n) => n switch
            {
                CallStmt { Resolved: MethodSymbol m } c => (m, c.Arguments),
                CallExpr { Resolved: MethodSymbol m } c => (m, c.Arguments),
                _ => (null, new List<Expr>()),
            };
            // a place that starts at one of the method's parameters: which, and the steps after it
            static (int Parameter, List<object> Steps)? From(MethodSymbol m, Expr place)
            {
                if (RootVariable(place) is not { IsParameter: true } root || Steps(place) is not { } steps) return null;
                int at = m.Parameters.IndexOf(root);
                return at < 0 ? null : (at, Certain(steps.Skip(1)));
            }

            foreach (var (declared, m) in methods)
            {
                var found = new List<LentTake>();
                foreach (TakesStmt t in m.Body.SelectMany(SyntaxWalker.Nodes).OfType<TakesStmt>())
                    if (From(m.Symbol!, t.Target) is var (into, intoSteps) && From(m.Symbol!, t.Source) is var (from, fromSteps) && into != from)
                        found.Add(new LentTake(into, intoSteps, from, fromSteps, t, m.Symbol!, declared.GetLocation(t.Span.Start).Line));
                takes[m.Symbol!] = found;
            }

            // a method that passes two of its parameters on, to one that takes between them
            for (int round = 0, added = 1; added > 0 && round < 8; round++)
            {
                added = 0;
                foreach (var (_, m) in methods)
                    foreach (Node n in m.Body.SelectMany(SyntaxWalker.Nodes))
                    {
                        (MethodSymbol? callee, List<Expr> arguments) = CallOf(n);
                        if (callee == null || callee == m.Symbol || !takes.TryGetValue(callee, out var inside)) continue;
                        foreach (LentTake t in inside.ToList())
                        {
                            if (t.Into >= arguments.Count || t.From >= arguments.Count) continue;
                            if (From(m.Symbol!, arguments[t.Into]) is not var (into, intoSteps) || From(m.Symbol!, arguments[t.From]) is not var (from, fromSteps) || into == from) continue;
                            intoSteps.AddRange(t.IntoSteps);
                            fromSteps.AddRange(t.FromSteps);
                            if (intoSteps.Count > 12 || takes[m.Symbol!].Any(o => o.Takes == t.Takes && o.Into == into && o.From == from)) continue;
                            takes[m.Symbol!].Add(new LentTake(into, intoSteps, from, fromSteps, t.Takes, t.In, t.Line));
                            added++;
                        }
                    }
            }

            var bodies = methods.Select(m => (m.File, m.Method.Body)).Concat(classScopes.Keys.Select(c => (c.File, c.Body)));
            foreach (var (source, body) in bodies)
            {
                file = source;
                foreach (Node n in body.SelectMany(SyntaxWalker.Nodes))
                {
                    (MethodSymbol? callee, List<Expr> arguments) = CallOf(n);
                    if (callee == null || !takes.TryGetValue(callee, out var inside)) continue;
                    foreach (LentTake t in inside)
                    {
                        if (t.Into >= arguments.Count || t.From >= arguments.Count) continue;
                        if (Steps(arguments[t.Into]) is not { } into || Steps(arguments[t.From]) is not { } from) continue;
                        int lent = from.Count;
                        into.AddRange(t.IntoSteps);
                        from.AddRange(t.FromSteps);
                        if (into.Count <= from.Count || SameStart(into, from) != Same.Yes) continue;
                        string taken = PlaceText(arguments[t.From]) + StepsText(t.FromSteps);
                        string taker = PlaceText(arguments[t.Into]) + StepsText(t.IntoSteps);
                        Error(arguments[t.Into].Span,
                              $"'{taker}' is inside '{taken}', and {t.In.Decl.Name} has it take that (line {t.Line}): it would own itself");
                        break;
                    }
                }
            }
        }

        /// <summary>Steps as they'd be written after a name: .left:0.name.</summary>
        static string StepsText(IEnumerable<object> steps) =>
            string.Concat(steps.Select(step => step switch
            {
                string name => "." + name,
                Expr e when ConstantFolder.Evaluate(e) is long n => ":" + n,
                _ => ":?",
            }));

        /// <summary>The variables, fields and elements a value names, each whole: list:i.name, and i, but not list or list:i.</summary>
        static IEnumerable<Expr> Places(Expr e)
        {
            var nodes = SyntaxWalker.Nodes(e).OfType<Expr>().ToList();
            var within = new HashSet<Expr>();
            foreach (Expr n in nodes)
            {
                if (n is IndexExpr index) within.Add(index.Target);
                else if (n is MemberExpr member) within.Add(member.Target);
            }
            return nodes.Where(n => !within.Contains(n) && Steps(n) != null);
        }

        /// <summary>
        /// True for a place that holds an object PHI owns: a new variable, or a new field
        /// (every object field is one). Those can be allocated, handed over and freed.
        /// </summary>
        internal static bool IsOwnedPlace(Expr e) => e.Type.IsObject && e switch
        {
            NameExpr { Symbol: VariableSymbol v } => v.Ownership == Ownership.Owned,
            NameExpr { Symbol: FieldPathSymbol or SelfFieldSymbol or PathSymbol } => true,
            MemberExpr { Call: null } => true,
            IndexExpr { Target.Type.IsObjectArray: true } => true,
            _ => false,
        };

        /// <summary>dest takes source;  both must be places that own their object.</summary>
        void BindTakes(TakesStmt takes, Scope scope)
        {
            BindExpr(takes.Target, scope);
            BindExpr(takes.Source, scope);
            if (takes.Target.Type.IsError || takes.Source.Type.IsError) return;

            foreach (Expr side in new[] { takes.Target, takes.Source })
            {
                if (IsOwnedPlace(side)) continue;
                string why = side switch
                {
                    NameExpr { Symbol: VariableSymbol { Ownership: Ownership.Borrowed } } => "a parameter, which borrows its object",
                    NameExpr { Symbol: VariableSymbol { Ownership: Ownership.At } } => "a view of memory at an address",
                    _ when side.Type.IsStruct => $"{A(side.Type)} stored in place, not a new object",
                    _ when side.Type.IsObject => $"not a variable or field that owns its object",
                    _ => $"{A(side.Type)}, not an object",
                };
                Error(side.Span, $"takes works between new variables and new fields; '{Describe(side)}' is {why}");
                return;
            }

            if (takes.Target.Type.Struct != takes.Source.Type.Struct
                && !(takes.Target.Type.Struct!.IsInterface && takes.Source.Type.Struct!.Interfaces.Contains(takes.Target.Type.Struct)))
            {
                Error(takes.Source.Span, $"'{Describe(takes.Target)}' holds {A(takes.Target.Type)}, but '{Describe(takes.Source)}' is {A(takes.Source.Type)}");
                return;
            }

            // a.next takes a would make a own itself; nodes:a.left takes nodes:b would when a is b,
            // which is found when it runs
            if (Steps(takes.Target) is { } into && Steps(takes.Source) is { } from && into.Count > from.Count)
            {
                Same same = SameStart(into, from);
                if (same == Same.Yes)
                {
                    Error(takes.Span, $"'{PlaceText(takes.Target)}' is inside '{PlaceText(takes.Source)}', so it can't take it (it would own itself)");
                    return;
                }
                if (same == Same.Maybe && !HasCall(takes.Target) && !HasCall(takes.Source))
                {
                    Expr part = takes.Target;
                    while (Steps(part)!.Count > from.Count)
                        part = part is IndexExpr index ? index.Target : ((MemberExpr)part).Target;
                    takes.Inside = part;
                }
            }

            takes.Struct = takes.Target.Type.Struct;
            HeapMethod("Heap.Free", takes.Span, scope, "takes");
        }

        static string OpText(AssignOp op) => op switch
        {
            AssignOp.Add => "++",
            AssignOp.Subtract => "--",
            AssignOp.Multiply => "**",
            AssignOp.Divide => "//",
            AssignOp.Modulo => "%%",
            _ => "^^",
        };

        /// <summary>"an int", "a u8", "an Account": a type with the article that reads right before it.</summary>
        static string A(object of) => PhiType.An(of);

        /// <summary>Whether two places are one: no, yes, or only known when it runs (their indexes aren't numbers).</summary>
        internal enum Same { No, Maybe, Yes }

        /// <summary>
        /// A place as the names and indexes that lead to it, in order: tree.kids:i.value is
        /// tree, kids, the index i, value. Null for what isn't a variable, field or element.
        /// </summary>
        static List<object>? Steps(Expr e)
        {
            var steps = new List<object>();
            return AddSteps(e, steps) ? steps : null;
        }

        static bool AddSteps(Expr e, List<object> steps)
        {
            switch (e)
            {
                case NameExpr { Call: null } name:
                    steps.AddRange(name.Name.Split('.'));
                    return true;
                case IndexExpr index when AddSteps(index.Target, steps):
                    steps.Add(index.Index);
                    return true;
                case MemberExpr { Call: null } member when AddSteps(member.Target, steps):
                    steps.Add(member.Member);
                    return true;
                case MemberExpr { OfRef: true } live:           // (r.Live, which nobody wrote: it's r)
                    return AddSteps(live.Target, steps);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether two places start the same way, as far as the shorter one goes: the same names,
        /// and indexes that are the same number (yes), different numbers (no), written the same
        /// way (yes), or anything else (maybe). A place that starts as another does is inside it.
        /// </summary>
        static Same SameStart(List<object> a, List<object> b)
        {
            Same all = Same.Yes;
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                switch (a[i], b[i])
                {
                    case (string x, string y) when x == y:
                        break;
                    case (Expr x, Expr y):
                        if (ConstantFolder.Evaluate(x) is long p && ConstantFolder.Evaluate(y) is long q)
                        {
                            if (p != q) return Same.No;
                        }
                        else if (!SameValue(x, y)) all = Same.Maybe;
                        break;
                    default:
                        return Same.No;
                }
            }
            return all;
        }

        /// <summary>Whether two places are the same variable, field or element.</summary>
        static Same SamePlace(Expr a, Expr b) =>
            Steps(a) is { } x && Steps(b) is { } y && x.Count == y.Count ? SameStart(x, y) : Same.No;

        /// <summary>Two values written the same way, of variables, numbers and arithmetic: the same value, within one statement.</summary>
        static bool SameValue(Expr a, Expr b) => (a, b) switch
        {
            (NameExpr { Call: null } x, NameExpr { Call: null } y) => x.Name == y.Name,
            (NumberExpr x, NumberExpr y) => x.Value == y.Value,
            (IndexExpr x, IndexExpr y) => SameValue(x.Target, y.Target) && SameValue(x.Index, y.Index),
            (MemberExpr { Call: null } x, MemberExpr { Call: null } y) => x.Member == y.Member && SameValue(x.Target, y.Target),
            (UnaryExpr x, UnaryExpr y) => x.Op == y.Op && SameValue(x.Operand, y.Operand),
            (BinaryExpr x, BinaryExpr y) => x.Op == y.Op && SameValue(x.Left, y.Left) && SameValue(x.Right, y.Right),
            _ => false,
        };

        /// <summary>A place as it's written, indexes and all: list:i.kids:0.name.</summary>
        string PlaceText(Expr e)
        {
            switch (e)
            {
                case IndexExpr index:
                    string text = SourceText(index.Index).Trim();
                    if (index.Index is not (NameExpr or NumberExpr) && !text.StartsWith('(')) text = "(" + text;
                    if (text.Count(c => c == '(') > text.Count(c => c == ')')) text += ")";
                    return PlaceText(index.Target) + ":" + text;
                case MemberExpr { OfRef: true } live:
                    return PlaceText(live.Target);
                case MemberExpr member:
                    return PlaceText(member.Target) + "." + member.Member;
                default:
                    return Describe(e);
            }
        }

        static bool HasCall(Expr e) => SyntaxWalker.Nodes(e).Any(n => n is CallExpr or NewExpr or NameExpr { Call: not null } or MemberExpr { Call: not null });

        /// <summary>
        /// The same for what's been bound, without the binder's own calls: the (r.Live) on the way
        /// through a ref (walk.inner.held) asks where an object is, and can be asked again.
        /// </summary>
        static bool HasWrittenCall(Expr e) =>
            SyntaxWalker.Nodes(e).Any(n => n is CallExpr or NewExpr or NameExpr { Call: not null } or MemberExpr { Call: not null, OfRef: false });

        static string Describe(Expr e) => e switch
        {
            NameExpr n => n.Name,
            IndexExpr i => Describe(i.Target),
            MemberExpr { Member: RowCells } row => "a row of " + Describe(row.Target),
            MemberExpr { OfRef: true } m => Describe(m.Target),   // (r.Live, which nobody wrote: it's r)
            MemberExpr m => Describe(m.Target) + "." + m.Member,
            _ => "value",
        };

        int loopDepth;

        void BindReturn(ReturnStmt ret, Scope scope)
        {
            if (ret.Value != null)
            {
                allowObjectTemp = true;
                BindExpr(ret.Value, scope);
                allowObjectTemp = false;
            }

            MethodSymbol? method = scope.Method;
            if (method == null)
            {
                Error(ret.Span, "return can only be used inside a method");
                return;
            }

            string name = method.Decl.Name;
            if (!method.Decl.HasResult)
            {
                if (ret.Value != null)
                    Error(ret.Value.Span, $"{name} doesn't return a value (it ends with [end]), so return can't take one");
                return;
            }

            if (ret.Value == null)
            {
                Error(ret.Span, $"{name} returns a value (it ends with [end: value]), so return needs one: return value;");
                return;
            }

            PhiType result = ReturnTypeOf(method);
            if (ret.Value.Type.IsError || result.IsError) return;
            method.ReturnValues.Add(ret.Value);
            ret.Value = FitResult(method, ret.Value);
        }

        /// <summary>A value going back from a method (a return, or an [end: value] whose header says what it returns).</summary>
        Expr FitResult(MethodSymbol method, Expr value)
        {
            PhiType result = method.ReturnType;
            string name = method.Decl.Name;
            string from = method.Decl.DeclaredResult != null ? "its header says so" : "from its [end: value]";

            if (result.IsObject || value.Type.IsObject || value.Type.IsStruct)
            {
                if (!RefFits(value.Type.Struct, result.Struct) || !(value.Type.IsObject || value.Type.IsStruct))
                    Error(value.Span, $"{name} returns {A(result)} ({from}), but this is {A(value.Type)}");
                return value;
            }

            // a one-character string like '/' is a number here, as anywhere a number goes
            if (!result.IsString && value is StringExpr { Character: not null } && !(result.IsTextPointer && method.Decl.DeclaredResult != null))
                return Convert(value, PhiType.Int, "the returned value");
            // a string literal lives as long as the program, so its address can be handed back
            if (result.IsTextPointer && value is StringExpr)
                return Convert(value, result, "the returned value");
            if (result.IsString != value.Type.IsString)
            {
                Error(value.Span, $"{name} returns a {(result.IsString ? "str" : result.IsPointer ? result.ToString() : "number")} ({from}), but this is {A(value.Type)}");
                return value;
            }
            if (result.IsString) return value;
            // an 8- or 16-bit answer from [end: value], and a return of something wider: the header says which
            if (SmallWhole(result) && method.Decl.DeclaredResult == null && WholeNumber(value.Type) && WholeBits(value.Type) > WholeBits(result)
                && Known(value) is null && ValueRange(value) is var (low, high) && (low < WholeRange(result).low || high > WholeRange(result).high))
            {
                Error(value.Span, $"{name} gives back {A(result)} ({from}), and this is {A(value.Type)}, which may not fit: " +
                                  $"write `as {result}` for its low {WholeBits(result)} bits, or say what {name} gives back in its header ([{name}: ... : {value.Type}])");
                return value;
            }
            // (a bln is true or false, whatever number it's worked out from, and a chr one byte: one
            // that's written there and doesn't fit is an error, and any other is cut to it)
            if (result == PhiType.Bool || result.IsChar && Known(value) != null) return ConvertChecked(value, result, "the returned value");
            if (result.IsChar && WholeNumber(value.Type) && ValueRange(value) is var (least, most) && (least < 0 || most > 255))
                return new CastExpr { Operand = value, TargetType = new TypeRef { Name = "chr", Span = value.Span }, Span = value.Span, Type = result };
            if (result.IsEnum) return Convert(value, result, "the returned value");
            // (a whole number given back is held to the same rule as any other value going in: an
            // i64 or u64 too, so -1 never comes out of a u64 method as 18446744073709551615)
            return result == PhiType.Int || result == PhiType.U32 || result.IsWide && WholeNumber(result) || SmallWhole(result)
                ? ConvertChecked(value, result, "the returned value")
                : Convert(value, result.IsPointer || result.IsFloat || result.IsWide || result.IsVec ? result : PhiType.Int, "the returned value");
        }

        void BindCall(CallStmt call, Scope scope)
        {
            if (call.ResultTarget != null) BindExpr(call.ResultTarget, scope);
            NoteRefSet(call.ResultTarget);
            object? callee = BindCallee(call.Callee, call.CalleeSpan, call.Arguments, call.Span, scope, call.CalleeTarget);
            call.Resolved = callee;
            if (callee is OutsideFunctionDecl { StructResult: PhiType gives } f)
            {
                // a struct C gives back by value is written into the variable named: where it's
                // to go is passed first, or what comes back in a register is stored there
                Expr? target = call.ResultTarget;
                if (target == null || target.Type.IsError || !(target.Type.IsStruct || target.Type.IsObject) || target.Type.Struct != gives.Struct || !IsAssignable(target))
                {
                    if (target?.Type.IsError != true)
                        Error(target?.Span ?? call.CalleeSpan, $"{call.Callee} gives {A(gives)} by value, which goes into {A(gives)} variable, parameter, field or element: call place is {call.Callee}: ...;" +
                                                               (target != null && !target.Type.IsError ? $" (this is {A(target.Type)})" : ""));
                    call.ResultTarget = null;
                    return;
                }
                if (f.ResultAddressFirst)
                {
                    call.Arguments.Insert(0, AddressOf(target, scope));
                    call.ResultTarget = null;
                }
                else call.ResultTarget = PieceOf(target, 0, f.ResultType!, scope);
            }
            CheckCallResult(call, callee);
        }

        /// <summary>call target is Name: ...; whether what the callee returns can go to the target.</summary>
        /// <summary>The type of what a call answers, for the callees that answer a number.</summary>
        PhiType? CallAnswerType(CallStmt call) => call.Resolved switch
        {
            MethodSymbol m when m.Decl.HasResult => ReturnTypeOf(m),
            PointerCall pc => pc.Signature.Result,
            BuiltinFunction b when b.Returns => b.ResultType,
            RawBlockDecl => PhiType.Int,
            SysCallDecl sys => sys.ResultType ?? PhiType.Int,
            OutsideFunctionDecl f => f.ResultType ?? PhiType.Int,
            _ => null,
        };

        /// <summary>
        /// An answer that isn't what the target holds as it is: a whole number for one that doesn't
        /// hold every value of its type, or a number of another kind (into a float or a bln, into
        /// text, or a float into a whole number, which `as` has to say).
        /// </summary>
        static bool Converts(Expr target, PhiType result)
        {
            if (target.Type.IsError || target.Type == result) return false;
            bool number = WholeNumber(result) || result.IsFloat || result == PhiType.Bool;
            if (target.Type.IsString && !target.Type.IsArray || target.Type == PhiType.Bool) return number;
            if (target.Type.IsFloat || result.IsFloat) return number && (WholeNumber(target.Type) || target.Type.IsFloat) && !(target.Type.IsFloat && result.IsFloat);
            if (!WholeNumber(target.Type) || !WholeNumber(result)) return false;
            var (low, high) = WholeRange(result);
            var (tl, th) = WholeRange(target.Type);
            return low < tl || high > th;
        }

        /// <summary>
        /// call x is Name: args; where the answer isn't what x holds as it is (see Converts): it goes in as
        /// x is (Name: args); would (refused when building if x is narrower, checked as it runs if only the
        /// sign could change it). A method's, a method value's or a built-in's call becomes that
        /// assignment, and a sys call's or C's into a str, a float or a bln; another's (an asm block's, or
        /// theirs into a whole number) only has the narrower one refused.
        /// </summary>
        Stmt? AnswerConverted(CallStmt call)
        {
            if (call.ResultTarget is not Expr target || CallAnswerType(call) is not PhiType result || !Converts(target, result)) return null;
            var value = new CallExpr { Callee = call.Callee, CalleeSpan = call.CalleeSpan, CalleeTarget = call.CalleeTarget, Resolved = call.Resolved, Type = result, Span = call.Span };
            value.Arguments.AddRange(call.Arguments);
            // (a str takes any number: storing it writes it out)
            Expr converted = target.Type.IsString ? value : ConvertChecked(value, target.Type, $"'{Describe(target)}'");
            // (a sys call's or C function's too where it's another kind of number)
            bool another = target.Type.IsString || target.Type.IsFloat || target.Type == PhiType.Bool;
            if (!(call.Resolved is MethodSymbol or PointerCall or BuiltinFunction || another && call.Resolved is SysCallDecl or OutsideFunctionDecl) || result.IsObject) return null;
            return new AssignStmt { Target = target, Op = AssignOp.Set, Value = converted, Span = call.Span };
        }

        void CheckCallResult(CallStmt call, object? callee)
        {
            if (call.ResultTarget == null) return;
            switch (callee)
            {
                case PointerCall pc:
                    if (pc.Signature.Result.Kind == TypeKind.Void)
                        Error(call.CalleeSpan, $"{call.Callee} is {A(pc.Target.Type)}, which doesn't return a value");
                    else
                        CheckResultTarget(call, pc.Signature.Result);
                    break;

                case MethodSymbol method:
                    if (!method.Decl.HasResult)
                        Error(call.CalleeSpan, $"{method.Name} doesn't return a value (it would need [end: value])");
                    else
                        CheckResultTarget(call, ReturnTypeOf(method));
                    break;

                case BuiltinFunction builtin:
                    if (!builtin.Returns) Error(call.CalleeSpan, $"{builtin.Name} doesn't return a value");
                    else CheckResultTarget(call, builtin.ResultType);
                    break;

                case RawBlockDecl:
                    CheckResultTarget(call, PhiType.Int); // eax
                    break;

                case SysCallDecl sys:
                    CheckResultTarget(call, sys.ResultType ?? PhiType.Int);
                    break;

                case OutsideFunctionDecl f:
                    CheckResultTarget(call, f.ResultType ?? PhiType.Int);
                    break;
            }
        }

        /// <summary>(Name: args) used as a value.</summary>
        void BindCallExpr(CallExpr call, Scope scope)
        {
            if (call.CalleeTarget == null && Lookup(call.Callee, scope) is VariableSymbol { Type.IsMethod: false } or FieldPathSymbol { Type.IsMethod: false, Type.IsStruct: false }
                or SelfFieldSymbol { Type.IsMethod: false, Type.IsStruct: false } or PathSymbol { Type.IsMethod: false, Type.IsStruct: false })
            {
                Error(call.CalleeSpan, $"'{call.Callee}' isn't a method; for an element, leave out the space after ':' ({call.Callee}:i)");
                call.Type = PhiType.Error;
                return;
            }

            object? callee = BindCallee(call.Callee, call.CalleeSpan, call.Arguments, call.Span, scope, call.CalleeTarget);
            call.Resolved = callee;
            call.Type = PhiType.Error;

            switch (callee)
            {
                case PointerCall pc:
                    if (pc.Signature.Result.Kind == TypeKind.Void)
                        Error(call.CalleeSpan, $"{call.Callee} is {A(pc.Target.Type)}, which doesn't return a value, so it can't be used as one");
                    else
                        call.Type = pc.Signature.Result;
                    break;

                case MethodSymbol method:
                    if (!method.Decl.HasResult)
                        Error(call.CalleeSpan, $"{method.Name} doesn't return a value (it ends with [end]), so it can't be used as one");
                    else
                        call.Type = ReturnTypeOf(method);
                    break;

                case BuiltinFunction builtin:
                    if (!builtin.Returns) Error(call.CalleeSpan, $"{builtin.Name} doesn't return a value, so it can't be used as one");
                    else call.Type = builtin.ResultType;
                    break;

                case RawBlockDecl:
                    call.Type = PhiType.Int; // eax
                    break;

                case VecMethod vm:
                    call.Type = vm.Result;
                    break;

                case SysCallDecl sys:
                    call.Type = sys.ResultType ?? PhiType.Int;
                    break;

                case OutsideFunctionDecl f:
                    call.Type = f.ResultType ?? PhiType.Int;
                    if (f.StructResult is PhiType whole)
                        Error(call.CalleeSpan, $"{call.Callee} gives {A(whole)} by value, which goes into a variable first: call place is {call.Callee}: ...;");
                    break;
            }
        }

        /// <summary>
        /// shape.Area: a call through an interface, to the method of whichever struct the shape
        /// holds. It's called like a method value: the address comes from the object's type table.
        /// </summary>
        PointerCall? BindInterfaceCall(StructSymbol iface, Expr receiver, string method, string calleeName, Span calleeSpan,
                                       List<Expr> arguments, Span span, Scope scope)
        {
            int i = iface.Decl.Methods.FindIndex(m => m.Name == method);
            if (i < 0)
            {
                Error(calleeSpan, $"interface {iface.Name} has no method {method}");
                return null;
            }
            if (receiver.Type.IsArray || !(receiver.Type.IsObject || receiver.Type.IsPointer))
            {
                Error(receiver.Span, $"call {method} on one {iface.Name}, not on {A(receiver.Type)}");
                return null;
            }
            if (receiver is not (NameExpr or IndexExpr or MemberExpr))
            {
                Error(receiver.Span, $"call {iface.Name}'s methods on a variable, field or element");
                return null;
            }
            MethodSignature? signature = InterfaceSignature(iface, i, new Scope { Unit = scope.Unit });
            if (signature == null)
            {
                if (iface.Members.Count == 0) Error(calleeSpan, $"no struct has {iface.Name} yet (struct.Name has {iface.Name} {{ ... }}), so there's no {method} to call");
                return null;
            }

            var target = new InterfaceMethodExpr { Receiver = receiver, Interface = iface, Index = i, Span = calleeSpan, Type = PhiType.MethodOf(signature) };
            arguments.Insert(0, receiver);
            int given = arguments.Count - 1, wanted = signature.Parameters.Count - 1;
            if (given != wanted)
                Error(span, $"{iface.Name}.{method} takes {Plural(wanted, "argument")}, but was given {given}");
            for (int a = 1; a < Math.Min(arguments.Count, signature.Parameters.Count); a++)
            {
                string what = $"parameter '{iface.Decl.Methods[i].Parameters[a - 1].Name}' of {iface.Name}.{method}";
                if (signature.Into[a])
                {
                    if (!arguments[a].Type.IsError && (!arguments[a].Type.IsString || !IsAssignable(arguments[a])))
                        Error(arguments[a].Span, $"{what} is the caller's own str, which the method may write: give it a str variable, field or element");
                    SettleIn(arguments[a], arguments[a], scope);
                    continue;
                }
                arguments[a] = ConvertChecked(arguments[a], signature.Parameters[a], what);
                if (signature.Parameters[a].Open) SettleIn(arguments[a], arguments[a], scope);
                else SettlePlace(arguments[a], scope);
            }
            if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                Error(calleeSpan, "interfaces need 32-bit code (a Kernel or a Program)");
            else if (signature.Result.IsString || signature.Result.IsObject)
                HeapMethod("Heap.Alloc", span, scope, $"{A(signature.Result)} from {iface.Name}.{method}");
            return new PointerCall { Target = target, Signature = signature };
        }

        /// <summary>
        /// Resolves a call's method and checks its arguments; returns the MethodSymbol,
        /// BuiltinFunction or RawBlockDecl, or null after reporting an error.
        /// </summary>
        object? BindCallee(string calleeName, Span calleeSpan, List<Expr> arguments, Span span, Scope scope,
                           Expr? calleeTarget = null)
        {
            BoundUnit unit = units[scope.Unit];
            foreach (Expr arg in arguments) BindExpr(arg, scope);
            WarnSplitNegatives(arguments);

            // a struct's method, called on a struct: call c.Add: 3;  call shapes:i.Draw;
            MethodSymbol? structMethod = null;
            if (calleeTarget is MemberExpr member)
            {
                BindExpr(member.Target, scope);
                // call r.Method: ...;  r a ref: the method of the object it refers to
                if (IsRefCell(member.Target.Type) && !member.OfRef)
                    member.Target = ThroughRef(member.Target, scope);
                if (member.Target.Type.IsVec)
                    return BindVecCall(member.Target, member.Member, arguments, calleeSpan);
                if (FieldsOf(member.Target.Type) is { IsInterface: true } iface)
                    return BindInterfaceCall(iface, member.Target, member.Member, calleeName, calleeSpan, arguments, span, scope);
                if (FieldsOf(member.Target.Type) is StructSymbol fields && FindStructMethod(fields, member.Member, scope) is MethodSymbol found)
                {
                    structMethod = found;
                    arguments.Insert(0, SelfArgument(member.Target, scope));
                    calleeTarget = null;
                }
            }
            else if (calleeTarget == null && calleeName.LastIndexOf('.') is int dot and > 0
                     && Lookup(calleeName[..dot], scope) is VariableSymbol or FieldPathSymbol or SelfFieldSymbol or PathSymbol)
            {
                Expr receiver = new NameExpr { Name = calleeName[..dot], Span = calleeSpan };
                BindExpr(receiver, scope);
                // (walk.Bump, walk a ref, when nothing was cut before the binder: see RefPaths)
                if (IsRefCell(receiver.Type)) receiver = ThroughRef(receiver, scope);
                if (receiver.Type.IsVec)
                    return BindVecCall(receiver, calleeName[(dot + 1)..], arguments, calleeSpan);
                if (FieldsOf(receiver.Type) is { IsInterface: true } iface)
                    return BindInterfaceCall(iface, receiver, calleeName[(dot + 1)..], calleeName, calleeSpan, arguments, span, scope);
                if (FieldsOf(receiver.Type) is StructSymbol fields && FindStructMethod(fields, calleeName[(dot + 1)..], scope) is MethodSymbol found)
                {
                    structMethod = found;
                    arguments.Insert(0, SelfArgument(receiver, scope));
                }
            }

            // a method variable: call handler: x;  call handlers:i: x;
            Expr? pointer = structMethod != null ? null : calleeTarget;
            if (pointer == null && structMethod == null && Lookup(calleeName, scope) is VariableSymbol or FieldPathSymbol or SelfFieldSymbol or PathSymbol)
                pointer = new NameExpr { Name = calleeName, Span = calleeSpan };
            if (pointer != null)
            {
                // call F:x; (no space) reads as an element of F
                if (calleeTarget is IndexExpr { Target: NameExpr root } && Lookup(root.Name, scope) == null
                    && ResolveCallee(root.Name, scope) != null)
                {
                    Error(calleeSpan, $"put a space after the ':' that starts the arguments: {root.Name}: ...");
                    return null;
                }

                BindExpr(pointer, scope);
                if (pointer.Type.IsError) return null;
                if (!pointer.Type.IsMethod)
                {
                    Error(calleeSpan, $"'{calleeName}' is {A(pointer.Type)}, not a method");
                    return null;
                }

                MethodSignature signature = pointer.Type.Signature!;
                if (signature.Result.IsString || signature.Result.IsObject)
                    HeapMethod("Heap.Alloc", span, scope, $"{A(signature.Result)} from {calleeName}");
                if (arguments.Count != signature.Parameters.Count)
                    Error(span, $"{calleeName} is {A(pointer.Type)}, which takes {Plural(signature.Parameters.Count, "argument")}, but was given {arguments.Count}");
                for (int i = 0; i < Math.Min(arguments.Count, signature.Parameters.Count); i++)
                {
                    // str into: the caller's own text, which whatever method it is may write
                    if (signature.Into[i])
                    {
                        BindExpr(arguments[i], scope);
                        if (!arguments[i].Type.IsError && (!arguments[i].Type.IsString || !IsAssignable(arguments[i])))
                            Error(arguments[i].Span, $"argument {i + 1} of {calleeName} is a str into, which the method may write: give it a str variable, field or element");
                        SettleIn(arguments[i], arguments[i], scope);
                        continue;
                    }
                    arguments[i] = ConvertChecked(arguments[i], signature.Parameters[i], $"argument {i + 1} of {calleeName}");
                    if (signature.Parameters[i].Open) SettleIn(arguments[i], arguments[i], scope);
                    else SettlePlace(arguments[i], scope);
                }
                return new PointerCall { Target = pointer, Signature = signature };
            }

            // Hash.Of: x is the hash of whatever x is: the method of data.hash for its kind of
            // value, picked here, where the kind is known. It's what lets a struct that takes
            // types (a Map<Key Value>) hash a key without knowing what a Key is.
            bool hashed = false;
            if (structMethod == null && calleeName == "Hash.Of" && FindCallee("Hash.Of", scope) == null)
            {
                if (arguments.Count != 1)
                {
                    Error(calleeSpan, $"Hash.Of takes one value, and was given {arguments.Count}; for one text built from parts, put them in parentheses: (Hash.Of: (first second))");
                    return null;
                }
                PhiType kind = arguments[0].Type;
                if (kind.IsError) return null;
                // (a ref's is of which object it refers to: its own method, in lang/ref.phi)
                if (IsRefCell(kind) && FindCallee("Hash.OfNumber", scope) != null && FindStructMethod(kind.Struct!, "Hash", scope) is MethodSymbol ofRef)
                {
                    structMethod = ofRef;
                    arguments[0] = SelfArgument(arguments[0], scope);
                }
                string? method = kind.IsString || kind.IsTextPointer ? "Hash.OfText"
                    : kind.IsWide ? "Hash.OfWide"
                    : kind.IsNumeric && !kind.IsPointer && !kind.IsFloat || IsRefCell(kind) ? "Hash.OfNumber"
                    : null;
                if (method == null)
                {
                    Error(arguments[0].Span, $"Hash.Of has no hash for {A(kind)}: it takes a number, a chr, an enum, an i64 or u64, text, or a ref");
                    return null;
                }
                if (FindCallee(method, scope) == null)
                {
                    Error(calleeSpan, "Hash.Of is in data.hash; add use data.hash;");
                    return null;
                }
                if (structMethod == null) calleeName = method;
                hashed = true;
            }

            object? callee = structMethod ?? ResolveCallee(calleeName, scope);
            if (structMethod == null && callee is MethodSymbol { Decl.Owner.ForStruct: StructDecl forStruct } sibling)
            {
                // another method of the same struct, from inside one: on the same self
                if (scope.Class.ForStruct == forStruct && scope.Method is { Parameters.Count: > 0 } here)
                {
                    var self = new NameExpr { Name = "self", Span = calleeSpan, Symbol = here.Parameters[0], Type = here.Parameters[0].Type };
                    arguments.Insert(0, self);
                }
                else
                {
                    Error(calleeSpan, $"{sibling.Decl.Name} is a method of struct {forStruct.Name}; call it on one, like value.{sibling.Decl.Name}");
                    return null;
                }
            }
            switch (callee)
            {
                case MethodSymbol method:
                {
                    if (method.Unit != scope.Unit)
                    {
                        Error(calleeSpan, $"{method.Name} is in the {UnitName(method.Unit)} and can't be called from the {UnitName(scope.Unit)}");
                        return null;
                    }

                    if (method.IsInterruptHandler)
                    {
                        Error(calleeSpan, $"{method.Name} is an interrupt handler; install it with call OS.SetInterruptHandler: vector addr {method.Decl.Name};");
                        return null;
                    }

                    int count = method.Decl.Parameters.Count;
                    int hidden = method.Decl.Owner.ForStruct != null ? 1 : 0;     // self
                    if (arguments.Count > count)
                        Error(arguments[count].Span, $"{method.Name} takes {Plural(count - hidden, "argument")} but was given {arguments.Count - hidden}");

                    // (a built-in answered by its system's own PHI method, as OS.ThreadStart is on macOS,
                    // takes what the built-in takes, on every system: the method's defaults aren't the
                    // built-in's, and OS.ThreadStart: m 0 with no stack ran on none)
                    if (Builtins.Find(calleeName) is BuiltinFunction asBuiltin && asBuiltin.OnHost == method.Name
                        && arguments.Count != asBuiltin.Parameters.Length)
                    {
                        int want = asBuiltin.Parameters.Length;
                        string expected = want == 0 ? "no arguments" : $"{Plural(want, "argument")} ({string.Join(" ", asBuiltin.Parameters)})";
                        Error(calleeSpan, $"{asBuiltin.Name} takes {expected} but was given {arguments.Count}");
                    }
                    WarnArgumentLeftOut(method, arguments, calleeSpan);
                    for (int i = 0; i < Math.Min(count, Math.Min(method.Parameters.Count, arguments.Count)); i++)
                    {
                        arguments[i] = RefArgument(arguments[i], method.Parameters[i].Type, scope);
                        NoteRefGiven(arguments[i], method, i);
                        if (method.Name is "Heap.Count" or "Heap.Hand") arguments[i] = BlockOf(arguments[i]);
                        WarnStrLengthAsSize(arguments[i], method.Parameters[i].Name);
                        // (OS.AppendFile: on another system its own module does it, and how that
                        // module takes its numbers isn't something a program should have to answer to)
                        // (and a hash is of a number's bits, whatever its sign)
                        arguments[i] = Builtins.Find(calleeName) != null || hashed
                            ? Convert(arguments[i], method.Parameters[i].Type, $"parameter '{method.Parameters[i].Name}'")
                            : ConvertChecked(arguments[i], method.Parameters[i].Type, $"parameter '{method.Parameters[i].Name}' of {method.Decl.Name}");
                        // (an array is given as where it is and how many it has, and a str as its own slot)
                        if (method.Parameters[i].Type.Open || method.Parameters[i].TextRef) SettleIn(arguments[i], arguments[i], scope);
                        else if (i >= hidden) SettlePlace(arguments[i], scope);
                    }

                    return method;
                }

                case BuiltinFunction builtin:
                {
                    if (builtin.OnlyIn is UnitKind only && only != scope.Unit)
                    {
                        Error(calleeSpan, $"{builtin.Name} can only be used in the {UnitName(only)}");
                        return null;
                    }

                    if (builtin.FloatInstruction != null)
                    {
                        if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                        {
                            Error(calleeSpan, $"{builtin.Name} needs 32-bit code (a Kernel or a Program)");
                            return null;
                        }
                        if (arguments.Count != 1)
                        {
                            Error(span, $"{builtin.Name} takes 1 argument (x) but was given {arguments.Count}");
                            return null;
                        }
                        arguments[0] = Convert(arguments[0], PhiType.F64, "'x'");
                        return builtin;
                    }

                    if (!CodeGen.Library.Provides(TargetOf(scope.Unit, host), builtin.Label))
                    {
                        if (scope.Unit == UnitKind.Program && host != Host.PhiOS && CodeGen.Library.Provides(TargetOf(scope.Unit), builtin.Label))
                        {
                            Error(calleeSpan, $"{builtin.Name} isn't available in a {host.Name()} program; it works in a PHI OS program");
                            return null;
                        }
                        if (builtin.InKernel != null && scope.Unit == UnitKind.Kernel)
                        {
                            Error(calleeSpan, $"{builtin.Name} is a program's call; in a kernel it's {builtin.InKernel}, which needs use {builtin.InKernelUse};");
                            return null;
                        }
                        string why = scope.Unit switch
                        {
                            UnitKind.Kernel => "it needs the BIOS; for graphics in a 32-bit kernel, use drivers.vbe and gfx.draw",
                            UnitKind.Program => "user programs reach the hardware only through the kernel's system calls",
                            _ => "it needs the 32-bit kernel's drivers; make the program a phi.Name:Kernel",
                        };
                        Error(calleeSpan, $"{builtin.Name} isn't available in the {UnitName(scope.Unit)} ({why})");
                        return null;
                    }

                    unit.UsedBuiltins.Add(builtin);

                    int count = builtin.Parameters.Length;
                    if (arguments.Count != count)
                    {
                        string expected = count == 0 ? "no arguments" : $"{Plural(count, "argument")} ({string.Join(" ", builtin.Parameters)})";
                        Error(span, $"{builtin.Name} takes {expected} but was given {arguments.Count}");
                    }

                    for (int i = 0; i < Math.Min(count, arguments.Count); i++)
                    {
                        PhiType expected = builtin.TextParameters.Contains(i) || builtin.BufferParameters.Contains(i) ? PhiType.PointerTo(PhiType.U8) : PhiType.Int;
                        arguments[i] = Convert(arguments[i], expected, $"'{builtin.Parameters[i]}'");

                        // whoever calls a handler (an IRQ, a system call) gives it no arguments;
                        // OS.ThreadStart gives its method one, the value: a number or a pointer
                        if (arguments[i] is AddrExpr { Method: MethodSymbol handler } && handler.Decl.Parameters.Count > 0)
                        {
                            if (builtin.Name != "OS.ThreadStart" || i != 0)
                                Error(arguments[i].Span, $"{handler.Decl.Name} takes parameters, so {builtin.Name} can't call it");
                            else if (handler.Parameters.Count != 1 || handler.Parameters[0].Type is var t && (!t.IsNumeric || t.IsWide || t.IsError))
                                Error(arguments[i].Span, $"{handler.Decl.Name} can't be a thread: OS.ThreadStart gives its method one value, a number or a pointer (like [{handler.Decl.Name}: int value: 0;])");
                        }
                    }
                    return builtin;
                }

                case MissingBlock missing:
                    Error(calleeSpan, missing.Why);
                    return null;

                case OutsideFunctionDecl f:
                {
                    string full = $"{f.Library}.{f.Name}";
                    bool portable = libraries.TryGetValue(f.Library, out LibraryUseDecl? lib) && portableLibraries.Contains(lib);
                    if (portable && !CallsC(host))
                    {
                        // (said once: a library of the vendor folder is hundreds of functions, and its own
                        // methods call some, so one for each would be pages)
                        if (!saidNoOutside)
                        {
                            Error(calleeSpan, $"{full} is a function of a C library ({string.Join(", ", lib!.Paths.Select(p => $"'{p}'"))}), which a Windows, macOS or 64-bit Linux " +
                                              $"program calls, and this is being built as {host.Name()}'s" + (host == Host.PhiOS ? " (which a build with no --target is)" : "") +
                                              ": build it with --target windows64, windows, macos or linux64");
                            saidNoOutside = true;
                        }
                        return null;
                    }
                    if (portable && f.LibraryPath.Length == 0)
                    {
                        Error(calleeSpan, $"{f.Library} has no file named for {host.Name()}: use {string.Join(" ", lib!.Paths.Select(p => $"'{p}'"))} as {f.Library}; " +
                                          "names a .dll for Windows, a .dylib (or a framework) for macOS and a .so for Linux");
                        return null;
                    }
                    if (!portable && !OutsideSystems.Contains(scope.Class.Base))
                    {
                        Error(calleeSpan, $"{full} is a function of '{f.LibraryPath}', used only from a :Windows or :MacOS module (for now), " +
                                          $"not from {scope.Class.Name} (:{scope.Class.Base})");
                        return null;
                    }
                    List<PhiType> types = outsideTypes[f];
                    LowerOutside(f);
                    if (arguments.Count != types.Count)
                        Error(span, $"{full} takes {Plural(types.Count, "value")}" + (types.Count > 0 ? $" ({string.Join(", ", f.Parameters.Select(p => p.Name))})" : "") + $", but was given {arguments.Count}");
                    var passed = new List<Expr>();
                    for (int i = 0; i < Math.Min(arguments.Count, types.Count); i++)
                    {
                        if (!types[i].IsStruct)
                        {
                            string what = $"'{f.Parameters[i].Name}' of {full}";
                            passed.Add(ConvertChecked(arguments[i], types[i], what));
                            continue;
                        }
                        // a struct by value: its pieces, or its address, as this system's C takes one
                        Expr given = arguments[i];
                        if (given.Type.IsError) continue;
                        // (a struct, or one that's borrowed or on the heap: a method's parameter, a new one)
                        bool one = (given.Type.IsStruct || given.Type.IsObject) && given.Type.Struct == types[i].Struct;
                        if (saidStoreFirst.Contains(given)) continue;      // (said already: it goes in a variable first)
                        if (!one || !IsAssignable(given))
                        {
                            Error(given.Span, $"'{f.Parameters[i].Name}' of {full} is {A(types[i])} by value, so it's given one that's a variable, a parameter, a field or an element" +
                                              (one ? ", not a value worked out here: put it in a variable first" : $", and this is {A(given.Type)}"));
                            continue;
                        }
                        var pieces = i < f.Pieces.Count ? f.Pieces[i] : null;
                        if (pieces == null || pieces.Count == 0) passed.Add(AddressOf(given, scope));
                        else passed.AddRange(pieces.Select(piece => PieceOf(given, piece.Offset, piece.Type, scope)));
                    }
                    if (outsideStructs.Contains(f) && arguments.Count == types.Count)
                    {
                        arguments.Clear();
                        arguments.AddRange(passed);
                    }
                    else for (int i = 0; i < passed.Count && i < arguments.Count; i++) arguments[i] = passed[i];
                    if (!unit.OutsideFunctions.Contains(f)) unit.OutsideFunctions.Add(f);
                    return f;
                }

                case SysCallDecl sys:
                {
                    if (!CallingSystems.Contains(scope.Class.Base))
                    {
                        Error(calleeSpan, $"sys.{sys.Name} is a system call, used only in a module for a system that has them " +
                                          $"(phi.Name:Linux, :Linux32, :Linux64 or :PhiOS), not in {scope.Class.Name} (:{scope.Class.Base})");
                        return null;
                    }
                    List<PhiType> types = sysTypes[sys];
                    if (!host.Is64() && (types.Any(t => t.IsWide) || sys.ResultType!.IsWide))
                        Error(span, $"sys.{sys.Name} has a 64-bit number, and a 32-bit system's calls take and give 32 bits at a time; declare its two halves");
                    if (arguments.Count != types.Count)
                        Error(span, $"sys.{sys.Name} takes {Plural(types.Count, "value")} ({string.Join(", ", sys.Parameters.Select(p => p.Name))}), but was given {arguments.Count}");
                    for (int i = 0; i < Math.Min(arguments.Count, types.Count); i++)
                        arguments[i] = ConvertChecked(arguments[i], types[i], $"'{sys.Parameters[i].Name}' of sys.{sys.Name}");
                    return sys;
                }

                case RawBlockDecl raw:
                {
                    if (raw.Language is not ("asm" or "x64" or "arm") || (raw.Language == "arm") != (scope.Unit == UnitKind.Program && host.IsArm()))
                    {
                        Error(calleeSpan, raw.Language == "arm" ? $"arm.{raw.Name} runs only on ARM (a macOS program); x86 code needs asm.{raw.Name} or x64.{raw.Name}"
                                                                : $"{raw.Language}.{raw.Name} can't run here; only asm., x64. and arm. blocks can be called");
                        return null;
                    }
                    if (arguments.Count > 0)
                        Error(arguments[0].Span, "assembly blocks don't take arguments; set variables and use {name} inside the block");
                    UseRawBlock(unit, raw);
                    return raw;
                }

                default:
                    Error(calleeSpan, OnlyElsewhere(calleeName) ?? (calleeName.StartsWith("sys.")
                        ? $"there's no system call {calleeName} for {host.Name()}: declare it as {calleeName}: number  type name ...; in this system's module"
                        : TakesTypes(calleeName, scope) ?? FloatLibraryElsewhere(calleeName, scope) ?? RefElsewhere(calleeName, scope)
                          ?? MethodInSeveralClasses(calleeName, scope) ?? $"unknown method '{calleeName}'"));
                    return null;
            }
        }

        /// <summary>
        /// The words for a system's own classes (phi.Sockets:Linux), and the systems each is
        /// built for: a class is left out of a build for any other system. They're programs'.
        /// </summary>
        public static readonly Dictionary<string, Host[]> SystemBases = new()
        {
            ["Linux"] = new[] { Host.Linux, Host.Linux64 },
            ["Linux32"] = new[] { Host.Linux },
            ["Linux64"] = new[] { Host.Linux64 },
            ["Windows"] = new[] { Host.Windows, Host.Windows64 },
            ["MacOS"] = new[] { Host.MacOS },
            ["PhiOS"] = new[] { Host.PhiOS },
        };

        /// <summary>The systems whose modules make system calls (sys.Name): Windows has none, only its DLLs' functions.</summary>
        static readonly HashSet<string> CallingSystems = new() { "Linux", "Linux32", "Linux64", "PhiOS" };

        /// <summary>
        /// Leaves out what's for another system: its classes, and its files' structs, enums,
        /// asm. blocks, system calls and outside functions. A file with a system's classes is that system's alone; a system call
        /// goes only in such a file, of a system that has them.
        /// </summary>
        void KeepThisSystem(ProgramNode program, bool userProgram)
        {
            var systemOf = new Dictionary<SourceFile, string>();
            foreach (var classes in program.Classes.Where(c => c.ForStruct == null).GroupBy(c => c.File))
            {
                var systems = classes.Where(c => SystemBases.ContainsKey(c.Base)).Select(c => c.Base).Distinct().ToList();
                if (systems.Count == 0) continue;
                file = classes.Key;
                ClassDecl? other = classes.FirstOrDefault(c => c.Base != systems[0]);
                if (other != null)
                    Error(other.BaseSpan, $"this file is for :{systems[0]} ({classes.First(c => c.Base == systems[0]).Name}), so each of its classes is too; " +
                                          $"{other.Name} (:{other.Base}) goes in a file of its own");
                systemOf[classes.Key] = systems[0];
            }

            bool Kept(SourceFile f) => !systemOf.TryGetValue(f, out string? system) || userProgram && SystemBases[system].Contains(host);

            foreach (ClassDecl cls in program.Classes.Where(c => c.ForStruct == null && !Kept(c.File)))
            {
                if (!otherSystems.TryGetValue(cls.Name, out List<string>? where)) otherSystems[cls.Name] = where = new();
                if (!where.Contains(cls.Base)) where.Add(cls.Base);
            }

            // one version of each name for this system
            var kept = program.Classes.Where(c => c.ForStruct == null && Kept(c.File)).ToList();
            foreach (var same in kept.Where(c => SystemBases.ContainsKey(c.Base)).GroupBy(c => c.Name).Where(g => g.Count() > 1))
            {
                ClassDecl second = same.Skip(1).First();
                file = second.File;
                Error(second.BaseSpan, $"{same.Key} has a :{same.First().Base} and a :{second.Base} version, so which one {host.Name()} builds is unclear; keep one");
            }
            foreach (ClassDecl c in kept) keptClassNames.Add(c.Name);

            foreach (SysCallDecl sys in program.SysCalls)
            {
                file = sys.File;
                if (!systemOf.TryGetValue(sys.File, out string? system))
                    Error(sys.Span, $"sys.{sys.Name} goes in a module for the system it calls, one whose classes are :Linux, :Linux32, :Linux64 or :PhiOS " +
                                    "(the system calls' numbers are that system's own)");
                else if (!CallingSystems.Contains(system))
                    Error(sys.Span, $"{system} has no system calls a program makes itself, so sys.{sys.Name} can't be in a :{system} module");
            }

            // (a library named in a module that's no one system's is each system's it names a file for)
            foreach (LibraryUseDecl library in program.Libraries.Where(l => !systemOf.ContainsKey(l.File))) portableLibraries.Add(library);
            foreach (LibraryUseDecl library in program.Libraries.Where(l => systemOf.TryGetValue(l.File, out string? s) && !OutsideSystems.Contains(s)))
            {
                file = library.File;
                Error(library.Span, $"'{library.Path}' is an outside library, named in a :Windows or :MacOS module, or in one that's no system's own " +
                                    "(which Windows, macOS and 64-bit Linux programs all call)");
            }

            program.Classes.RemoveAll(c => !Kept(c.File));
            program.Structs.RemoveAll(s => !Kept(s.File));
            program.Enums.RemoveAll(e => !Kept(e.File));
            program.Libraries.RemoveAll(l => !Kept(l.File) || systemOf.TryGetValue(l.File, out string? s) && !OutsideSystems.Contains(s));
            program.OutsideFunctions.RemoveAll(f => !Kept(f.File) || systemOf.TryGetValue(f.File, out string? s) && !OutsideSystems.Contains(s));
            program.RawBlocks.RemoveAll(r => !Kept(r.File));
            program.SysCalls.RemoveAll(s => !Kept(s.File) || !systemOf.TryGetValue(s.File, out string? system) || !CallingSystems.Contains(system));
        }

        /// <summary>The systems whose programs call C libraries from any module: Windows, macOS, and 64-bit Linux (whose programs then load with Linux's loader).</summary>
        /// <summary>
        /// Whether a C library's PHI library is what its name is, on this system: on one that calls
        /// no C (PHI OS, 32-bit Linux), or that the use names no file of the C library for.
        /// </summary>
        public static bool PhiLibraryStandsIn(LibraryUseDecl library, Host host)
        {
            if (library.PhiLibrary == null) return false;
            if (!CallsC(host)) return true;
            string system = host.IsWindows() ? "Windows" : host.IsMacOS() ? "MacOS" : host.IsLinux() ? "Linux" : "";
            return !library.Paths.Any(p => LibraryUseDecl.SystemOf(p) == system);
        }

        static bool CallsC(Host host) => host.IsWindows() || host.IsMacOS() || host == Host.Linux64;

        /// <summary>The systems whose modules call outside libraries' functions (use '...' as Name;).</summary>
        static readonly string[] OutsideSystems = { "Windows", "MacOS" };

        /// <summary>What a system call or outside function takes and gives, by type alone: 'int ptr<u8> u32: ptr<u8>'.</summary>
        static string Shape(List<SysCallParameter> parameters, TypeRef? result) =>
            string.Join(" ", parameters.Select(p => TypeText(p.Type))) + (result != null ? ": " + TypeText(result) : "");

        /// <summary>The plain values a struct is made of, with where each is; null when it has an array or anything else in it.</summary>
        static List<(int Offset, PhiType Type)>? Leaves(PhiType t, int at = 0)
        {
            var leaves = new List<(int, PhiType)>();
            foreach (FieldSymbol field in t.Struct!.Fields)
            {
                if (field.Type.IsStruct)
                {
                    if (Leaves(field.Type, at + field.Offset) is not { } inner) return null;
                    leaves.AddRange(inner);
                }
                else if (field.Type.IsArray || !(field.Type.IsNumeric || field.Type.IsWide || field.Type.IsFloat)) return null;
                else leaves.Add((at + field.Offset, field.Type));
            }
            return leaves;
        }

        /// <summary>A struct of 16 bytes or fewer, 8 bytes at a time as System V sorts them: where each starts, the bytes of it the struct uses, and whether they're all floats.</summary>
        static List<(int Offset, int Size, bool Sse)> EightBytes(PhiType t)
        {
            var parts = new List<(int, int, bool)>();
            var leaves = Leaves(t);
            int size = t.Struct!.Size;
            for (int at = 0; at < size; at += 8)
            {
                var inside = leaves?.Where(l => l.Offset >= at && l.Offset < at + 8).ToList();
                bool sse = inside is { Count: > 0 } && inside.All(l => l.Type.IsFloat);
                int used = inside is { Count: > 0 } ? inside.Max(l => l.Offset + l.Type.ElementSize) - at : Math.Min(8, size - at);
                // (whole bytes go as the register's width that holds them: 1, 2, 4 or 8)
                if (!sse) used = used <= 1 ? 1 : used <= 2 ? 2 : used <= 4 ? 4 : 8;
                if (!sse && at + used > size) used = Math.Min(8, size - at);
                parts.Add((at, sse && used > 4 ? 8 : used, sse));
            }
            return parts;
        }

        static PhiType? WholeOf(int bytes) => bytes switch { 1 => PhiType.U8, 2 => PhiType.U16, 4 => PhiType.U32, 8 => PhiType.U64, _ => null };

        /// <summary>
        /// A struct by value as this system's C passes it: its pieces, each in the place of one
        /// plain value (none: its address is passed), or why it can't be yet. On ARM, up to
        /// four floats of one size go as floats, up to 16 bytes as one or two whole registers,
        /// and more by address; 64-bit Windows passes 1, 2, 4 or 8 bytes whole and anything else
        /// by address; 32-bit Windows puts the struct itself on the stack.
        /// </summary>
        List<(int Offset, PhiType Type)>? StructPieces(PhiType t, out string? problem, List<int> where)
        {
            problem = null;
            int size = t.Struct!.Size;
            var pieces = new List<(int, PhiType)>();
            if (!t.Struct.Decl.IsForeign) problem = $"{A(t)}, and a struct C takes by value is one laid out as C's (struct.{t.Struct.Name} foreign)";
            else if (host == Host.Linux64)
            {
                // System V: 16 bytes or fewer go 8 at a time, in a float register when those 8
                // are all floats and a whole one otherwise; more go on the stack, the struct itself
                if (size > 16)
                {
                    for (int at = 0; at < size; at += 8)
                    {
                        if (WholeOf(Math.Min(8, size - at)) is not PhiType part) { problem = $"{A(t)} of {size} bytes, which can't go by value yet (a multiple of 4 can)"; break; }
                        pieces.Add((at, part));
                        where.Add(2);
                    }
                    return pieces;
                }
                foreach (var (at, bytes, sse) in EightBytes(t))
                {
                    var inside = Leaves(t)?.Where(l => l.Offset >= at && l.Offset < at + 8).ToList();
                    if (sse && inside!.Count == 1) { pieces.Add((at, inside[0].Type)); where.Add(0); }
                    else if (sse) { pieces.Add((at, PhiType.U64)); where.Add(1); }
                    else if (WholeOf(bytes) is PhiType part) { pieces.Add((at, part)); where.Add(0); }
                    else { problem = $"{A(t)} of {size} bytes, which can't go by value yet"; break; }
                }
            }
            else if (host.IsArm())
            {
                if (Leaves(t) is { Count: >= 1 and <= 4 } leaves && leaves.All(l => l.Type.Kind == leaves[0].Type.Kind) && leaves[0].Type.Kind is TypeKind.F32 or TypeKind.F64)
                    return leaves;
                if (size > 16) return pieces;
                for (int at = 0; at < size; at += 8)
                {
                    if (WholeOf(Math.Min(8, size - at)) is not PhiType whole) { problem = $"{A(t)} of {size} bytes, which can't go by value yet (8, 12 and 16 can, and 1, 2 and 4)"; break; }
                    pieces.Add((at, whole));
                }
            }
            else if (host.Is64())
            {
                if (WholeOf(size) is PhiType whole) pieces.Add((0, whole));
            }
            else if (size % 4 == 0)
                for (int at = 0; at < size; at += 4) pieces.Add((at, PhiType.U32));
            else if (WholeOf(size) is PhiType small) pieces.Add((0, small));
            else problem = $"{A(t)} of {size} bytes, which can't go by value yet (1, 2 or a multiple of 4 can)";
            return pieces;
        }

        /// <summary>
        /// An outside function that takes or gives a struct by value, made what the generators
        /// call: ParameterTypes becomes what's really passed, and the rest says how (see
        /// OutsideFunctionDecl.Pieces). Done at its first call, when every struct is laid out.
        /// </summary>
        void LowerOutside(OutsideFunctionDecl f)
        {
            if (!outsideStructs.Contains(f) || !outsideLowered.Add(f)) return;
            string full = $"{f.Library}.{f.Name}";
            List<PhiType> declared = outsideTypes[f];
            var lowered = new List<PhiType>();
            int? variadic = f.VariadicFrom;
            PhiType result = f.ResultType ?? PhiType.Int;
            if (result.IsStruct)
            {
                f.StructResult = result;
                int size = result.Struct!.Size;
                f.ResultType = PhiType.Int;
                if (!result.Struct.Decl.IsForeign)
                    Error(f.Result!.Span, $"what {full} gives is {A(result)}, and a struct C gives by value is one laid out as C's (struct.{result.Struct.Name} foreign)");
                else if (host.IsArm())
                {
                    f.ResultAddressFirst = true;
                    if (Leaves(result) is { Count: >= 1 and <= 4 } leaves && leaves.All(l => l.Type.Kind == leaves[0].Type.Kind) && leaves[0].Type.Kind is TypeKind.F32 or TypeKind.F64)
                        (f.ArmStructKind, f.ArmStructSize) = (leaves[0].Type.Kind == TypeKind.F32 ? 2 : 3, leaves.Count);
                    else if (size > 16) f.ArmStructKind = 4;
                    else if (WholeOf(size > 8 ? size - 8 : size) != null) (f.ArmStructKind, f.ArmStructSize) = (1, size);
                    else Error(f.Result!.Span, $"what {full} gives is {A(result)} of {size} bytes, which can't come back by value yet");
                }
                else if (host == Host.Linux64)
                {
                    // (16 bytes or fewer come back in registers, which the generator stores; more, where the first value says)
                    f.ResultAddressFirst = true;
                    if (size <= 16) f.SysVResult = EightBytes(result);
                }
                else if (WholeOf(size) is PhiType whole) f.ResultType = whole;
                else f.ResultAddressFirst = true;
                if (f.ResultAddressFirst)
                {
                    f.PieceWhere.Add(0);
                    f.Copied.Add(0);
                    lowered.Add(PhiType.PointerTo(PhiType.U8));
                    if (variadic != null && !host.IsArm()) variadic++;   // (ARM's isn't among C's values: CallI.StructInto)
                }
            }
            for (int i = 0; i < declared.Count; i++)
            {
                if (!declared[i].IsStruct)
                {
                    f.Pieces.Add(null);
                    f.PieceWhere.Add(0);
                    f.Copied.Add(0);
                    lowered.Add(declared[i]);
                    continue;
                }
                var where = new List<int>();
                var pieces = StructPieces(declared[i], out string? problem, where) ?? new();
                if (problem != null) Error(f.Parameters[i].Span, $"{full}'s '{f.Parameters[i].Name}' is {problem}");
                f.Pieces.Add(pieces);
                int takes = Math.Max(1, pieces.Count);
                if (pieces.Count == 0) lowered.Add(PhiType.PointerTo(PhiType.U8));
                else lowered.AddRange(pieces.Select(piece => piece.Type));
                for (int k = 0; k < takes; k++) f.PieceWhere.Add(k < where.Count ? where[k] : 0);
                for (int k = 0; k < takes; k++) f.Copied.Add(pieces.Count == 0 && problem == null ? declared[i].Struct!.Size : 0);
                if (variadic is int from && i < f.VariadicFrom) variadic = from + takes - 1;
            }
            f.ParameterTypes = lowered;
            f.VariadicFrom = variadic;
        }

        static TypeRef PointerRef(PhiType to, Span span) =>
            new() { Name = "ptr", Pointee = new TypeRef { Name = to.Kind switch { TypeKind.U8 => "u8", TypeKind.U16 => "u16", TypeKind.U32 => "u32", TypeKind.U64 => "u64", TypeKind.F32 => "f32", _ => "f64" }, Span = span }, Span = span };

        /// <summary>A struct's address as a ptr&lt;u8&gt;, for C to read or fill.</summary>
        Expr AddressOf(Expr place, Scope scope)
        {
            Expr e = new CastExpr { Operand = new AddrExpr { Operand = place, Span = place.Span }, TargetType = PointerRef(PhiType.U8, place.Span), Span = place.Span };
            BindExpr(e, scope);
            return e;
        }

        /// <summary>One piece of a struct in memory, as a value (or a place to store one): what's at its address + offset, read as the piece's type.</summary>
        Expr PieceOf(Expr place, int offset, PhiType type, Scope scope)
        {
            Expr p = new CastExpr { Operand = new AddrExpr { Operand = place, Span = place.Span }, TargetType = PointerRef(PhiType.U8, place.Span), Span = place.Span };
            if (offset != 0) p = new BinaryExpr { Op = BinaryOp.Add, Left = p, Right = new NumberExpr { Value = offset, Span = place.Span }, Span = place.Span };
            p = new CastExpr { Operand = p, TargetType = PointerRef(type, place.Span), Span = place.Span };
            Expr e = new IndexExpr { Target = p, Index = new NumberExpr { Value = 0, Span = place.Span }, Span = place.Span };
            BindExpr(e, scope);
            return e;
        }

        /// <summary>
        /// Why a type can't go to or come from an outside function yet, or null: a number, bln,
        /// chr, enum or pointer goes in one register, as the system's functions take them.
        /// </summary>
        string? OutsideTypeProblem(PhiType t)
        {
            if (t.IsFloat && t.Kind is not (TypeKind.F64 or TypeKind.F32)) return $"{A(t)}, and an outside function's floats are f64 and f32";
            if (!(t.IsNumeric || t.IsWide || t.IsFloat) || t.IsArray) return $"{A(t)}, but an outside function takes and gives only numbers, bln, chr, enums and pointers";
            return null;
        }

        /// <summary>For a name (or Name.Member) whose class is only another system's: why it can't be used here; else null.</summary>
        string? OnlyElsewhere(string name)
        {
            string head = name.Split('.')[0];
            if (keptClassNames.Contains(head) || !otherSystems.TryGetValue(head, out List<string>? where)) return null;
            return $"{head} has no version for {host.Name()}: there's only {string.Join(" and ", where.Select(w => ":" + w))}";
        }

        /// <summary>
        /// call Show: x -1;  passes x and -1, which is easy to misread as x minus 1. After a
        /// number (as in 5 -1) it's plainly a list, and (-1) says it's meant.
        /// </summary>
        /// <summary>
        /// Text.Append: info 'x' info.len; compiles but passes how much text is in info now
        /// (often 0), not how much room it has, so nothing gets written.
        /// </summary>
        void WarnStrLengthAsSize(Expr argument, string parameter)
        {
            if (parameter is not ("size" or "max" or "room" or "capacity" or "limit" or "bytes")) return;
            if (argument is NameExpr { Symbol: LengthSymbol { TextRef: VariableSymbol caller } } max)
            {
                Error(max.Span, $"'{caller.Name}' is the caller's str, which may grow as it's written, so a method can't know how much it may write there through a pointer; " +
                                $"write into it with {caller.Name} is ... and {caller.Name}++ ...");
                return;
            }
            if (argument is not NameExpr { Symbol: LengthSymbol { Str: VariableSymbol str } length } name) return;
            if (str.Grows)
                Error(name.Span, $"'{str.Name}' has no size, so it grows as it's written and a method can't know how much it may write there; " +
                                 $"give it one (str {str.Name}: [40];), or build it with {str.Name} is ... and {str.Name}++ ...");
            else if (length.Name == "len")
                diagnostics.Warning(file, name.Span, $"'{name.Name}' is how much text is in {str.Name} now, not how much it can hold; " +
                    $"for the size of its buffer write sizeof {str.Name} (or {str.Name}.max for the most characters it fits)");
        }

        void WarnSplitNegatives(List<Expr> arguments)
        {
            for (int i = 1; i < arguments.Count; i++)
            {
                if (arguments[i] is not NumberExpr { Value: < 0 } negative || arguments[i - 1] is NumberExpr) continue;
                if (file.Text[negative.Span.Start] != '-' || negative.Span.Start == 0 || !char.IsWhiteSpace(file.Text[negative.Span.Start - 1])) continue;
                string before = SourceText(arguments[i - 1]), number = SourceText(negative);
                diagnostics.Warning(file, negative.Span, $"'{before} {number}' is two arguments, {before} and {number}; " +
                                                         $"to subtract, write {before} - {number[1..]}, or write ({number}) if two are meant");
            }
        }

        static void UseRawBlock(BoundUnit unit, RawBlockDecl raw)
        {
            if (!unit.RawBlocks.Contains(raw)) unit.RawBlocks.Add(raw);
        }

        /// <summary>
        /// Float.Log and the rest of lang.float (what a program gets when it calls one) work in
        /// f64s, which 16-bit code doesn't have: said so, where it's otherwise an unknown method.
        /// </summary>
        /// <summary>A ref where there's no heap to ask (16-bit code): lang/ref.phi's own call of Heap.Count is what isn't there.</summary>
        string? RefElsewhere(string name, Scope scope) =>
            name is not ("Heap.Count" or "Heap.Hand") ? null
            : scope.Unit is UnitKind.Boot or UnitKind.Os
                ? "a ref asks the heap whether its object is still there, and 16-bit code has no heap: a ref needs 32-bit code (a Kernel or a Program)"
            // (a project's own heap, memory/program_heap.phi beside it: PHI's own answers both)
            : $"a ref asks the heap about its object ({name}), and this program's heap has no {name[5..]}: a heap of a project's own answers Count and Hand as PHI's does (lib/phi/memory/program_heap.phi)";

        string? FloatLibraryElsewhere(string name, Scope scope) =>
            name.StartsWith("Float.") && scope.Unit is UnitKind.Boot or UnitKind.Os
                ? $"{name} is in lang.float, which works in f64s: it needs 32-bit code (a Kernel or a Program)"
                : null;

        object? ResolveCallee(string name, Scope scope)
        {
            object? callee = FindCallee(name, scope);
            if (callee is MethodSymbol method) NoteUse(method, scope);
            return callee;
        }

        /// <summary>What uses a method: the method whose code is being checked, or a class's own code.</summary>
        static void NoteUse(MethodSymbol method, Scope scope)
        {
            if (scope.Method == null) method.UsedOutsideMethods = true;
            else if (scope.Method != method) method.UsedBy.Add(scope.Method);
        }

        /// <summary>A plain method name that several classes have, which FindCallee can't choose between: what to write.</summary>
        string? MethodInSeveralClasses(string name, Scope scope)
        {
            if (name.Contains('.')) return null;
            var having = MethodsCalled(scope.Unit, name)
                                          .Select(p => p.Key.Item2[..^(name.Length + 1)]).Distinct().Order(StringComparer.Ordinal).ToList();
            return having.Count > 1
                ? $"'{name}' is a method of {having.Count} classes ({string.Join(", ", having)}), so it needs its class: write " +
                  string.Join(" or ", having.Take(3).Select(c => $"{c}.{name}"))
                : null;
        }

        object? FindCallee(string name, Scope scope)
        {
            // a C library's function where its PHI library stands in, checked first: the PHI
            // library's class may have the library's name, and its method is held to the function's
            if (outsideFunctions.TryGetValue(name, out OutsideFunctionDecl? function) && libraries.TryGetValue(function.Library, out LibraryUseDecl? its)
                && PhiLibraryStandsIn(its, host))
                return StandIn(function, its, scope);

            if (MethodNamed(scope.Unit, name, out MethodSymbol? m)) return m;

            // a plain name: a method of this class first, then any class in the unit
            if (!name.Contains('.'))
            {
                if (MethodNamed(scope.Unit, $"{scope.Class.Name}.{name}", out m)) return m;

                var matches = MethodsCalled(scope.Unit, name);
                if (matches.Count == 1) return matches[0].Value;
            }

            if (Builtins.Find(name) is BuiltinFunction builtin)
            {
                // a program on another system: its system's own PHI module does it (OS.Sleep -> HostTime.Sleep)
                // (and on PHI OS, a call that takes or gives an i64: host/files_phios.phi)
                if (builtin.OnHost != null && scope.Unit == UnitKind.Program && (host != Host.PhiOS || builtin.OnPhiOS)
                    && MethodNamed(scope.Unit, builtin.OnHost, out m)) return m;
                // a program's call in a kernel goes to the kernel's own version (OS.ReadFile -> Fat.ReadFile)
                if (builtin.InKernel != null && scope.Unit == UnitKind.Kernel)
                {
                    if (MethodNamed(scope.Unit, builtin.InKernel, out m)) return m;
                    if (Builtins.Find(builtin.InKernel) is BuiltinFunction instead) return instead;
                }
                return builtin;
            }

            if (name.StartsWith("sys.") && sysCalls.TryGetValue(name[4..], out SysCallDecl? sys)) return sys;
            if (outsideFunctions.TryGetValue(name, out OutsideFunctionDecl? outside)) return outside;

            // an assembly block: the version for the code this is, 64-bit (x64.Name) or not (asm.Name),
            // or ARM's (arm.Name)
            string rawName = name.StartsWith("asm.") || name.StartsWith("x64.") || name.StartsWith("arm.") ? name[4..] : name;
            if (scope.Unit == UnitKind.Program && host.IsArm())
            {
                if (armBlocks.TryGetValue(rawName, out RawBlockDecl? arm)) return arm;
                if ((x64Blocks.TryGetValue(rawName, out RawBlockDecl? x86) || rawBlocks.TryGetValue(rawName, out x86)))
                    return new MissingBlock(x86, $"{x86.Language}.{rawName} has no ARM version (a macOS program's): write arm.{rawName} beside it");
            }
            bool is64 = scope.Unit == UnitKind.Program && host.Is64();
            if ((is64 ? x64Blocks : rawBlocks).TryGetValue(rawName, out RawBlockDecl? raw)) return raw;
            if ((is64 ? rawBlocks : x64Blocks).TryGetValue(rawName, out RawBlockDecl? otherVersion))
                return new MissingBlock(otherVersion, is64 ? $"asm.{rawName} has no 64-bit version: write x64.{rawName} beside it"
                                                     : $"x64.{rawName} is for 64-bit code: this code needs asm.{rawName}");

            // a method in the other unit, for a better error message
            UnitKind other = scope.Unit == UnitKind.Boot ? UnitKind.Os : UnitKind.Boot;
            if (methodsByFullName.TryGetValue((other, name), out m)) return m;
            var otherMatches = methodsByFullName.Where(p => p.Key.Item1 == other && p.Key.Item2.EndsWith("." + name)).ToList();
            if (otherMatches.Count == 1) return otherMatches[0].Value;

            return null;
        }

        /// <summary>
        /// A C library's function, on a system where its PHI library stands in for it: the PHI
        /// library's method of the same name, which takes and gives what the function does. Or why
        /// not, said where it's called (a program that never calls it builds).
        /// </summary>
        object StandIn(OutsideFunctionDecl f, LibraryUseDecl library, Scope scope)
        {
            string full = $"{f.Library}.{f.Name}";
            string on = $"{library.PhiLibrary}, which is {f.Library} on {host.Name()}";
            if (library.PhiFile == null) return new MissingBlock(null, $"{full} is in {on}, which isn't there");
            var classes = syntax.Classes.Where(c => c.ForStruct == null && c.Base == "Library"
                                                    && PhiCompiler.FileKey(c.File.Path) == PhiCompiler.FileKey(library.PhiFile.Path)).ToList();
            if (classes.Count != 1)
                return new MissingBlock(null, classes.Count == 0
                    ? $"{library.PhiLibrary} has no phi.Name:Library class, and {f.Library} is its class's methods on {host.Name()}"
                    : $"{library.PhiLibrary} has {classes.Count} :Library classes ({string.Join(", ", classes.Select(c => c.Name))}), and {f.Library} on {host.Name()} is one library's: one class, in a file of its own");
            string method = $"{classes[0].Name}.{f.Name}";
            if (!MethodNamed(scope.Unit, method, out MethodSymbol? m))
                return new MissingBlock(null, $"{full} isn't in {on}: it has no {method}, so a program that calls it builds only where the C library is");

            // the same values in, the same one out: the program's calls don't change with the system
            List<PhiType> takes = outsideTypes[f];
            bool same = m.Decl.Parameters.Count == takes.Count && m.Parameters.Count >= takes.Count
                        && takes.Select((t, i) => SameValue(t, m.Parameters[i].Type)).All(b => b)
                        && (f.Result == null ? m.ReturnType == PhiType.Void || m.ReturnType == PhiType.Int : SameValue(f.ResultType!, m.ReturnType));
            if (!same)
            {
                string Shape(IEnumerable<PhiType> types, PhiType? result) =>
                    "takes (" + string.Join(" ", types.Select(t => t.ToString())) + ") and gives " + (result == null || result == PhiType.Void ? "nothing" : A(result));
                return new MissingBlock(null, $"{full} {Shape(takes, f.Result == null ? null : f.ResultType)}, but on {host.Name()} it's {method}, which " +
                                              $"{Shape(m.Parameters.Take(m.Decl.Parameters.Count).Select(p => p.Type), m.ReturnType)}: a PHI library's method takes and gives what " +
                                              "its C library's function does, so a call is the same on every system");
            }
            NoteUse(m, scope);
            return m;
        }

        /// <summary>Whether a C function's value and a PHI method's are the same: a struct is, whether the method borrows it or gives a new one.</summary>
        static bool SameValue(PhiType c, PhiType phi) =>
            c == phi || c.Struct != null && c.Struct == phi.Struct && (c.IsStruct || c.IsObject) && (phi.IsStruct || phi.IsObject);

        void CheckResultTarget(CallStmt call, PhiType result)
        {
            Expr target = call.ResultTarget!;
            if (target.Type.IsError) return;

            // a new object from the call is handed over to the target
            if (result.IsObject || target.Type.IsObject)
            {
                if (target.Type.Struct is { IsInterface: true } iface && result.IsObject && result.Struct != iface)
                {
                    if (!IsOwnedPlace(target))
                        Error(target.Span, $"'{Describe(target)}' borrows its {iface.Name}, which can't be replaced; only a new variable, field or element gets another");
                    else if (!result.Struct!.Interfaces.Contains(iface))
                        Error(target.Span, $"{call.Callee} returns {A(result)}, which doesn't have {iface.Name}, so it can't be stored in '{Describe(target)}'");
                    return;
                }
                if (!IsAssignable(target) || !(target.Type.IsObject || target.Type.IsStruct) || target.Type.Struct != result.Struct)
                    Error(target.Span, $"{call.Callee} returns {A(result)}, which can't be stored in {target.Type} '{Describe(target)}'");
                return;
            }

            if (!IsAssignable(target) || target.Type.IsArray || target.Type.IsStruct)
            {
                Error(target.Span, "the result of a call must go into a variable");
                return;
            }

            if (target.Type.IsNumeric && result.IsString)
                Error(target.Span, $"{call.Callee} returns a str, which can't be stored in {target.Type} '{Describe(target)}'");
            WarnPointerWidth(target, result, target.Type, $"'{Describe(target)}'");
        }

        static string UnitName(UnitKind unit) => unit switch
        {
            UnitKind.Boot => "boot sector (Bootloader class)",
            UnitKind.Os => "OS classes",
            UnitKind.Program => "user program",
            _ => "32-bit kernel",
        };
        static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

        // ================================================================ expressions

        /// <summary>
        /// An Error (what if call ... throws err makes err) where text goes, in a log or built
        /// text, is its message: what went wrong, then where.
        /// </summary>
        Expr ErrorMessage(Expr value, Scope scope)
        {
            if (!value.Type.IsStruct || value.Type.Struct?.Name != Parser.ErrorStruct || value is not (NameExpr or MemberExpr or IndexExpr))
                return value;
            var message = new MemberExpr { Target = value, Member = "message", MemberSpan = value.Span, Span = value.Span };
            BindExpr(message, scope);
            return message;
        }

        void BindCondition(Expr condition, Scope scope)
        {
            BindExpr(condition, scope);
            if (!condition.Type.IsError && !condition.Type.IsNumeric && !condition.Type.IsWide && !condition.Type.IsFloat)
                Error(condition.Span, $"a condition must be a number or a comparison, not {A(condition.Type)}");
        }

        void RequireNumeric(Expr e, string what)
        {
            if (!e.Type.IsError && !e.Type.IsNumeric)
                Error(e.Span, $"{what} must be a number, not {A(e.Type)}");
        }

        /// <summary>Math on two values happens in 32 bits, unsigned if either side is u32 or a pointer.</summary>
        /// <summary>
        /// A method&lt;: R&gt; in parentheses is a call, as (Name) is for a method: it takes no
        /// arguments and gives a value. Without parentheses it's still the method (f is 0 checks it).
        /// </summary>
        static bool CalledInParens(PhiType t) =>
            t.IsMethod && t.Signature!.Parameters.Count == 0 && t.Signature.Result.Kind != TypeKind.Void;

        /// <summary>Math with a floating point number: the wider kind of the two (a whole number takes the other's).</summary>
        static PhiType FloatType(PhiType a, PhiType b)
        {
            int Width(PhiType t) => t.Kind switch { TypeKind.F64 => 3, TypeKind.F32 => 2, TypeKind.F16 => 1, _ => 0 };
            return Width(a) >= Width(b) ? a : b;
        }

        /// <summary>
        /// A signed number and an unsigned one of the same width, worked out together (C#'s rule, with
        /// what the compiler can see): as the unsigned type when the signed one can't be negative (as
        /// before 1.2), as the signed type when the unsigned one is below its top, else as a type that
        /// holds both: an int and a u32 as i64s (given back), an i64 and a u64 an error, as no type
        /// holds both. Null when there's nothing to choose (or the unsigned one is made signed here).
        /// </summary>
        PhiType? MixedSigns(BinaryExpr b, int width, Scope scope)
        {
            // (16-bit code has no 64-bit numbers: its sums stay as they were)
            if (scope.Unit is UnitKind.Boot or UnitKind.Os) return null;
            // (&, | and ^ work on bits, which come out the same in either type: unsigned, as before)
            if (b.Op is BinaryOp.BitAnd or BinaryOp.BitOr or BinaryOp.BitXor) return null;
            PhiType l = b.Left.Type, r = b.Right.Type;
            if (l.IsPointer || r.IsPointer || PointerMath(b.Left) || PointerMath(b.Right) || !WholeNumber(l) || !WholeNumber(r)) return null;
            bool Unsigned(PhiType t) => width == 64 ? t.Kind == TypeKind.U64 : t.Kind == TypeKind.U32;
            bool Signed(PhiType t) => width == 64 ? t.Kind is TypeKind.I64 or TypeKind.I32 or TypeKind.I16 or TypeKind.I8 : t.Kind is TypeKind.I32 or TypeKind.I16 or TypeKind.I8;
            bool leftUnsigned = Unsigned(l) && Signed(r), rightUnsigned = Unsigned(r) && Signed(l);
            if (!leftUnsigned && !rightUnsigned) return null;
            Expr signed = leftUnsigned ? b.Right : b.Left, unsigned = leftUnsigned ? b.Left : b.Right;
            if (ValueRange(signed).low >= 0) return null;                       // never negative: as the unsigned type
            PhiType signedType = width == 64 ? PhiType.I64 : PhiType.Int;
            if (ValueRange(unsigned).high <= WholeRange(signedType).high)
            {
                // never past the signed type's top: as the signed type, with nothing to check
                Expr made = Recast(unsigned, signedType, sameValue: true);
                if (leftUnsigned) b.Left = made; else b.Right = made;
                return width == 64 ? PhiType.I64 : null;
            }
            if (width == 32) return PhiType.I64;
            if (saidMixed.Add(b))
                Error(b.Span, $"this works out {A(l)} and {A(r)} together, and no type holds every value of both (an i64 can be below 0, a u64 past an i64's top): " +
                              $"write `as u64` on {Describe(signed)} if it's never below 0, or `as i64` on {Describe(unsigned)} if it's never past 9223372036854775807");
            return PhiType.I64;
        }
        readonly HashSet<BinaryExpr> saidMixed = new();
        /// <summary>The sums of an int and a u32 worked out as i64s, for saying so where one doesn't fit.</summary>
        readonly HashSet<Expr> mixedSums = new();


        /// <summary>A whole number as another type, explicitly, its value kept (the caller knows it fits).</summary>
        static Expr Recast(Expr e, PhiType target, bool sameValue = false) => e.Type == target ? e
            : new CastExpr { Operand = e, TargetType = new TypeRef { Name = target.ToString(), Span = e.Span }, Span = e.Span, Type = target, SameValue = sameValue };

        /// <summary>
        /// Numbers written in place, worked out when building: a sum, difference or product that its
        /// type can't hold is an error, as in C#, never another number (0 - 2147483649 in a u32).
        /// </summary>
        void ConstantFits(BinaryExpr b, PhiType type)
        {
            if (b.Op is not (BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply) || !WholeNumber(type)) return;
            if (Known(b.Left) is not Int128 x || Known(b.Right) is not Int128 y) return;
            Int128 exact = b.Op switch { BinaryOp.Add => x + y, BinaryOp.Subtract => x - y, _ => x * y };
            var (low, high) = WholeRange(type);
            if (exact >= low && exact <= high || !saidMixed.Add(b)) return;
            string wider = type.IsWide ? "" : $": write ({Written(b.Left)} as i64) {OpText(b.Op)} {Written(b.Right)} to work it out in an i64";
            Error(b.Span, $"{Written(b.Left)} {OpText(b.Op)} {Written(b.Right)} is {exact}, which {A(type)} can't hold, and that's what this is worked out in{wider}" +
                          (type.IsWide ? "" : $", or `as {type}` around it for its low {WholeBits(type)} bits"));
        }

        static string OpText(BinaryOp op) => op switch { BinaryOp.Add => "+", BinaryOp.Subtract => "-", _ => "*" };

        static PhiType ArithmeticType(PhiType a, PhiType b) =>
            a.IsWide || b.IsWide ? (a.Kind == TypeKind.U64 || b.Kind == TypeKind.U64 ? PhiType.U64 : PhiType.I64)
            : a.IsUnsigned32 || b.IsUnsigned32 ? PhiType.U32 : PhiType.I32;

        /// <summary>Binds e and says whether it's a 64-bit value (for operators that work on those).</summary>
        bool IsWideOperand(Expr e, Scope scope)
        {
            BindExpr(e, scope);
            return e.Type.IsWide;
        }

        void BindExpr(Expr expr, Scope scope)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
            bool allowObject = allowObjectTemp;
            allowObjectTemp = false;
            BindExprKind(expr, scope);

            // a call's new object has to go somewhere that takes it over, or nothing would free it
            // (said once for a call, however many times what it's part of is looked at)
            if (!allowObject && IsObjectCall(expr) && saidStoreFirst.Add(expr))
                Error(expr.Span, expr.Type.Struct?.Decl.IsForeign == true
                    // (a struct of C's, made by a method of the program's own: a plain variable is where it goes)
                    ? $"this call gives {A(expr.Type)}, which goes in a variable before it's used: {expr.Type} made: (...); and then made where this is"
                    : IsRefCell(expr.Type)
                    ? $"this call gives {A(expr.Type)}, which goes in a ref before it's used: {expr.Type} found: (...); and then found where this is"
                    : $"this call returns a new {expr.Type}; store it first, like call x is ...; or new {expr.Type} x: (...);");
        }

        /// <summary>The calls already said to return a new object that has to be stored first.</summary>
        readonly HashSet<Expr> saidStoreFirst = new();

        void BindExprKind(Expr expr, Scope scope)
        {
            switch (expr)
            {
                case NumberExpr n:
                    // literals too big for int (like 0x80000000) are u32, so math on them is unsigned;
                    // past 32 bits they're i64
                    expr.Type = n.Unsigned64 ? PhiType.U64
                              : n.Value > uint.MaxValue || n.Value < int.MinValue ? PhiType.I64
                              : n.Value > int.MaxValue ? PhiType.U32 : PhiType.Int;
                    break;

                case BoolExpr:
                    expr.Type = PhiType.Bool;
                    break;

                case EmptyExpr:
                    // only meaningful next to an object: x is empty, x.next is not empty
                    expr.Type = PhiType.U32;
                    break;

                case StringExpr:
                    expr.Type = PhiType.Str;
                    break;

                case DecimalExpr:
                    if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                    {
                        Error(expr.Span, "numbers with a point need 32-bit code (a Kernel or a Program)");
                        expr.Type = PhiType.Error;
                    }
                    else expr.Type = PhiType.F64;
                    break;

                case NameExpr name:
                {
                    Symbol? symbol = Lookup(name.Name, scope);

                    // (OS.GetTicks) or (c.Area): a call with no arguments, when no variable has the name
                    if (symbol == null && name.InParens && (ResolveCallee(name.Name, scope) != null || IsStructMethodName(name.Name, scope) || IsVecMethodName(name.Name, scope)))
                    {
                        name.Call = new CallExpr { Callee = name.Name, CalleeSpan = name.Span, Span = name.Span };
                        BindCallExpr(name.Call, scope);
                        name.Type = name.Call.Type;
                        break;
                    }

                    PhiType type = symbol switch
                    {
                        VariableSymbol v => v.Type,
                        ConstantSymbol k => k.Type,
                        FloatConstantSymbol k => k.Type,
                        LengthSymbol => PhiType.Int,   // (an array parameter's too)
                        FieldPathSymbol f => f.Type,
                        SelfFieldSymbol s => s.Type,
                        PathSymbol p => p.Type,
                        _ => PhiType.Error,
                    };

                    // (next): a method variable that takes nothing is called, like (Name)
                    if (name.InParens && CalledInParens(type))
                    {
                        name.Call = new CallExpr { Callee = name.Name, CalleeSpan = name.Span, Span = name.Span };
                        BindCallExpr(name.Call, scope);
                        name.Type = name.Call.Type;
                        break;
                    }

                    name.Symbol = symbol;
                    name.Type = type;
                    if (symbol != null) WarnOtherClass(name.Name, name.Span, scope);
                    if (symbol == null) Error(name.Span, MethodHint(name.Name, "", scope) ?? DescribeMissing(name.Name, scope));
                    break;
                }

                case IndexExpr index:
                    BindIndex(index, scope);
                    // (table:i), a method that takes nothing, reads as a call, as (next) and (h.get)
                    // are: but an element isn't called, and its address came out as the number
                    if (index.InParens && CalledInParens(index.Type))
                    {
                        Error(index.Span, $"'({SourceText(index)})' is the method, not a call of it: a method that takes nothing is called from a variable or a field ((next), (h.get)), "
                            + "so put this one in a variable and call that, or leave the parentheses out to mean the method itself");
                        index.Type = PhiType.Error;
                    }
                    // (a character is checked against its text's room, which is read as well)
                    if (index.Target.Type is { IsString: true, IsArray: false }) SettleIn(index, index.Target, scope);
                    break;

                case MemberExpr member:
                {
                    BindExpr(member.Target, scope);
                    // (a row's length is its cells')
                    if (member.Member != RowCells) member.Target = Cells(member.Target, scope);
                    PhiType t = member.Target.Type;
                    if (t.IsError) { member.Type = PhiType.Error; break; }

                    // r.tag, r a ref: a field of the object it refers to, (r.Live).tag
                    if (IsRefCell(t) && !member.OfRef)
                    {
                        member.Target = ThroughRef(member.Target, scope);
                        t = member.Target.Type;
                        if (t.IsError) { member.Type = PhiType.Error; break; }
                    }

                    // through a pointer to a struct as well: ptrs:i.x is ptrs:i:0.x
                    StructSymbol? fields = FieldsOf(t);
                    FieldSymbol? field = fields?.Find(member.Member);

                    // (shapes:i.Area): the struct's method, with no arguments
                    if (field == null && member.InParens && fields != null && HasMethod(fields, member.Member, scope))
                    {
                        member.Call = new CallExpr { Callee = member.Member, CalleeSpan = member.MemberSpan, Span = member.Span, CalleeTarget = member };
                        BindCallExpr(member.Call, scope);
                        member.Type = member.Call.Type;
                        break;
                    }

                    // v.len: its lanes; (v.Sum), (rows:i.Min: b): its own methods
                    if (t.IsVec)
                    {
                        if (member.Member == "len")
                        {
                            member.Count = t.Lanes;
                            member.Type = PhiType.Int;
                            break;
                        }
                        if (member.InParens && VecMethodNames.Contains(member.Member))
                        {
                            member.Call = new CallExpr { Callee = member.Member, CalleeSpan = member.MemberSpan, Span = member.Span, CalleeTarget = member };
                            BindCallExpr(member.Call, scope);
                            member.Type = member.Call.Type;
                            break;
                        }
                        Error(member.MemberSpan, VecMethodNames.Contains(member.Member)
                            ? $"{member.Member} is {A(t)}'s method: call it in parentheses, ({Describe(member.Target)}.{member.Member}{(VecMethodTakes(member.Member) > 0 ? ": ..." : "")})"
                            : $"{A(t)} has .len (its lanes) and its methods ({string.Join(", ", VecMethodNames.Order(StringComparer.Ordinal))}), and no '{member.Member}'");
                        member.Type = PhiType.Error;
                        break;
                    }

                    // list:0.name.len: a text field's length is measured, and its max is known
                    // names:i.len: the length of an element's text, measured
                    if (field == null && t.IsString && !t.IsInlineText && member.Member == "len")
                    {
                        member.TextLength = true;
                        member.Type = PhiType.Int;
                        break;
                    }
                    if (field == null && t.IsHeapText && member.Member == "max")
                    {
                        member.Count = StrMax;
                        member.Type = PhiType.Int;
                        break;
                    }

                    if (field == null && t.IsInlineText && member.Member is "len" or "max")
                    {
                        if (member.Member == "len") member.TextLength = true;
                        else member.Count = t.Room - 1;
                        member.Type = PhiType.Int;
                        break;
                    }

                    // list:0.name.len: an array field's length (and max) is known when built
                    if (field == null && t.Open && member.Member == "max")
                    {
                        Error(member.MemberSpan, "the room in an array field without a size is read by name (like board.scores.max), not through an element or a call; .len works on either");
                        member.Type = PhiType.Error;
                        break;
                    }
                    if (field == null && t.IsArray && member.Member is "len" or "max")
                    {
                        if ((t.Filled || t.Open) && member.Member == "len") member.FilledLength = true;
                        else member.Count = t.Length;
                        member.Type = PhiType.Int;
                        break;
                    }

                    if (field == null)
                    {
                        Error(member.MemberSpan, fields != null ? $"{fields.Name} has no field '{member.Member}'" : $"{A(t)} has no fields");
                        member.Type = PhiType.Error;
                        break;
                    }

                    // (apps:id.closing): a method field that takes nothing is called too
                    if (member.InParens && CalledInParens(field.Type))
                    {
                        var place = new MemberExpr { Target = member.Target, Member = member.Member, MemberSpan = member.MemberSpan, Span = member.Span };
                        member.Call = new CallExpr { Callee = member.Member, CalleeSpan = member.MemberSpan, Span = member.Span, CalleeTarget = place };
                        BindCallExpr(member.Call, scope);
                        member.Type = member.Call.Type;
                        break;
                    }

                    member.Field = field;
                    member.Type = field.Type;
                    break;
                }

                case AddrExpr addr:
                    BindAddr(addr, scope);
                    // addr r, written: where the ref is kept, which is never what's meant (a struct
                    // method's self, SelfArgument, is one addr of a ref, and doesn't come here; a ref
                    // given where a parameter borrows one is the other, and does when what it's
                    // in is bound again: while each x in (Pick: r).list)
                    if (IsRefCell(addr.Operand.Type) && !addr.Borrows)
                    {
                        string what = Describe(addr.Operand);
                        Error(addr.Span, $"'{what}' is a ref, and addr {what} would be where the ref is kept, not its object: "
                            + $"a method that takes a ptr<{RefersTo(addr.Operand.Type)!.Name}> is given {what} itself (its object's address while it's there, 0 once it's gone)");
                        addr.Type = PhiType.Error;
                    }
                    break;

                case NewExpr n:
                    BindNew(n, scope);
                    break;

                case SizeofExpr size:
                    BindSizeof(size, scope);
                    break;

                case HasExpr has:
                    BindHas(has, scope);
                    break;

                case TextExpr text:
                    // each value written in as text, as s is a b c; does
                    text.Type = PhiType.Str;
                    for (int i = 0; i < text.Parts.Count; i++)
                    {
                        Expr part = text.Parts[i];
                        BindExpr(part, scope);
                        text.Parts[i] = part = ErrorMessage(part, scope);
                        KeepTextPointer(part);
                        if (part.Type.IsError) continue;
                        if (part.Type.IsArray && part.Type.Element == PhiType.U8 && part is NameExpr or MemberExpr)
                            Error(part.Span, $"can't write a u8 array into a str; for the text in it (up to a zero byte), write addr {Describe(part)}");
                        else if (!part.Type.IsNumeric && !part.Type.IsWide && !part.Type.IsFloat && !part.Type.IsString)
                            Error(part.Span, $"can't write {A(part.Type)} into a str; write one element or field at a time");
                    }
                    break;

                case ThrowsExpr throws:
                {
                    throws.Type = PhiType.Bool;
                    if (scope.Unit is UnitKind.Boot or UnitKind.Os)
                        Error(throws.Span, "catching errors needs 32-bit code (a Kernel or a Program)");
                    // the callee first, without the call's target: a method that says which
                    // answers mean it failed gets its answer looked at inside the guard
                    List<Stmt> outside = settled;
                    settled = new();
                    CallStmt guarded = throws.Call;
                    Expr? target = guarded.ResultTarget;
                    guarded.ResultTarget = null;
                    BindCall(guarded, scope);
                    if (FailsOf(guarded.Resolved) is FailTest fails && throws.Answer?.Symbol is VariableSymbol answer)
                        GuardAnswer(throws, target, fails, answer, scope);
                    else if (target != null)
                    {
                        guarded.ResultTarget = target;
                        BindExpr(target, scope);
                        if (target.Type.IsArray || target.Type.IsString) Settle(target, scope);
                        CheckCallResult(guarded, guarded.Resolved);
                        // a whole number going into another type: the answer first, then into the
                        // target as any value goes (after the call, inside the guard)
                        if (CallAnswerType(guarded) is PhiType result && Converts(target, result) && throws.Answer?.Symbol is VariableSymbol kept)
                        {
                            kept.Type = result;
                            guarded.ResultTarget = new NameExpr { Name = kept.Name, Span = guarded.Span };
                            BindExpr(guarded.ResultTarget, scope);
                            var into = new AssignStmt { Target = target, Op = AssignOp.Set, Value = new NameExpr { Name = kept.Name, Span = guarded.Span }, Span = guarded.Span };
                            throws.After.Add(BindStatement(into, scope, classLevel: false));
                        }
                    }
                    throws.Before.AddRange(settled);
                    settled = outside;
                    break;
                }

                case IsTypeExpr test:
                {
                    if (!boundSubjects.Remove(test.Value)) BindExpr(test.Value, scope);
                    test.Type = PhiType.Bool;
                    test.Struct = TypeTested(test.Value, test.TypeName, test.TypeSpan);
                    if (!test.Declares)
                        Error(test.Span, $"is {test.TypeName} {test.Name} names what it finds, so it's an if's whole condition: if {Describe(test.Value)} is {test.TypeName} {test.Name}");
                    else if (test.Struct != null && HeapMethod("Heap.Alloc", test.Span, scope, "an interface") == null)
                        test.Struct = null;
                    break;
                }

                case AtomicExpr atomic:
                {
                    Expr value = atomic.Value;
                    Expr? expected = atomic.Expected;
                    BindAtomic(atomic.Target, ref value, ref expected, amount: false, atomic.Span, scope);
                    atomic.Value = value;
                    atomic.Expected = expected!;
                    atomic.Type = PhiType.Bool;
                    break;
                }

                case CallExpr call:
                    BindCallExpr(call, scope);
                    break;

                case CheckedNumberExpr:
                    break;      // (made by the binder, so already bound)

                case CastExpr { TargetType.Name: "ref" } made:
                    // (where a ref takes it, BindRefAssign has read it already)
                    BindExpr(made.Operand, scope);
                    made.Type = PhiType.Error;
                    if (made.Operand.Type.IsError) break;
                    // (a ref given with `as ref` to a method that takes one)
                    if (IsRefCell(made.Operand.Type))
                        Error(made.Span, $"'{Describe(made.Operand)}' is a ref already: leave 'as ref' out, and it's given as it is");
                    else
                        Error(made.Span, "'as ref' makes a reference for a ref to hold, so it goes where one is set (parent is root as ref;  ref Node walk: list as ref;) "
                            + "or given to a method by a call that's a statement (call Adopt: child as ref;). Anywhere else, set a ref variable first and use that");
                    break;

                case CastExpr cast:
                {
                    BindExpr(cast.Operand, scope);
                    PhiType to = ResolveType(cast.TargetType, scope, allowStr: false);
                    cast.Type = PhiType.Error;
                    if (cast.Operand.Type.IsError || to.IsError) break;
                    if (cast.Operand.Type.IsVec || to.IsVec)
                    {
                        if (VecCastError(cast.Operand.Type, to) is string why) Error(cast.Span, why);
                        else cast.Type = to;
                        break;
                    }

                    // numbers, pointers and method addresses become each other; nothing else does
                    // (an i64 or u64 to 32 bits keeps the low half)
                    bool from = cast.Operand.Type.IsNumeric || cast.Operand.Type.IsMethod || cast.Operand.Type.IsWide || cast.Operand.Type.IsFloat;
                    if (!from || !(to.IsNumeric || to.IsMethod || to.IsWide || to.IsFloat) || (to.IsMethod && cast.Operand.Type.IsFloat))
                    {
                        Error(cast.Span, $"{A(cast.Operand.Type)} can't be used as {A(to)}; only numbers, pointers and methods can");
                        break;
                    }
                    cast.Type = to;
                    if (to == PhiType.Bool) cast.Operand = Truth(cast.Operand);
                    break;
                }

                case PointerViewExpr view:
                {
                    BindExpr(view.Pointer, scope);
                    BindExpr(view.Count, scope);
                    PhiType element = ResolveType(view.ElementType, scope, allowStr: false);
                    view.Type = PhiType.Error;
                    if (view.Pointer.Type.IsError || view.Count.Type.IsError || element.IsError) break;
                    if (!view.Pointer.Type.IsPointer && view.Pointer is not AddrExpr && !PointerMath(view.Pointer))
                    {
                        Error(view.Pointer.Span, $"`as {element}[count]` makes an array from a pointer, and this is {A(view.Pointer.Type)}");
                        break;
                    }
                    // (a negative count is an error when it runs, as for a new array's size)
                    view.Count = ConvertChecked(view.Count, PhiType.U32, "the count");
                    view.Type = element.OpenOf();
                    break;
                }

                case InExpr input:
                    if (scope.Unit == UnitKind.Program)
                        Error(input.Span, "user programs can't use ports; only the kernel can talk to hardware");
                    BindExpr(input.Port, scope);
                    input.Port = Convert(input.Port, PhiType.U16, "the port");
                    input.Type = input.Size switch { 1 => PhiType.U8, 2 => PhiType.U16, _ => PhiType.U32 };
                    break;

                case UnaryExpr unary when IsWideOperand(unary.Operand, scope):
                    unary.Type = unary.Op == UnaryOp.Not ? PhiType.Bool : unary.Operand.Type;
                    // -x of a u64: no type holds every answer (as C# says too), unless x is known to be 0
                    if (unary.Op == UnaryOp.Negate && unary.Operand.Type.Kind == TypeKind.U64 && ValueRange(unary.Operand).high > 0)
                        Error(unary.Span, $"-{Written(unary.Operand)} is below 0, which a u64 never is, and an i64 doesn't hold every u64: " +
                                          $"write -({Written(unary.Operand)} as i64) if it's never past 9223372036854775807");
                    break;

                case UnaryExpr unary when unary.Operand.Type.IsVec:
                    // -v and ~v work on every lane (~ on its bits, as & | ^ do, for masks too)
                    if (unary.Op == UnaryOp.Not)
                    {
                        Error(unary.Span, $"not is for a bln, and this is {A(unary.Operand.Type)}; (v.Equal: 0) gives a mask of the lanes that are 0, and ~ turns every bit over");
                        unary.Type = PhiType.Error;
                    }
                    else unary.Type = unary.Operand.Type;
                    break;

                case UnaryExpr unary when unary.Operand.Type.IsFloat:
                    if (unary.Op == UnaryOp.BitNot) Error(unary.Span, "~ works on whole numbers, and this is " + A(unary.Operand.Type));
                    unary.Type = unary.Op == UnaryOp.Not ? PhiType.Bool : unary.Operand.Type;
                    break;

                // -x of a u32 is an i64, which holds every answer (as in C#), unless x is known to fit an int
                // (16-bit code has no i64s: there it's an int, as before)
                case UnaryExpr { Op: UnaryOp.Negate } unary when unary.Operand.Type.Kind == TypeKind.U32 && !unary.Operand.Type.IsPointer
                                                               && scope.Unit is not (UnitKind.Boot or UnitKind.Os)
                                                               && ValueRange(unary.Operand).high > int.MaxValue:
                    unary.Operand = Recast(unary.Operand, PhiType.I64);
                    unary.Type = PhiType.I64;
                    break;

                case UnaryExpr unary:     // (the first case bound its operand: once, as a call on an object adds the object to its arguments)
                    unary.Operand = Convert(unary.Operand, PhiType.Int, unary.Op switch
                    {
                        UnaryOp.Negate => "'-'",
                        UnaryOp.BitNot => "'~'",
                        _ => "'not'",
                    });
                    unary.Type = unary.Op switch
                    {
                        UnaryOp.Not => PhiType.Bool,
                        UnaryOp.BitNot => unary.Operand.Type.IsUnsigned32 ? PhiType.U32 : PhiType.I32,
                        _ => PhiType.Int,
                    };
                    break;

                case BinaryExpr binary:
                    BindBinary(binary, scope);
                    break;

                // (only an if's whole condition, which the parser makes other statements of; one
                // anywhere else was said there, and is nothing here)
                case HasWhenExpr:
                    expr.Type = PhiType.Error;
                    break;

                default:
                    throw new InvalidOperationException($"unexpected expression {expr.GetType().Name}");
            }
        }

        IndexExpr? indexOuter;

        void BindIndex(IndexExpr index, Scope scope)
        {
            // if Ok: 3  reads as an element of Ok; it was meant as a call
            if (index.Target is NameExpr { InParens: false } callee && Lookup(callee.Name, scope) == null
                && MethodHint(callee.Name, ": " + SourceText(index.Index), scope) is string hint)
            {
                Error(callee.Span, hint);
                index.Type = PhiType.Error;
                return;
            }

            // (xc:best:0 is (xc:best):0; this one's outer index, if it's the target of one, for saying so)
            IndexExpr? outer = indexOuter;
            indexOuter = index.Target is IndexExpr ? index : null;
            BindExpr(index.Target, scope);
            indexOuter = null;
            index.Target = Cells(index.Target, scope);   // table:r:c is a cell of the row table:r
            BindExpr(index.Index, scope);
            PhiType t = index.Target.Type;

            if (t.IsError || index.Index.Type.IsError) { index.Type = PhiType.Error; return; }

            // an index that is itself something to index: xc:best:0 written for xc:(best:0)
            PhiType it = index.Index.Type;
            if (it.IsArray || it.IsString || it.IsPointer || it.IsVec)
            {
                string by = Written(index.Index);
                Error(index.Index.Span, outer != null
                    ? $"an index needs a number, but '{by}' is {A(it)}: a:b:c is (a:b):c, so to index with one of {by}'s elements, write {Written(index.Target)}:({by}:{SourceText(outer.Index).Trim()})"
                    : $"an index needs a number, but '{by}' is {A(it)}; to index with one of its elements, write {Written(index.Target)}:({by}:N)");
                index.Type = PhiType.Error;
                return;
            }

            index.Index = Convert(index.Index, PhiType.Int, "an index");

            long? constant = ConstantFolder.Evaluate(index.Index);
            int? limit = null;

            if (t.IsArray)
            {
                index.Type = t.Element;
                limit = t.Open ? null : t.Length;   // an array parameter's is checked when it runs
            }
            else if (t.IsString)
            {
                index.Type = PhiType.Chr; // one character
                limit = CapacityOf(index.Target);
            }
            else if (t.IsPointer)
            {
                index.Type = t.Pointee!; // no limit: a pointer can point anywhere
            }
            else if (t.IsVec)
            {
                index.Type = t.Lane!;    // one lane, checked as an array's element is
                limit = t.Lanes;
            }
            else
            {
                Error(index.Span, $"'{Describe(index.Target)}' is {A(t)}, which can't be indexed");
                index.Type = PhiType.Error;
                return;
            }

            if (limit != null && constant != null)
            {
                // a constant index is checked now instead of when the program runs
                if (constant < 0 || constant >= limit)
                    Error(index.Index.Span, $"index {constant} is outside '{Describe(index.Target)}', which has {(t.Filled ? "room for " : "")}{limit} {(t.IsString ? "bytes" : t.IsVec ? "lanes here" : "elements")}");
                return;
            }

            if (unsafeDepth == 0) index.CheckLimit = limit;
            // (every value it can have in range: no check when it runs)
            if (unsafeDepth == 0 && limit is int most && WholeNumber(index.Index.Type)
                && ValueRange(index.Index) is var (least, greatest) && least >= 0 && greatest < most)
                index.Proved = true;
            // (a character of a str, at a counter its loop keeps below the str's length: BelowLength)
            if (unsafeDepth == 0 && t.IsString && !t.IsArray
                && index.Index is NameExpr { Call: null, Symbol: VariableSymbol at } && index.Target is NameExpr { Call: null, Symbol: VariableSymbol of }
                && counterBelowLengths.Any(c => c.Counter == at && c.Of == of))
                index.Proved = true;

            // a character of the text a call gives, (Name):i: checked against the room its
            // result has, which isn't known until every method is bound (CheckResultIndexes)
            if (t.IsString && limit == null && unsafeDepth == 0
                && (index.Target switch { NameExpr { Call: CallExpr c } => c, MemberExpr { Call: CallExpr c } => c, CallExpr c => c, _ => null })
                    is CallExpr gives)
                resultIndexes.Add((index, gives, constant, file));
        }

        /// <summary>The indexes of a call's text, each with the method called, the index if it's a number known now, and its file.</summary>
        readonly List<(IndexExpr Index, CallExpr Gives, long? Constant, SourceFile File)> resultIndexes = new();

        /// <summary>
        /// (Name):i is checked as word:i is, against the room the text has: when the program is
        /// built for an index that's a number, and when it runs for any other.
        /// </summary>
        void CheckResultIndexes()
        {
            foreach (var (index, call, constant, inFile) in resultIndexes)
            {
                // (what a method gives may not be known until all of them are bound)
                if (call.Resolved is not MethodSymbol { ReturnType.IsString: true } gives) continue;
                int room = gives.ResultCapacity;
                if (room <= 0) continue;
                if (constant == null) index.CheckLimit = room;
                else if (constant < 0 || constant >= room)
                    diagnostics.Error(inFile, index.Index.Span, $"index {constant} is outside what {gives.Decl.Name} gives, which has room for {room} bytes");
            }
        }

        /// <summary>Bytes a str expression has room for, when known.</summary>
        static int? CapacityOf(Expr str) => str switch
        {
            _ when str.Type.IsInlineText => str.Type.Room,
            NameExpr { Symbol: VariableSymbol { Grows: true } } => null,   // checked against its room when it runs
            NameExpr { Symbol: VariableSymbol v } => v.Capacity,
            IndexExpr { Target: NameExpr { Symbol: VariableSymbol { GrowingElements: true } } } => null,   // checked against its room
            IndexExpr { Target.Type: { Open: true, TextTable: true } } => null,   // (a list's, or a parameter's: the same)
            IndexExpr { Target: NameExpr { Symbol: VariableSymbol v } } => v.Capacity, // an element of a str array
            _ => null,
        };

        /// <summary>new T / new T[count]: ask the heap (lib/phi/memory/heap.phi) for zeroed memory.</summary>
        void BindNew(NewExpr n, Scope scope)
        {
            n.Type = PhiType.Error;
            PhiType element = ResolveType(n.ElementType, scope, allowStr: false);

            Expr? count = null;
            if (n.Count != null)
            {
                BindExpr(n.Count, scope);
                count = ConvertChecked(n.Count, PhiType.U32, "the number of elements");
                n.Count = count;
            }

            n.Allocator = HeapMethod("Heap.Alloc", n.Span, scope, "new");
            if (element.IsError || n.Allocator == null) return;

            var size = new NumberExpr { Value = element.ElementSize, Span = n.Span, Type = PhiType.U32 };
            n.Bytes = count == null
                ? size
                : new BinaryExpr { Op = BinaryOp.Multiply, Left = count, Right = size, Span = n.Span, Type = PhiType.U32 };
            // count * size past what a u32 holds would be its low bits, a block too small for count
            // elements: the heap's ArrayBytes gives what no heap has instead, so new gives 0 (a heap of
            // a program's own without it keeps the multiply)
            if (count != null && element.ElementSize > 1 && !(Known(count) is Int128 written && written * element.ElementSize <= uint.MaxValue)
                && methodsByFullName.TryGetValue((scope.Unit, "Heap.ArrayBytes"), out MethodSymbol? bytes))
            {
                var call = new CallExpr { Callee = "Heap.ArrayBytes", CalleeSpan = n.Span, Span = n.Span, Resolved = bytes, Type = PhiType.U32 };
                call.Arguments.Add(count);
                call.Arguments.Add(size);
                n.Bytes = call;
            }
            if (element.IsStruct && element.Struct is { Typed: true, IsInterface: false }) n.Typed = element.Struct;
            n.Type = PhiType.PointerTo(element);
        }

        /// <summary>
        /// Where the heap's block of an object starts, given where the object is: the same place,
        /// or for a struct that has an interface (and an interface's own), the word before it,
        /// which says what the object is. What the heap is asked about an object is asked of its block.
        /// </summary>
        static Expr BlockOf(Expr at)
        {
            if (at.Type is not { IsPointer: true, Pointee: { IsStruct: true, Struct: StructSymbol s } } || !(s.Typed || s.IsInterface)) return at;
            PhiType bytes = PhiType.PointerTo(PhiType.U8);
            return new BinaryExpr
            {
                Op = BinaryOp.Subtract, Span = at.Span, Type = bytes,
                Left = new CastExpr { Operand = at, TargetType = new TypeRef { Name = "ptr", Span = at.Span }, Span = at.Span, Type = bytes },
                Right = new NumberExpr { Value = PhiType.AddressSize, Span = at.Span, Type = PhiType.Int },
            };
        }

        MethodSymbol? HeapMethod(string name, Span span, Scope scope, string what)
        {
            if (scope.Unit is not (UnitKind.Kernel or UnitKind.Program))
            {
                Error(span, $"{what} needs a heap, which only 32-bit kernels (phi.Name:Kernel) and user programs have");
                return null;
            }
            if (methodsByFullName.TryGetValue((scope.Unit, name), out MethodSymbol? m)) return m;
            Error(span, $"{what} needs {name}; add use {(scope.Unit == UnitKind.Program ? "memory.program_heap" : "memory.heap")};");
            return null;
        }

        /// <summary>
        /// addr foreign Name: where outside code (a window system, say) can call a method, the
        /// way it calls things. The generator makes that entry; each value and what it gives go
        /// in a register, as with an outside function. In a :Windows or :MacOS module, for now.
        /// </summary>
        void BindForeignAddr(AddrExpr addr, Scope scope)
        {
            addr.Type = PhiType.PointerTo(PhiType.U8);
            if (addr.Operand is not NameExpr name || Lookup(name.Name, scope) != null || ResolveCallee(name.Name, scope) is not MethodSymbol m || m.Unit != scope.Unit)
            {
                Error(addr.Operand.Span, "addr foreign takes a method, for outside code to call");
                addr.Type = PhiType.Error;
                return;
            }
            name.Type = PhiType.Void;
            if (scope.Class.Base is not ("Windows" or "MacOS") && !CallsC(host))
                Error(addr.Span, $"addr foreign {m.Decl.Name} is for outside code to call, which it does in Windows, macOS and 64-bit Linux programs (for now), not {host.Name()}'s");
            for (int i = 0; i < m.Parameters.Count; i++)
                if (OutsideTypeProblem(m.Parameters[i].Type) is string problem)
                    Error(addr.Span, $"{m.Decl.Name}'s '{m.Parameters[i].Name}' is {problem}");
            PhiType result = ReturnTypeOf(m);
            if (result.Kind != TypeKind.Void && OutsideTypeProblem(result) is string gives)
                Error(addr.Span, $"what {m.Decl.Name} gives is {gives}");
            bool c = scope.Class.Base is not ("Windows" or "MacOS");
            addr.CodeLabel = ForeignEntry(m, c);
            if (!units[scope.Unit].ForeignEntries.Contains(m)) units[scope.Unit].ForeignEntries.Add(m);
            (c ? units[scope.Unit].ForeignC : units[scope.Unit].ForeignSystem).Add(m);
        }

        /// <summary>The label of the entry outside code calls a method through.</summary>
        public static string ForeignEntry(MethodSymbol m, bool c = false) => (c ? "phi_foreign_c_" : "phi_foreign_") + m.Label;

        void BindAddr(AddrExpr addr, Scope scope)
        {
            addr.Type = PhiType.U32;

            if (addr.Foreign)
            {
                BindForeignAddr(addr, scope);
                return;
            }

            // addr Method: the address of code, for interrupt handlers
            if (addr.Operand is NameExpr name && Lookup(name.Name, scope) == null)
            {
                object? callee = ResolveCallee(name.Name, scope);
                switch (callee)
                {
                    case MethodSymbol m when m.Unit == scope.Unit:
                        addr.CodeLabel = m.Label;
                        addr.Method = m;
                        name.Type = PhiType.Void;
                        // an interrupt handler ends with iret, so it can't be called like a method
                        if (!m.IsInterruptHandler) addr.Type = PhiType.MethodOf(SignatureOf(m));
                        return;
                    case RawBlockDecl { Language: "asm" or "x64" or "arm" } raw:
                        UseRawBlock(units[scope.Unit], raw);
                        addr.CodeLabel = raw.Name;
                        name.Type = PhiType.Void;
                        return;
                    case MissingBlock missing:
                        Error(name.Span, missing.Why);
                        addr.Type = PhiType.Error;
                        return;
                }
            }

            BindExpr(addr.Operand, scope);
            if (addr.Operand.Type.IsError) return;

            bool place = addr.Operand switch
            {
                NameExpr { Symbol: VariableSymbol or FieldPathSymbol or SelfFieldSymbol or PathSymbol } => true,
                IndexExpr or MemberExpr => true,
                _ => false,
            };
            if (!place)
            {
                Error(addr.Operand.Span, "addr needs a variable, field, element or method");
                return;
            }

            // an object's address is the one it holds: addr pt is a ptr<Point> to pt's memory
            PhiType t = addr.Operand.Type;
            if (t.IsObject)
            {
                addr.OfObject = true;
                addr.Type = PhiType.PointerTo(PhiType.Of(t.Struct!));
                return;
            }

            addr.Type = t.IsString ? PhiType.PointerTo(PhiType.U8)
                      : t.IsArray && t.Kind == TypeKind.Str ? PhiType.PointerTo(PhiType.PointerTo(PhiType.U8)) // its table of pointers
                      : t.IsArray ? PhiType.PointerTo(t.Element)
                      : PhiType.PointerTo(t);
        }

        void BindSizeof(SizeofExpr size, Scope scope)
        {
            size.Type = PhiType.Int;
            PhiType t;
            VariableSymbol? variable = null;

            if (size.TypeName != null)
            {
                t = ResolveType(size.TypeName, scope, allowStr: true);
                if (size.Lanes)
                {
                    size.Value = t.IsVec ? t.Lanes : 0;
                    return;
                }
            }
            else if (size.Operand is NameExpr name && Lookup(name.Name, scope) == null
                     && (structs.TryGetValue(name.Name, out StructSymbol? s) || structAliases.TryGetValue(name.Name, out s)))
            {
                t = PhiType.Of(s);
            }
            else if (size.Operand is NameExpr enumName && Lookup(enumName.Name, scope) == null
                     && enums.TryGetValue(enumName.Name, out EnumSymbol? e))
            {
                t = PhiType.EnumOf(e);
            }
            else
            {
                BindExpr(size.Operand!, scope);
                t = size.Operand!.Type;
                if (size.Operand is NameExpr { Symbol: VariableSymbol v }) variable = v;
            }

            if (t.IsError) return;

            if (t.Kind == TypeKind.Str && t.Room > 0)
            {
                size.Value = t.ByteSize;   // text kept in place, or an array of it
                return;
            }
            if (t.IsHeapText)
            {
                Error(size.Span, "this is text that grows (a new str field), so its room isn't known when the program is built; use .max");
                return;
            }
            if ((t.IsStruct || t.IsObject) && t.Struct!.Fields.FirstOrDefault(f => f.Type.IsHeapText) is FieldSymbol grows)
            {
                Error(size.Span, $"{t.Struct.Name}'s {grows.Name} is text that grows, so {t.Struct.Name}'s bytes hold where it is, not the text, " +
                                 $"and can't be written or sent as they are; give it a size (str {grows.Name}: [200];) for that");
                return;
            }

            if (t.Kind == TypeKind.Str)
            {
                // a str's room is decided where it's declared
                if (variable is { TextRef: true })
                    Error(size.Span, $"'{variable.Name}' is the caller's str, so its room isn't known when the program is built; use {variable.Name}.max");
                else if (variable is { Grows: true })
                    Error(size.Span, $"'{variable.Name}' has no size, so it grows as it's written and its room isn't known when the program is built; " +
                                     $"give it one (str {variable.Name}: [40];) to pass it as a buffer, or build it with {variable.Name} is ... and {variable.Name}++ ...");
                else if (variable != null && !t.IsArray) size.Value = variable.Capacity;
                else if (t.IsInlineText) size.Value = t.Room;
                else Error(size.Span, "the size of a str depends on its declaration; use sizeof on a str variable");
                return;
            }

            if (t.Kind is TypeKind.Void) { Error(size.Span, "this has no size"); return; }
            if (t.IsObject) { size.Value = t.Struct!.Size; return; } // the object, not its address
            size.Value = t.ByteSize;
        }

        void BindBinary(BinaryExpr b, Scope scope)
        {
            BindExpr(b.Left, scope);
            BindExpr(b.Right, scope);

            if (b.Left.Type.IsError || b.Right.Type.IsError)
            {
                b.Type = PhiType.Error;
                return;
            }

            if (b.Left.Type.IsVec || b.Right.Type.IsVec)
            {
                BindVecBinary(b);
                return;
            }

            // a ref asked whether it exists, or compared with empty: the object it refers to, if
            // it's still there ((r.Live), a pointer that's 0 when it isn't)
            if (IsRefCell(b.Left.Type) && (b.Exists || b.Right is EmptyExpr))
            {
                b.Left = ThroughRef(b.Left, scope);
                if (b.Right is EmptyExpr) b.Right = new NumberExpr { Value = 0, Span = b.Right.Span, Type = PhiType.Int };
            }
            else if (IsRefCell(b.Right.Type) && b.Left is EmptyExpr)
            {
                b.Right = ThroughRef(b.Right, scope);
                b.Left = new NumberExpr { Value = 0, Span = b.Left.Span, Type = PhiType.Int };
            }
            if (b.Left.Type.IsError || b.Right.Type.IsError)
            {
                b.Type = PhiType.Error;
                return;
            }

            // x exists: what "there is one" means for what x is
            if (b.Exists)
            {
                PhiType t = b.Left.Type;
                if (t.IsObject)
                {
                    b.Op = BinaryOp.NotEqual;
                    b.Right = new EmptyExpr { Span = b.Right.Span };
                    BindExpr(b.Right, scope);
                }
                else if (t.IsPointer || t.IsMethod) b.Op = BinaryOp.NotEqual;      // (not 0)
                else if (!(t.IsWide && t.IsSigned || t.IsNumeric && t.IsSigned && !t.IsEnum))
                {
                    Error(b.Span, t.IsNumeric && !t.IsEnum && !t.IsChar && t.Kind != TypeKind.Bool
                        ? $"exists asks if a number isn't less than zero, and {A(t)} never is, so this is always true; compare it with what stands for none (like `is not 0`)"
                        : $"exists is for a number that's less than zero when there's none (an int: an index, a count), an object (not empty) or a pointer (not 0), and this is {A(t)}");
                    b.Type = PhiType.Bool;
                    return;
                }
            }

            // two whole arrays: their lengths and every element
            if (b.IsComparison && (b.Left.Type.IsArray || b.Right.Type.IsArray))
            {
                b.Type = PhiType.Bool;
                if (b.Op is not (BinaryOp.Equal or BinaryOp.NotEqual))
                    Error(b.Span, "arrays can only be compared with is / == and is not / !=");
                else if (CheckArrayPair(b.Left, b.Right, b.Span, "compared with"))
                {
                    b.ArrayCompare = true;
                    SettleIn(b, b.Left, scope);
                    SettleIn(b, b.Right, scope);
                }
                return;
            }

            // two objects (or structs) are compared by their values; empty is no object at all
            if (b.Left.Type.IsObject || b.Left.Type.IsStruct || b.Right.Type.IsObject || b.Right.Type.IsStruct
                || b.Left is EmptyExpr || b.Right is EmptyExpr)
            {
                BindObjectCompare(b, scope);
                return;
            }

            // two strings are compared as text; a one-character string next to a number
            // (like greeting:0 is 'h') is its character code instead
            if (b.IsComparison && b.Left.Type.IsString && b.Right.Type.IsString)
            {
                // (< and the rest put them in order a byte at a time, as C's strcmp does)
                b.Type = PhiType.Bool;
                return;
            }

            // an enum's values are only compared with values of the same enum
            if (b.IsComparison && (b.Left.Type.IsEnum || b.Right.Type.IsEnum) && b.Left.Type != b.Right.Type)
            {
                PhiType kind = b.Left.Type.IsEnum ? b.Left.Type : b.Right.Type;
                Error(b.Span, $"{A(kind)} is compared with {kind}'s own values (like {kind}.{kind.Enum!.Members[0].Name}), and this is " +
                              $"{A(b.Left.Type.IsEnum ? b.Right.Type : b.Left.Type)}; write `as {kind}` if that's meant");
            }

            // floating point: the other side becomes one too, and the wider of two kinds wins
            if ((b.Left.Type.IsFloat || b.Right.Type.IsFloat) && !b.IsLogical)
            {
                if (b.Op is BinaryOp.BitAnd or BinaryOp.BitOr or BinaryOp.BitXor or BinaryOp.ShiftLeft or BinaryOp.ShiftRight)
                {
                    Error(b.Span, $"this works on whole numbers; for a floating point number, write ({Describe(b.Left.Type.IsFloat ? b.Left : b.Right)} as int)");
                    b.Type = PhiType.Error;
                    return;
                }
                PhiType real = FloatType(b.Left.Type, b.Right.Type);
                b.Left = Convert(b.Left, real, "the left side");
                b.Right = Convert(b.Right, real, "the right side");
                b.Type = b.IsComparison ? PhiType.Bool : real;
                return;
            }

            // 64-bit: the other side is made 64 bits too (a shift's count stays a number)
            if ((b.Left.Type.IsWide || b.Right.Type.IsWide) && !b.IsLogical)
            {
                bool shift = b.Op is BinaryOp.ShiftLeft or BinaryOp.ShiftRight;
                PhiType wide = ArithmeticType(b.Left.Type, b.Right.Type);
                if (!shift && MixedSigns(b, 64, scope) is PhiType both) wide = both;
                if (shift && b.Right.Type.IsWide)
                    Error(b.Right.Span, $"a shift's count is a number of bits; write ({Describe(b.Right)} as int)");
                if (shift) ShiftCountFits(b, 64);
                b.Left = Convert(b.Left, shift ? b.Left.Type : wide, "the left side");
                if (!shift) b.Right = Convert(b.Right, wide, "the right side");
                b.Type = b.IsComparison ? PhiType.Bool : shift ? b.Left.Type : wide;
                if (!shift) ConstantFits(b, wide);
                return;
            }

            // 'é' is two bytes of text, so one byte of a str is never it
            foreach ((Expr literal, Expr other) in new[] { (b.Left, b.Right), (b.Right, b.Left) })
                if (b.IsComparison && literal is StringExpr { Value.Length: > 1, Character: int code } wide && other.Type is { IsNumeric: true, ElementSize: 1 })
                    Error(literal.Span, $"'{wide.Shown}' is {wide.Value.Length} bytes of text (it's past ASCII), and this compares it with {A(other.Type)}, one byte, which is never it; " +
                                        $"compare a whole character's number (Utf8.At gives it, and '{wide.Shown}' is {code}), or look for the text with has");

            // (math on a pointer keeps all of it: only where the answer goes can cut it)
            if (!b.Left.Type.IsPointer && !PointerMath(b.Left)) b.Left = Convert(b.Left, PhiType.Int, "the left side");
            if (!b.Right.Type.IsPointer && !PointerMath(b.Right)) b.Right = Convert(b.Right, PhiType.Int, "the right side");
            if (!b.IsLogical && b.Op is not (BinaryOp.ShiftLeft or BinaryOp.ShiftRight) && MixedSigns(b, 32, scope) is PhiType wider)
            {
                // an int and a u32 that the compiler can't see share a type: both as i64s, which hold either
                b.Left = Recast(b.Left, wider, sameValue: true);
                b.Right = Recast(b.Right, wider, sameValue: true);
                b.Type = b.IsComparison ? PhiType.Bool : wider;
                if (!b.IsComparison) mixedSums.Add(b);
                ConstantFits(b, wider);
                return;
            }
            b.Type = b.IsComparison || b.IsLogical ? PhiType.Bool : ArithmeticType(b.Left.Type, b.Right.Type);
            if (!b.IsComparison && !b.IsLogical) ConstantFits(b, b.Type);
            if (b.Op is BinaryOp.ShiftLeft or BinaryOp.ShiftRight && !b.Type.IsPointer) ShiftCountFits(b, 32);
        }

        /// <summary>
        /// A shift by a written count as wide as what's shifted, or wider (1 &lt;&lt; 42 in an int), or
        /// below 0: the machine takes the count's low bits, so it isn't what was written.
        /// </summary>
        void ShiftCountFits(BinaryExpr b, int bits)
        {
            if (ConstantFolder.Evaluate(b.Right) is not long count) return;
            if (count >= 0 && count < bits) return;
            string what = bits == 64 ? $"{A(b.Left.Type)}, 64 bits" : $"{A(b.Type)}, 32 bits";
            string hint = bits == 32 && count < 64 ? $"; to shift in 64 bits, make the value one first: ({WrittenAs(b.Left, "u64")}) << {count}" : "";
            Error(b.Right.Span, $"a shift by {count} of {what}: a count must be 0 to {bits - 1}{hint}");
        }

        /// <summary>a is b on objects: equal when their values are (following new fields); x is empty: no object.</summary>
        void BindObjectCompare(BinaryExpr b, Scope scope)
        {
            b.Type = PhiType.Bool;
            if (b.Op is not (BinaryOp.Equal or BinaryOp.NotEqual))
            {
                // (count + 1 with count a struct isn't a comparison at all)
                Expr whole = b.Left.Type.IsObject || b.Left.Type.IsStruct ? b.Left : b.Right;
                Error(b.Span, b.IsComparison ? "objects can only be compared with is / == and is not / !="
                    : $"this works on numbers, and '{Describe(whole)}' is {A(whole.Type)}{(IsRefCell(whole.Type) ? ": a field of what it refers to is written after a dot" : "")}");
                return;
            }

            Expr? empty = b.Left is EmptyExpr ? b.Left : b.Right is EmptyExpr ? b.Right : null;
            if (empty != null)
            {
                Expr other = empty == b.Left ? b.Right : b.Left;
                if (other is EmptyExpr || !other.Type.IsObject)
                    Error(other.Span, $"only an object can be empty, and this is {A(other.Type)}");
                else
                    b.ObjectCompare = other.Type.Struct;
                return;
            }

            static bool IsObjectValue(Expr e) => (e.Type.IsObject || e.Type.IsStruct) && e is NameExpr or IndexExpr or MemberExpr;
            if (!IsObjectValue(b.Left) || !IsObjectValue(b.Right) || !RefFits(b.Left.Type.Struct, b.Right.Type.Struct) && !RefFits(b.Right.Type.Struct, b.Left.Type.Struct))
            {
                Error(b.Span, $"{A(b.Left.Type)} can't be compared with {A(b.Right.Type)}");
                return;
            }
            if (scope.Unit is UnitKind.Boot or UnitKind.Os)
            {
                Error(b.Span, "comparing whole structs needs 32-bit code (a Kernel or a Program); compare their fields");
                return;
            }
            b.ObjectCompare = b.Left.Type.Struct;
        }

        /// <summary>
        /// Checks that a value fits where it's going. A one-character string like 'w' becomes
        /// its character code wherever a number is expected. Numbers of any size convert to
        /// each other (larger values are cut to fit when stored).
        /// </summary>
        /// <summary>
        /// In 64-bit code a pointer is 64 bits and an int 32, so a pointer put in a number loses
        /// its top half, and a number put in a pointer never had one, with nothing said. `as`
        /// says it's meant; a constant (0, say, or an address) goes in a pointer whole. A pointer
        /// losing its top half is an error: it works until the program's memory is above 4 GB.
        /// </summary>
        void WarnPointerWidth(Expr e, PhiType from, PhiType to, string what)
        {
            if (!host.Is64() || !from.IsNumeric || !to.IsNumeric) return;
            bool fromPointer = from.IsPointer || PointerMath(e);
            if (fromPointer == to.IsPointer) return;
            if (fromPointer)
                Error(e.Span, to == PhiType.Bool ? $"{what} is {A(to)}, and this is a pointer; write `as bln` for whether it isn't 0"
                    : $"{what} is {A(to)}, which keeps only 32 bits of this pointer in 64-bit code; write `as {to}` if that's meant");
            else if (ConstantFolder.Evaluate(e) == null)
                diagnostics.Warning(file, e.Span, $"{what} is {A(to)}, 64 bits in 64-bit code, and this is {A(from)}, so its top half is lost; write `as {to}` if that's meant");
        }

        /// <summary>p + n or p - n: a pointer moved, which keeps all of it. (p - q is how far apart they are: a number.)</summary>
        static bool PointerMath(Expr e) => e is BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract } b
            && (b.Left.Type.IsPointer || PointerMath(b.Left)) != (b.Right.Type.IsPointer || PointerMath(b.Right));

        /// <summary>
        /// A value going somewhere with a type of its own (a variable, a field, a parameter, a
        /// result), which is Convert plus a rule each way: a u32 going to an int comes out negative
        /// from 2 billion up, and that gets past the checks made on an int (`if n > 0`); a signed
        /// number going to a u32 comes out in the billions if it's negative, and a count of that is
        /// the end of whatever it's counting. Neither happens quietly: a constant that can't fit is
        /// an error here, and anything else that might not is checked when it runs, an error that
        /// `if call ... throws` can catch. `as int` and `as u32` keep the same bits and check nothing.
        /// </summary>
        /// <summary>
        /// A call with fewer arguments than its method has parameters fills them from the left, the
        /// rest taking their defaults; so one left out in the middle moves each after it up one. When
        /// an argument plainly isn't its parameter's kind (a u32 to an int, a pointer to a number, a
        /// floating point number to a whole one) and is just the next one's, that's the likely reason.
        /// </summary>
        void WarnArgumentLeftOut(MethodSymbol method, List<Expr> arguments, Span at)
        {
            int count = Math.Min(method.Parameters.Count, method.Decl.Parameters.Count);
            if (arguments.Count >= count) return;
            for (int i = 0; i < arguments.Count && i + 1 < count; i++)
            {
                PhiType given = arguments[i].Type, own = method.Parameters[i].Type, next = method.Parameters[i + 1].Type;
                if (given.IsError || own.IsError || next.IsError) continue;
                // (math on a pointer is typed as a number but keeps the whole address: a pointer here)
                bool pointer = given.IsPointer || PointerMath(arguments[i]);
                // (a written 0 for a pointer is no object, as `Img.Scale: 0 3 3` means: nothing out of place)
                if (own.IsPointer && !pointer && ConstantFolder.Evaluate(arguments[i]) == 0) continue;
                bool unlike = given == PhiType.U32 && own == PhiType.Int && !pointer
                              || pointer != own.IsPointer && (pointer || own.IsPointer) && !own.IsString && !given.IsString
                              || given.IsFloat && !own.IsFloat && own.IsNumeric;
                bool likeNext = pointer ? next.IsPointer : given == next;
                if (!unlike || !likeNext) continue;
                diagnostics.Warning(file, arguments[i].Span,
                    $"{method.Decl.Name} has {Plural(count, "parameter")} and this call gives {arguments.Count}, so '{Written(arguments[i])}' ({A(given)}) goes to " +
                    $"'{method.Parameters[i].Name}' ({A(own)}), where it would fit '{method.Parameters[i + 1].Name}' ({A(next)}); is an argument missing before it?");
                return;
            }
        }

        /// <summary>
        /// A value going into a variable, a field, an element, a parameter or a result: a whole number
        /// never comes out as another number. It goes in without a word when every value it can have
        /// fits (a wider type, a number written in place that fits, or what the compiler can see fits:
        /// a mask, a shift, a remainder). Into a narrower type, anything else is an error when building
        /// (`as` keeps the low bits on purpose). A change of sign alone (u32 and int, u64 and i64, i8
        /// into u8) is checked as the program runs, except in `unsafe`, as indexes are.
        /// </summary>
        Expr ConvertChecked(Expr e, PhiType target, string what)
        {
            if (target == PhiType.Bool) return Truth(Convert(e, target, what));
            PhiType from = e.Type;
            if (from.IsError || target.IsError || !WholeNumber(from) || !WholeNumber(target) || PointerMath(e) || from == target)
                return Convert(e, target, what);

            bool toInt = target == PhiType.Int && from == PhiType.U32;
            bool toU32 = target == PhiType.U32 && (from == PhiType.Int || from == PhiType.I16 || from == PhiType.I8);
            (Int128 low, Int128 high) holds = WholeRange(target);
            int bits = WholeBits(target);

            if (Known(e) is Int128 known)
            {
                if (known >= holds.low && known <= holds.high) return Fitted(e, target, what);
                if (toInt)
                    Error(e.Span, $"{what} is an int, and {known} is too big for one; write `as int` for the same bits, or take a u32");
                else if (toU32)
                    Error(e.Span, $"{what} is a u32, and {known} can't be one; write `as u32` for the same bits, or take {A(from)}");
                else
                    Error(e.Span, $"{known} doesn't fit {A(target)}, which holds {holds.low} to {holds.high}; for its low {bits} bits, write `as {target}`");
                return e;
            }

            (Int128 low, Int128 high) can = ValueRange(e);
            if (can.low >= holds.low && can.high <= holds.high
                || toInt && FitsAnInt(e) || toU32 && NeverNegative(e))
                return Fitted(e, target, what);

            if (bits < WholeBits(from))
            {
                Error(e.Span, $"{what} is {A(target)}, and this is {A(from)}" +
                              (mixedSums.Contains(e) ? " (an int and a u32 together, which an i64 holds, as either may be what the other can't)" : "") +
                              $", which may not fit; keep it in {A(from)}, or write `as {target}` for its low {bits} bits");
                return e;
            }

            // only the sign can make it another number: checked as it runs, unless the code is unsafe
            if (unsafeDepth > 0) return Convert(e, target, what);
            return new CheckedNumberExpr { Operand = Convert(e, target, what), Span = e.Span, Type = target, What = what };
        }

        /// <summary>The counters of the counted loops around the code being bound, with the values each has in its body.</summary>
        readonly List<(VariableSymbol Counter, Int128 Low, Int128 High)> counterRanges = new();

        /// <summary>
        /// A number that becomes a bln is true when it isn't 0, as it is in an if. (Its low byte was
        /// kept, all a bln has room for: flags &amp; 0x100 was false, and a 2 was true in an if, but
        /// not equal to true.) One that can only be 0 or 1 goes in as it is.
        /// </summary>
        Expr Truth(Expr e)
        {
            PhiType t = e.Type;
            if (t == PhiType.Bool || !(t.IsNumeric || t.IsWide || t.IsMethod || t.IsFloat)) return e;
            if (t.IsFloat)
                return new BinaryExpr { Op = BinaryOp.NotEqual, Left = e, Right = new DecimalExpr { Value = 0, Span = e.Span, Type = PhiType.F64 }, Span = e.Span, Type = PhiType.Bool };
            if (Known(e) is Int128 known ? known == 0 || known == 1 : WholeNumber(t) && ValueRange(e) is var (low, high) && low >= 0 && high <= 1) return e;
            return new BinaryExpr { Op = BinaryOp.NotEqual, Left = e, Right = new NumberExpr { Value = 0, Span = e.Span, Type = PhiType.Int }, Span = e.Span, Type = PhiType.Bool };
        }

        /// <summary>Counters of loops around the code being bound that stay below a str's length (BelowLength), with the str.</summary>
        readonly List<(VariableSymbol Counter, VariableSymbol Of)> counterBelowLengths = new();

        /// <summary>
        /// The str a counted loop's counter (0 or more) stays below the length of, in its body:
        /// while int k: 0; k &lt; line.len; k++; with line a str of the method's own that the body
        /// only reads and writes characters of and asks the length of. Its room, never less than its
        /// length, is then the same all through the body (only giving it a text, adding to it,
        /// passing it on or taking its address could change it), and k is below its length each
        /// time the test is made, so line:k is inside its room: no check (IndexExpr.Proved).
        /// </summary>
        VariableSymbol? BelowLength(WhileStmt loop, VariableSymbol i)
        {
            if (loop.Condition is not BinaryExpr { Op: BinaryOp.Less, Left: NameExpr { Symbol: VariableSymbol left } } cmp || left != i) return null;
            // (line.len: a str's length, bound as a name of its own or as a member)
            VariableSymbol? text = cmp.Right switch
            {
                NameExpr { Symbol: LengthSymbol { Str: VariableSymbol str, Max: false } } => str,
                MemberExpr { TextLength: true, Target: NameExpr { Symbol: VariableSymbol str } } => str,
                _ => null,
            };
            if (text == null) return null;
            if (!text.IsLocal || text.IsParameter || !text.Type.IsString || text.Type.IsArray || text.Decl == null || text.Decl.Volatile) return null;
            // (the body isn't bound yet: by name, every use of it a character or its length)
            int named = 0, allowed = 0;
            foreach (Node n in loop.Body.SelectMany(SyntaxWalker.Nodes))
            {
                if (n is VarDecl d && d.Name == text.Name) return null;
                if (n is NameExpr { Name: var name } && name == text.Name) named++;
                if (n is IndexExpr { Target: NameExpr { Name: var indexed } } && indexed == text.Name) allowed++;
                if (n is MemberExpr { Member: "len", Target: NameExpr { Name: var measuredName } } && measuredName == text.Name) allowed++;
            }
            return named == allowed ? text : null;
        }

        /// <summary>
        /// A loop that counts up from a start to a limit, by a number written in place
        /// (while u32 i: 1; i <= 3; i++;  while int i: 0; i < count; i++;), with nothing in its body
        /// that sets the counter or takes its address: in the body, the counter is between the least
        /// the start can be and the most the limit can be (0 up to an int's greatest, for count). A
        /// class's own counter is any method's to set too: one that does, and a call in the loop, and nothing is known.
        /// </summary>
        (VariableSymbol, Int128, Int128)? CountedRange(WhileStmt loop, Scope scope)
        {
            if (loop.Init?.Symbol is not VariableSymbol i || !WholeNumber(i.Type) || i.Decl.Volatile) return null;
            Int128? start = loop.Init.Values.Count == 0 ? 0 : ValueRange(loop.Init.Values[0]).low;
            if (loop.Condition is not BinaryExpr { Op: BinaryOp.Less or BinaryOp.LessEqual } cmp
                || cmp.Left is not NameExpr { Symbol: VariableSymbol left } || left != i || !WholeNumber(cmp.Right.Type)) return null;
            Int128 limit = Known(cmp.Right) ?? ValueRange(cmp.Right).high;
            // (i++ and i++ 2 are bound as i is i + 1, i is i + 2)
            if (loop.Step is not AssignStmt { Target: NameExpr { Symbol: VariableSymbol stepped } } step || stepped != i) return null;
            Int128? by = step.Op == AssignOp.Add ? Known(step.Value)
                : step.Op == AssignOp.Set && step.Value is BinaryExpr { Op: BinaryOp.Add, Left: NameExpr { Symbol: VariableSymbol same } } add && same == i
                    ? Known(add.Right) : null;
            if (by is null || by <= 0) return null;
            Int128 high = cmp.Op == BinaryOp.Less ? limit - 1 : limit;
            // (going up by more than one could pass the limit and wrap, past the type's greatest)
            if (high + by.Value > WholeRange(i.Type).high) return null;

            // nothing in the body (not yet bound: by name) or the test sets it, or takes its address
            var nodes = loop.Body.SelectMany(SyntaxWalker.Nodes).Concat(SyntaxWalker.Nodes(loop.Condition)).ToList();
            if (nodes.Any(n => Names(SetBy(n), i.Name) || n is VarDecl d && d.Name == i.Name)) return null;
            // (a class's own: nor does a method, if any is called. (Name) is a call with nothing given)
            if (!i.IsLocal && nodes.Any(n => n is CallStmt or CallExpr or NameExpr { InParens: true } or MemberExpr { InParens: true })
                && SetByAMethod(i, scope.Class)) return null;
            return (i, start.Value, high);
        }

        static bool Names(Expr? e, string name) => e is NameExpr n && n.Name == name;

        /// <summary>What a statement or an expression sets, or takes the address of.</summary>
        static Expr? SetBy(Node n) => n switch
        {
            AssignStmt a => a.Target,
            CallStmt c => c.ResultTarget,
            AskStmt a => a.Target,
            StringBuildStmt b => b.Target,
            AtomicStmt a => a.Target,
            AtomicExpr a => a.Target,
            AddrExpr a => a.Operand,
            _ => null,
        };

        /// <summary>The names with a class before them (Class.name) that anything in the program sets, once they're asked for.</summary>
        HashSet<string>? setByWholeName;

        /// <summary>Whether a method of the class sets one of its variables, by its name, or anything does by Class.name.</summary>
        bool SetByAMethod(VariableSymbol v, ClassDecl owner)
        {
            setByWholeName ??= SyntaxWalker.Nodes(syntax).Select(n => (SetBy(n) as NameExpr)?.Name ?? "").Where(n => n.Contains('.')).ToHashSet();
            return setByWholeName.Contains($"{owner.Name}.{v.Name}")
                || owner.Methods.Any(m => m.Parameters.All(p => p.Name != v.Name)
                                          && (SetIn(m.Body, v.Name) || m.Result != null && SyntaxWalker.Nodes(m.Result).Any(n => Names(SetBy(n), v.Name))));
        }

        /// <summary>
        /// Whether statements set a name that isn't one they declare: a variable declared in a block (or a
        /// loop's counter) is another one of that name, to the block's end.
        /// </summary>
        static bool SetIn(List<Stmt> body, string name)
        {
            bool Set(Node? n) => n != null && (n is Stmt s ? SyntaxWalker.Nodes(s) : SyntaxWalker.Nodes((Expr)n)).Any(x => Names(SetBy(x), name));
            foreach (Stmt s in body)
                switch (s)
                {
                    case VarDecl d when d.Name == name:
                        return Set(d);
                    case WhileStmt w when w.Init?.Name == name:
                        if (Set(w.Init)) return true;
                        break;
                    case WhileStmt w:
                        if (Set(w.Init) || Set(w.Condition) || Set(w.Step) || SetIn(w.Body, name)) return true;
                        break;
                    case IfStmt i:
                        if (Set(i.Condition) || SetIn(i.Then, name) || i.Else != null && SetIn(i.Else, name)) return true;
                        break;
                    case UnsafeStmt u:
                        if (SetIn(u.Body, name)) return true;
                        break;
                    case LockedStmt l:
                        if (SetIn(l.Body, name)) return true;
                        break;
                    default:
                        if (Set(s)) return true;
                        break;
                }
            return false;
        }

        /// <summary>A value known to fit where it goes: a 64-bit one made narrower keeps its value, so it's what `as` gives.</summary>
        Expr Fitted(Expr e, PhiType target, string what)
        {
            if (e.Type.IsWide && !target.IsWide)
                return new CastExpr { Operand = e, TargetType = new TypeRef { Name = target.ToString(), Span = e.Span }, Span = e.Span, Type = target };
            return Convert(e, target, what);
        }

        /// <summary>An 8- or 16-bit whole number: i8, u8, i16, u16 (not a chr, a bln or an enum).</summary>
        static bool SmallWhole(PhiType t) =>
            !t.IsPointer && !t.IsArray && !t.IsEnum && t.Kind is TypeKind.I8 or TypeKind.U8 or TypeKind.I16 or TypeKind.U16;

        /// <summary>A whole-number type: i8 to u64, and chr (a u8's values). Not a pointer, an array, a bln or an enum.</summary>
        static bool WholeNumber(PhiType t) =>
            !t.IsPointer && !t.IsArray && !t.IsEnum
            && t.Kind is TypeKind.I8 or TypeKind.U8 or TypeKind.I16 or TypeKind.U16 or TypeKind.I32 or TypeKind.U32
                       or TypeKind.I64 or TypeKind.U64 or TypeKind.Chr;

        static int WholeBits(PhiType t) => t.Kind switch
        {
            TypeKind.I8 or TypeKind.U8 or TypeKind.Chr => 8,
            TypeKind.I16 or TypeKind.U16 => 16,
            TypeKind.I64 or TypeKind.U64 => 64,
            _ => 32,
        };

        /// <summary>The least and greatest value a whole-number type holds.</summary>
        static (Int128 low, Int128 high) WholeRange(PhiType t)
        {
            int bits = WholeBits(t);
            bool signed = t.Kind is TypeKind.I8 or TypeKind.I16 or TypeKind.I32 or TypeKind.I64;
            return signed ? (-(Int128.One << (bits - 1)), (Int128.One << (bits - 1)) - 1) : (Int128.Zero, (Int128.One << bits) - 1);
        }

        /// <summary>A number known when building, as the value it is (a u64's past 2^63 is kept as a negative long).</summary>
        static Int128? Known(Expr e)
        {
            if (ConstantFolder.Evaluate(e) is not long v) return null;
            return e.Type.Kind == TypeKind.U64 && v < 0 ? (Int128)(ulong)v : v;
        }

        /// <summary>
        /// The least and greatest value an expression can have, from its type, the numbers written in
        /// it and what its operators leave: `x & 255` is 0 to 255, a u32's `>> 24` is 0 to 255, a
        /// remainder by 10 is below 10. Where it can't tell (or the arithmetic could wrap), its type's.
        /// </summary>
        (Int128 low, Int128 high) ValueRange(Expr e)
        {
            if (!WholeNumber(e.Type) && e.Type != PhiType.Bool) return (long.MinValue, ulong.MaxValue);
            (Int128 low, Int128 high) whole = e.Type == PhiType.Bool ? (0, 1) : WholeRange(e.Type);
            if (Known(e) is Int128 known) return (known, known);

            (Int128 low, Int128 high) r = e switch
            {
                NameExpr { Call: null, Symbol: VariableSymbol v } when counterRanges.Any(c => c.Counter == v) =>
                    counterRanges.Last(c => c.Counter == v) is var c ? (c.Low, c.High) : whole,
                NameExpr { Symbol: LengthSymbol } => (0, int.MaxValue),
                MemberExpr m when m.Count != null || m.FilledLength || m.TextLength => (0, int.MaxValue),
                BinaryExpr b when b.IsComparison || b.IsLogical => (0, 1),
                BinaryExpr b => Operated(b),
                _ => whole,
            };
            return r.low >= whole.low && r.high <= whole.high ? r : whole;

            (Int128, Int128) Operated(BinaryExpr b)
            {
                var (al, ah) = ValueRange(b.Left);
                var (bl, bh) = ValueRange(b.Right);
                Int128? by = Known(b.Right);
                static Int128 Mask(Int128 high)            // every bit up to the top one of high
                {
                    Int128 m = 0;
                    while (m < high) m = (m << 1) | 1;
                    return m;
                }
                switch (b.Op)
                {
                    case BinaryOp.BitAnd when al >= 0 && bl >= 0: return (0, Int128.Min(ah, bh));
                    case BinaryOp.BitAnd when al >= 0: return (0, ah);
                    case BinaryOp.BitAnd when bl >= 0: return (0, bh);
                    case BinaryOp.BitOr or BinaryOp.BitXor when al >= 0 && bl >= 0: return (0, Mask(Int128.Max(ah, bh)));
                    case BinaryOp.ShiftRight when by is Int128 n && n >= 0 && n < 64: return (al >> (int)n, ah >> (int)n);
                    case BinaryOp.ShiftLeft when by is Int128 n && n >= 0 && n < 63 && al >= 0 && ah < Int128.One << 64:
                        return (al << (int)n, ah << (int)n);         // (under 2^126: no wrap here; the type's own is caught after)
                    case BinaryOp.Modulo when by is Int128 n && n > 0: return al >= 0 ? (0, Int128.Min(ah, n - 1)) : (-(n - 1), n - 1);
                    case BinaryOp.Divide when by is Int128 n && n > 0: return (al / n, ah / n);
                    case BinaryOp.Add: return (al + bl, ah + bh);
                    case BinaryOp.Subtract: return (al - bh, ah - bl);
                    case BinaryOp.Multiply when Int128.Abs(al) < Int128.One << 62 && Int128.Abs(ah) < Int128.One << 62
                                                && Int128.Abs(bl) < Int128.One << 62 && Int128.Abs(bh) < Int128.One << 62:
                    {
                        Int128[] corners = [al * bl, al * bh, ah * bl, ah * bh];
                        return (corners.Min(), corners.Max());
                    }
                    default: return (long.MinValue, ulong.MaxValue);
                }
            }
        }

        /// <summary>A signed number that's known not to be negative: a constant, how long something is, or what a mask leaves.</summary>
        static bool NeverNegative(Expr e)
        {
            static bool Small(Expr x) => ConstantFolder.Evaluate(x) is long v && v >= 0 && v <= int.MaxValue;
            if (ConstantFolder.Evaluate(e) is long known) return known >= 0;
            return e switch
            {
                NameExpr { Symbol: LengthSymbol } => true,
                MemberExpr m => m.Count != null || m.FilledLength || m.TextLength,
                BinaryExpr { Op: BinaryOp.BitAnd } b => Small(b.Left) || Small(b.Right),
                _ => false,
            };
        }

        /// <summary>A u32 that's known to be under 2 billion: a constant, or what a mask, a shift, a division or a remainder leaves.</summary>
        static bool FitsAnInt(Expr e)
        {
            static bool Small(Expr x) => ConstantFolder.Evaluate(x) is long v && v >= 0 && v <= int.MaxValue;
            if (Small(e)) return true;
            return e is BinaryExpr b && b.Op switch
            {
                BinaryOp.BitAnd => Small(b.Left) || Small(b.Right),
                BinaryOp.Modulo => Small(b.Right),
                BinaryOp.Divide => ConstantFolder.Evaluate(b.Right) is long over && over >= 2,
                BinaryOp.ShiftRight => ConstantFolder.Evaluate(b.Right) is long by && by >= 1,
                _ => false,
            };
        }

        Expr Convert(Expr e, PhiType target, string what)
        {
            if (e.Type.IsError || target.IsError) return e;
            if (target.IsVec || e.Type.IsVec) return ConvertVec(e, target, what);

            // a left shift done in 32 bits, its answer made 64 (u64 big: 1 << n): bits shifted past
            // the 32nd are gone before it's widened, and a 1 shifted into the top bit makes it
            // negative. Fine when the shift is all written and fits (1 << 4).
            if (target.IsWide && e is BinaryExpr { Op: BinaryOp.ShiftLeft } shifted && !shifted.Type.IsWide && shifted.Type.IsNumeric
                && !(ConstantFolder.Evaluate(shifted.Right) is long n && (n < 0 || n > 31))     // (that's an error of its own)
                && !(ConstantFolder.Evaluate(shifted) is long folded && folded >= 0 && folded <= int.MaxValue
                     && ConstantFolder.Evaluate(shifted.Right) is long m && m < 31))
                diagnostics.Warning(file, e.Span, $"this shift is done in 32 bits and its answer then made {A(target)}, so what goes past bit 31 is lost; " +
                                                  $"to shift in 64 bits, make the value 64 bits first: ({WrittenAs(shifted.Left, target)}) << {Written(shifted.Right)}");

            // a number written there that the type can't hold (u8 small: 300;) is a mistake, not
            // a wrap: what fits its bits either way goes in (-1 and 0xFF are both a u8's), and
            // `as` says a cut is meant
            if (e is not CastExpr && !target.IsArray && !e.Type.IsString
                && (target.Kind is TypeKind.U8 or TypeKind.I8 or TypeKind.Chr or TypeKind.U16 or TypeKind.I16)
                && ConstantFolder.Evaluate(e) is long written)
            {
                int bits = target.Kind is TypeKind.U16 or TypeKind.I16 ? 16 : 8;
                if (written < -(1L << (bits - 1)) || written >= 1L << bits)
                {
                    Error(e.Span, $"{written} doesn't fit {A(target)}, which holds {(target.IsSigned ? $"{-(1L << (bits - 1))} to {(1L << (bits - 1)) - 1}" : $"0 to {(1L << bits) - 1}")}; for its low {bits} bits, write `as {target}`");
                    return e;
                }
            }

            // a struct parameter borrows: an object, a struct in place, or a pointer to one
            if (target.IsObject)
            {
                if (e.Type.IsObject && RefFits(e.Type.Struct, target.Struct)) return e;
                if (target.Struct!.IsInterface && !(e is EmptyExpr || e.Type.IsPointer || ConstantFolder.Evaluate(e) == 0))
                {
                    // a Shape parameter borrows a Shape, or any struct's object that has Shape
                    if (InterfaceValueError(e, target.Struct) is string why) Error(e.Span, $"{what}: {why}");
                    return e;
                }
                if (e.Type.IsStruct && RefFits(e.Type.Struct, target.Struct) && e is NameExpr or IndexExpr or MemberExpr)
                    return new AddrExpr { Operand = e, Span = e.Span, Borrows = true, Type = PhiType.PointerTo(e.Type) };
                if (e.Type.IsPointer && (e.Type.Pointee!.Struct == target.Struct || e.Type.Pointee == PhiType.U8)) return e;
                if (e is EmptyExpr || ConstantFolder.Evaluate(e) == 0) return e; // no object
                Error(e.Span, $"{what} needs {A(target)}, but this is {A(e.Type)}");
                return e;
            }

            // a ref where a pointer goes: the address would be the ref's own (until 1.5 a parameter
            // got that, with a warning); a method's ptr<Node> takes a ref Node's object (RefArgument)
            if (target.IsPointer && IsRefCell(e.Type))
            {
                string of = RefersTo(e.Type)!.Name;
                Error(e.Span, $"{what} is {A(target)}, and a ref {of} isn't one: a pointer can't tell when its object has gone. Keep it as a ref {of}, or give it to a method that takes a ptr<{of}>");
                return e;
            }

            // an object where a pointer goes is its address: walk is head.next;
            if (target.IsPointer && e.Type.IsObject)
            {
                if (target.Pointee!.Struct != e.Type.Struct && target.Pointee != PhiType.U8)
                    diagnostics.Warning(file, e.Span, $"{what} is {A(target)}, but this is {A(e.Type)}; write `addr ... as {target}` if that's meant");
                return e;
            }
            if (e.Type.IsObject)
            {
                Error(e.Span, $"{what} needs {A(target)}, but this is {A(e.Type)}; for its address, write addr {Describe(e)}");
                return e;
            }

            if (target.IsMethod)
            {
                if (e.Type.IsMethod)
                {
                    if (!e.Type.Signature!.Equals(target.Signature))
                        Error(e.Span, $"{what} needs {A(target)}, but this is {A(e.Type)}");
                    return e;
                }
                if (ConstantFolder.Evaluate(e) == 0) return e; // no method yet
                Error(e.Span, $"{what} needs {A(target)}, like addr Name");
                return e;
            }

            // the address of a method is a number, for the built-ins that take handlers
            if (target.IsNumeric && e.Type.IsMethod) return e;

            // one kind of pointer silently becoming another is usually a mistake; ptr<u8> (bytes)
            // goes either way, and `as` says it's meant
            if (target.IsPointer && e.Type.IsPointer && target.Pointee != e.Type.Pointee
                && target.Pointee != PhiType.U8 && e.Type.Pointee != PhiType.U8)
                diagnostics.Warning(file, e.Span, $"{what} is {A(target)}, but this is {A(e.Type)}; write `as {target}` if that's meant");

            // an array parameter: any array holding the same kind of element
            if (target.Open)
            {
                if (e is PointerViewExpr pointerView) pointerView.Passed = true;   // (if it's the wrong kind, that's said here)
                // (a row of an array with more than one size, table:r, is handed over as its cells)
                e = Cells(e, null);
                if (e.Type.IsArray && e.Type.Element == target.Element) return e;
                if (target.TextTable && e.Type.IsArray && e.Type.Element.IsInlineText)
                    Error(e.Span, $"'{Describe(e)}' keeps each text in place, with a size, and {what} takes texts that grow; " +
                                  $"declare it as str {Describe(e)}[{e.Type.Length}]; (or [atmost {e.Type.Length}]) to pass it");
                else Error(e.Span, $"{what} is an array of {target.Element}s, and this is {A(e.Type)}");
                return e;
            }

            // floating point: from any number; to a whole number only with `as`
            if (target.IsFloat)
            {
                if (e.Type.IsFloat || e.Type.IsNumeric && !e.Type.IsPointer || e.Type.IsWide) return e;
                if (e is StringExpr { Character: not null } floatChar)
                    return new NumberExpr { Value = floatChar.Character!.Value, Span = floatChar.Span, Type = PhiType.Int };
                Error(e.Span, $"{what} needs a number, but this is {A(e.Type)}");
                return e;
            }
            if (e.Type.IsFloat && (target.IsNumeric || target.IsWide || target.IsMethod))
            {
                Error(e.Span, $"{what} is {A(target)}, and this is {A(e.Type)}; write `as {target}` {(target == PhiType.Bool ? "for whether it isn't 0" : "to keep its whole part")}");
                return e;
            }

            // 64 bits: from any number (made wider); to 32 bits only with `as`, so nothing is cut quietly
            if (target.IsWide)
            {
                if (e.Type.IsWide || e.Type.IsNumeric) return e;
                if (e is StringExpr { Character: not null } wideChar)
                    return new NumberExpr { Value = wideChar.Character!.Value, Span = wideChar.Span, Type = PhiType.Int };
                Error(e.Span, $"{what} needs a number, but this is {A(e.Type)}");
                return e;
            }
            if (e.Type.IsWide && (target.IsNumeric || target.IsMethod))
            {
                Error(e.Span, target == PhiType.Bool ? $"{what} is {A(target)}, and this is {A(e.Type)}; write `as bln` for whether it isn't 0"
                    : $"{what} is {A(target)}, and this is {A(e.Type)}, which may not fit; write `as {target}` to keep its low 32 bits");
                return e;
            }

            if (target.IsEnum && e.Type != target)
            {
                Error(e.Span, $"{what} is {A(target)}, which takes {target}'s values (like {target}.{target.Enum!.Members[0].Name}), " +
                              $"but this is {A(e.Type)}; write `as {target}` if that's meant");
                return e;
            }

            if (target.IsNumeric)
            {
                if (e.Type.IsNumeric)
                {
                    // (a character is never an address: this would be found only when it's used)
                    if (target.IsPointer && e.Type.IsChar)
                        Error(e.Span, $"{what} is {A(target)}, an address, and this is a chr, a character; write `as {target}` if that's meant");
                    WarnPointerWidth(e, e.Type, target, what);
                    return e;
                }
                if (target.IsPointer && e.Type.IsString) return e; // a str's value is its address

                // a str array is a table of pointers, one per element: where a pointer goes, the table's address
                if (target.IsPointer && e.Type.IsArray && e.Type.Kind == TypeKind.Str && e is NameExpr)
                {
                    PhiType table = PhiType.PointerTo(PhiType.PointerTo(PhiType.U8));
                    // where text goes, the table's bytes would be taken for text
                    if (target.IsTextPointer)
                    {
                        Error(e.Span, $"{what} is text ({A(target)}), but '{Describe(e)}' is a str array (several values make an array); " +
                                      $"pass one element ({Describe(e)}:0), or to join values into one str, build it: s is a b;");
                        return e;
                    }
                    if (target != table)
                        diagnostics.Warning(file, e.Span, $"{what} is {A(target)}, but a str array is {A(table)}; write `addr {Describe(e)} as {target}` if that's meant");
                    return new AddrExpr { Operand = e, Span = e.Span, Type = table };
                }

                // an array (or array field) passed where a pointer goes is its address
                if (target.IsPointer && e.Type.IsArray && e.Type.Kind != TypeKind.Str && e is NameExpr or IndexExpr or MemberExpr)
                    return new AddrExpr { Operand = e, Span = e.Span, Type = PhiType.PointerTo(e.Type.Element) };
                if (e is StringExpr { Character: not null } ch)
                {
                    // (kept as its low byte, it would be another character, with nothing to say so)
                    if (ch.Value.Length > 1 && target.ElementSize == 1)
                        Error(e.Span, $"'{ch.Shown}' is {ch.Value.Length} bytes of text (it's past ASCII), and {what} is {A(target)}, one byte; an int holds its number, {ch.Character}, and a str its text");
                    return new NumberExpr { Value = ch.Character!.Value, Span = ch.Span, Type = PhiType.Int };
                }

                Error(e.Span, $"{what} needs a number, but this is {A(e.Type)}");
                return e;
            }

            if (target.IsString)
            {
                KeepTextPointer(e); // text + n is the rest of the text, as it is in s++ text + n
                if (e.Type.IsString || e.Type.IsNumeric) return e; // numbers are written out as text
                Error(e.Span, $"{what} needs a str, but this is {A(e.Type)}");
                return e;
            }

            Error(e.Span, $"{what} can't hold {A(e.Type)}");
            return e;
        }
    }

    /// <summary>Evaluates expressions whose value is known at compile time, with 32-bit wraparound.</summary>
    public static class ConstantFolder
    {
        /// <param name="casts">Through `as` too, for a constant's own value. Anywhere else a number with an `as` isn't
        /// known: it says a sum that wraps, or a sign that changes, is meant, and the checks of known numbers leave it be.</param>
        public static long? Evaluate(Expr e, bool casts = false)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
            switch (e)
            {
                case NumberExpr n: return n.Value;
                case BoolExpr b: return b.Value ? 1 : 0;
                case StringExpr { Character: int c } when e.Type.IsNumeric: return c;
                case NameExpr { Symbol: ConstantSymbol k }: return k.Value;
                case NameExpr { Symbol: LengthSymbol { Count: int count } }: return count;
                case MemberExpr { Count: int count }: return count;
                case SizeofExpr s: return s.Value;
                case UnaryExpr u:
                {
                    long? v = Evaluate(u.Operand, casts);
                    if (v == null) return null;
                    if (u.Type.IsWide)
                        return u.Op switch { UnaryOp.Negate => -v.Value, UnaryOp.BitNot => ~v.Value, _ => v.Value == 0 ? 1 : 0 };
                    bool plain = u.Operand.Type.IsUnsigned32;
                    return u.Op switch
                    {
                        UnaryOp.Negate => Wrap(-v.Value, plain),
                        UnaryOp.BitNot => Wrap(~v.Value, plain),
                        _ => v.Value == 0 ? 1 : 0,
                    };
                }
                // (n as u8): what the type keeps of it
                case CastExpr c when (casts || c.SameValue) && !c.Type.IsArray && Evaluate(c.Operand, casts) is long given:
                    return c.Type.Kind switch
                    {
                        TypeKind.I8 => (sbyte)given,
                        TypeKind.U8 or TypeKind.Chr => (byte)given,
                        TypeKind.I16 => (short)given,
                        TypeKind.U16 => (ushort)given,
                        TypeKind.I32 or TypeKind.Enum => (int)given,
                        TypeKind.U32 => (uint)given,
                        TypeKind.I64 or TypeKind.U64 => given,
                        TypeKind.Bool => given != 0 ? 1 : 0,
                        _ => null,
                    };
                case BinaryExpr b when !b.Left.Type.IsString:
                {
                    long? l = Evaluate(b.Left, casts), r = Evaluate(b.Right, casts);
                    if (l == null || r == null) return null;
                    if (b.Left.Type.IsWide || b.Right.Type.IsWide) return EvaluateWide(b, l.Value, r.Value);

                    bool unsigned = b.Left.Type.IsUnsigned32 || b.Right.Type.IsUnsigned32;
                    int x = (int)l.Value, y = (int)r.Value;
                    uint ux = (uint)x, uy = (uint)y;

                    return b.Op switch
                    {
                        BinaryOp.Add => Wrap((long)x + y, unsigned),
                        BinaryOp.Subtract => Wrap((long)x - y, unsigned),
                        BinaryOp.Multiply => Wrap((long)x * y, unsigned),
                        // (the least int by -1 has no answer in an int: the code stops there, as at a division by 0)
                        BinaryOp.Divide => y == 0 || !unsigned && x == int.MinValue && y == -1 ? null : unsigned ? ux / uy : Wrap(x / y),
                        BinaryOp.Modulo => y == 0 || !unsigned && x == int.MinValue && y == -1 ? null : unsigned ? ux % uy : Wrap(x % y),
                        BinaryOp.Power => Wrap(Power(x, b.Right.Type.IsUnsigned32 ? uy : y), unsigned),
                        BinaryOp.BitAnd => Wrap(x & y, unsigned),
                        BinaryOp.BitOr => Wrap(x | y, unsigned),
                        BinaryOp.BitXor => Wrap(x ^ y, unsigned),
                        BinaryOp.ShiftLeft => Wrap((long)x << (y & 31), unsigned),
                        BinaryOp.ShiftRight => unsigned ? ux >> (y & 31) : x >> (y & 31),
                        BinaryOp.Equal => x == y ? 1 : 0,
                        BinaryOp.NotEqual => x != y ? 1 : 0,
                        BinaryOp.Less => (unsigned ? ux < uy : x < y) ? 1 : 0,
                        BinaryOp.LessEqual => (unsigned ? ux <= uy : x <= y) ? 1 : 0,
                        BinaryOp.Greater => (unsigned ? ux > uy : x > y) ? 1 : 0,
                        BinaryOp.GreaterEqual => (unsigned ? ux >= uy : x >= y) ? 1 : 0,
                        BinaryOp.And => x != 0 && y != 0 ? 1 : 0,
                        BinaryOp.Or => x != 0 || y != 0 ? 1 : 0,
                        _ => null,
                    };
                }
            }
            return null;
        }

        /// <summary>32 bits of it, like the CPU: an int's (two's complement), or a u32's, which is never below 0.</summary>
        static long Wrap(long v, bool unsigned = false) => unsigned ? (uint)v : (int)v;

        /// <summary>x to the power y in 32 bits, as the code does it: a power below 0 is 0.</summary>
        static long Power(int x, long y)
        {
            if (y < 0) return 0;
            int result = 1;
            for (; y > 0; y >>= 1, x = unchecked(x * x))
                if ((y & 1) != 0) result = unchecked(result * x);
            return result;
        }

        /// <summary>The same in 64 bits: signed (i64) unless either side is a u64.</summary>
        static long? EvaluateWide(BinaryExpr b, long x, long y)
        {
            bool unsigned = b.Left.Type.Kind == TypeKind.U64 || b.Right.Type.Kind == TypeKind.U64;
            ulong ux = (ulong)x, uy = (ulong)y;
            return b.Op switch
            {
                BinaryOp.Add => unchecked(x + y),
                BinaryOp.Subtract => unchecked(x - y),
                BinaryOp.Multiply => unchecked(x * y),
                BinaryOp.Divide => y == 0 ? null : unsigned ? (long)(ux / uy) : x == long.MinValue && y == -1 ? x : x / y,
                BinaryOp.Modulo => y == 0 ? null : unsigned ? (long)(ux % uy) : x == long.MinValue && y == -1 ? 0 : x % y,
                BinaryOp.BitAnd => x & y,
                BinaryOp.BitOr => x | y,
                BinaryOp.BitXor => x ^ y,
                BinaryOp.ShiftLeft => x << (int)(y & 63),
                BinaryOp.ShiftRight => unsigned ? (long)(ux >> (int)(y & 63)) : x >> (int)(y & 63),
                BinaryOp.Equal => x == y ? 1 : 0,
                BinaryOp.NotEqual => x != y ? 1 : 0,
                BinaryOp.Less => (unsigned ? ux < uy : x < y) ? 1 : 0,
                BinaryOp.LessEqual => (unsigned ? ux <= uy : x <= y) ? 1 : 0,
                BinaryOp.Greater => (unsigned ? ux > uy : x > y) ? 1 : 0,
                BinaryOp.GreaterEqual => (unsigned ? ux >= uy : x >= y) ? 1 : 0,
                _ => null,
            };
        }
    }
}
