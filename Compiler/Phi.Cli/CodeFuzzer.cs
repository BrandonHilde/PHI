using System.Text;
using Phi.Compiler;

namespace Phi.Cli
{
    /// <summary>
    /// phi fuzz code: random PHI programs, each written together with what it must print. The
    /// fuzzer works a program out itself as it writes it (32-bit math that wraps, as PHI's is),
    /// builds it for each system this computer can run, and compares. A difference is a bug in
    /// the code generator (or in this file's idea of the language), and the program is kept.
    ///
    /// The programs are made of what the optimizer works on: ints and u32s in class variables,
    /// parameters and variables of methods, arrays of ints, u32s and bytes (by index and through
    /// pointers), math with constants and with each other (division by every kind of constant),
    /// comparisons, ifs, loops in loops (in a class's own code and in methods), and calls: by
    /// name, through a method value (method&lt;int u32: int&gt; held in a class variable), through
    /// a table of them picked by a number, and of methods that give back a pointer through one
    /// (an array's element read and written through that pointer). Names are used again as
    /// PHI lets them be: a variable declared in a block (int ta: ...) and the same name declared
    /// in another block that can't see the first, each a variable of its own, a method's result
    /// reading the one at the method's own level; and one loop's counter declared again by a
    /// later loop, which shares it. There are also an array of rows, variables of 8 bits, a
    /// variable changed through its address in the middle of an expression, one variable copied
    /// into another as it is, loops simple enough to be done several elements at a time, and
    /// elements worked out of others that may be the same ones. They never do what PHI stops
    /// for: indexes are in range, nothing divides by zero, and a number only changes type
    /// through `as`.
    /// </summary>
    public static class CodeFuzzer
    {
        /// <summary>OneWay: each program is built once for a system, and not again as the plainest code (see Check).</summary>
        public sealed record Options(int Count, int Seed, IReadOnlyList<Host> Hosts, string KeepFolder, bool KeepAll, bool OneWay = false);

        /// <summary>Runs the programs; returns how many came out wrong.</summary>
        public static int Run(Options options, TextWriter report) => Run(options, report, Make);

        /// <summary>Runs the programs a maker writes (this file's, or NumberFuzzer's); returns how many came out wrong.</summary>
        public static int Run(Options options, TextWriter report, Func<int, Case?> make)
        {
            // (a Mac's Linux machine sees the folders under home and not the Mac's temporary ones, so
            // there the programs are made under this folder's build/, where phi's other output goes)
            bool linuxOnMac = OperatingSystem.IsMacOS() && options.Hosts.Any(h => h.IsLinux());
            string work = Path.Combine(linuxOnMac ? Path.Combine(Directory.GetCurrentDirectory(), "build") : Path.GetTempPath(), "phi-fuzz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            int wrong = 0, ran = 0, skipped = 0;
            bool everyChecked = true;
            try
            {
                for (int i = 0; ran < options.Count; i++)
                {
                    int seed = unchecked(options.Seed + i);
                    Case? made = make(seed);
                    if (made == null) { skipped++; continue; }   // it ran too long to be worth building
                    ran++;
                    everyChecked &= made.OnlyChecked;

                    string file = Path.Combine(work, $"fuzz_{(uint)seed}.phi");
                    File.WriteAllText(file, made.Source);
                    var problems = new List<string>();
                    foreach (Host host in made.OnlyChecked ? new List<Host>() : options.Hosts)
                    {
                        string? problem = Check(file, made.Expected, host, Path.Combine(work, $"{(uint)seed}.{host.FlagName()}"));
                        if (problem != null) problems.Add($"{host.FlagName()}: {problem}");
                        if (options.OneWay) continue;
                        // and as the plainest code: the generator alone on x86, no step of the optimiser on ARM
                        problem = Check(file, made.Expected, host, Path.Combine(work, $"{(uint)seed}.{host.FlagName()}.plain"), plain: true);
                        if (problem != null) problems.Add($"{host.FlagName()}, as plain code (PHI_IR=0 PHI_OPT_OFF=all): {problem}");
                    }
                    if (made.CheckedHeap)
                    {
                        // the same program with the checking heap beside it, which is then its heap
                        string beside = Path.Combine(work, $"checked_{(uint)seed}");
                        Directory.CreateDirectory(Path.Combine(beside, "memory"));
                        foreach (var (name, text) in ObjectFuzzer.CheckingHeap()) File.WriteAllText(Path.Combine(beside, "memory", name), text);
                        string again = Path.Combine(beside, Path.GetFileName(file));
                        File.WriteAllText(again, made.Source);
                        foreach (Host host in options.Hosts)
                        {
                            string? problem = Check(again, made.Expected, host, Path.Combine(beside, host.FlagName()));
                            if (problem != null) problems.Add($"{host.FlagName()}, on the checking heap: {problem}");
                        }
                        try { Directory.Delete(beside, recursive: true); } catch (IOException) { }
                    }
                    if (problems.Count > 0 || options.KeepAll)
                    {
                        Directory.CreateDirectory(options.KeepFolder);
                        string kept = Path.Combine(options.KeepFolder, Path.GetFileName(file));
                        File.WriteAllText(kept, made.Source);
                        File.WriteAllText(Path.ChangeExtension(kept, ".expected"), made.Expected);
                        if (problems.Count > 0)
                        {
                            wrong++;
                            report.WriteLine($"FAIL seed {seed} (kept as {kept})");
                            foreach (string p in problems) report.WriteLine("     " + p.Replace("\n", "\n     "));
                        }
                    }
                    if (ran % 25 == 0) report.WriteLine($"{ran} programs, {wrong} wrong");
                }
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); } catch (IOException) { }
            }
            report.WriteLine($"{ran} programs on {string.Join(", ", options.Hosts.Select(h => h.FlagName()))}{(options.OneWay || everyChecked ? "" : ", each built two ways")}: {wrong} wrong" +
                             (skipped > 0 ? $" ({skipped} left out: too long to run, or a float past what's compared)" : ""));
            return wrong;
        }

        static string? Check(string file, string expected, Host host, string outDir, bool plain = false)
        {
            BuildResult build;
            bool before = Phi.Compiler.CodeGen.Ir.IrOptions.Plain;
            try
            {
                Phi.Compiler.CodeGen.Ir.IrOptions.Plain = before || plain;
                build = Builder.Build(file, outDir, host: host);
            }
            catch (Exception e) when (e is InvalidOperationException or NullReferenceException or ArgumentException or KeyNotFoundException)
            {
                return "the compiler stopped: " + e.Message;
            }
            finally
            {
                Phi.Compiler.CodeGen.Ir.IrOptions.Plain = before;
            }
            if (!build.Success) return "it didn't build:\n" + string.Join("\n", build.Errors.Take(6));

            HostRunner.Result run = HostRunner.Run(build.ExecutablePath!, host, TimeSpan.FromSeconds(20));
            if (run.TimedOut) return "it didn't end in 20 s";
            string actual = run.Output.Replace("\r\n", "\n");
            if (actual == expected) return run.ExitCode == 0 ? null : $"it printed what it must, and ended with {run.ExitCode}";

            string[] want = expected.Split('\n'), got = actual.Split('\n');
            int line = 0;
            while (line < want.Length && line < got.Length && want[line] == got[line]) line++;
            return $"line {line + 1} of its output: expected '{(line < want.Length ? want[line] : "(the end)")}', got '{(line < got.Length ? got[line] : "(the end)")}'" +
                   (run.ExitCode == 0 ? "" : $"; it ended with {run.ExitCode}");
        }

        /// <summary>
        /// A program and what it prints. CheckedHeap: it's run on the checking heap as well (samples/own_heap);
        /// OnlyChecked: only there (phi fuzz parsers', which are about what's read past a block).
        /// </summary>
        public sealed record Case(string Source, string Expected, bool CheckedHeap = false, bool OnlyChecked = false);

        /// <summary>The program for a seed and what it prints, or null if working it out took too many steps.</summary>
        public static Case? Make(int seed)
        {
            var maker = new Maker(new Random(seed));
            ProgramTree tree = maker.MakeProgram();
            var machine = new Machine(tree);
            try
            {
                foreach (Stmt s in tree.Main) s.Run(machine, machine.Globals);
            }
            catch (TooLong)
            {
                return null;
            }
            return new Case(tree.Print(), machine.Output.ToString());
        }

        // ================================================================ what a program is

        enum Kind { Int, U32, U8 }     // (a U8's only a variable's: it's read as an int)

        static string Word(Kind kind) => kind switch { Kind.Int => "int", Kind.U32 => "u32", _ => "u8" };
        enum ArrayKind { Int, U32, U8 }

        sealed class TooLong : Exception { }
        sealed class Break : Exception { }

        sealed class Variable
        {
            public string Name = "";
            public Kind Kind;
            public bool Global;
            public int Slot;
            public uint Start;          // a class variable's first value
            public bool Own;            // a class variable only the class's own code uses (no method names it)
            public bool InBlock;        // declared by a statement in a block (int ta: ...), and seen from there to the block's end
        }

        sealed class ArrayInfo
        {
            public string Name = "";
            public ArrayKind Kind;
            public int Length;          // a power of two, so an index is masked into range
            public int Slot;
            public string Slides = "";  // what its Slide method does to each element, and with what
            public uint By;
            public string TypeName => Kind switch { ArrayKind.Int => "int", ArrayKind.U32 => "u32", _ => "u8" };
            public Kind Element => Kind == ArrayKind.U32 ? CodeFuzzer.Kind.U32 : CodeFuzzer.Kind.Int;
        }

        /// <summary>An array by its own name, or through a pointer parameter (whose slot says which array it was given).</summary>
        sealed class ArrayRef
        {
            public string Name = "";
            public ArrayInfo? Fixed;
            public int PointerSlot;
            public ArrayKind Kind;
            public int Length;
            public Kind Element => Kind == ArrayKind.U32 ? CodeFuzzer.Kind.U32 : CodeFuzzer.Kind.Int;
            public uint[] In(Machine m, uint[] frame) => m.Arrays[Fixed != null ? Fixed.Slot : (int)frame[PointerSlot]];
        }

        /// <summary>A Box&lt;int&gt; or Box&lt;u32&gt; class variable: what it keeps, its eight slots, and how often it was set.</summary>
        sealed class Box
        {
            public string Name = "";
            public Kind Kind;
            public int Slot;
            public const int Kept = 0, Slots = 1, Sets = 9, Size = 10;
        }

        sealed class Method
        {
            public string Name = "";
            public bool Function;       // gives a number back, and is called inside expressions
            public bool Changes;        // a function that changes class variables too (so the order sides are worked out in shows)
            public List<Variable> Parameters = new();
            public List<ArrayRef> Pointers = new();
            public List<Variable> Locals = new();
            public List<Stmt> Body = new();
            public Expr? Result;
            public int Slots;

            /// <summary>The method as a value's type: method&lt;int u32 ptr&lt;u8&gt;: int&gt;.</summary>
            public string ValueType
            {
                get
                {
                    var takes = Parameters.Select(p => p.Kind == Kind.Int ? "int" : "u32")
                        .Concat(Pointers.Select(p => $"ptr<{(p.Kind == ArrayKind.Int ? "int" : p.Kind == ArrayKind.U32 ? "u32" : "u8")}>"));
                    return $"method<{string.Join(" ", takes)}{(Function ? ": int" : "")}>";
                }
            }
            /// <summary>Whether it can be held in a method value: one with nothing to take and nothing to give has no type to write.</summary>
            public bool HasValueType => Function || Parameters.Count + Pointers.Count > 0;
        }

        /// <summary>A class variable that holds one method, or a table of methods that take and give the same.</summary>
        sealed class MethodValue
        {
            public string Name = "";
            public List<Method> Methods = new();    // one, or a power of two of them
        }

        sealed class ProgramTree
        {
            public List<Variable> Globals = new();
            public List<ArrayInfo> Arrays = new();
            public List<Method> Methods = new();
            public List<Stmt> Main = new();
            public List<Box> Boxes = new();
            public List<MethodValue> MethodValues = new();

            /// <summary>
            /// The structs every program has: one that takes a type, with fields, an array and
            /// methods that work on them through self, and one that takes two and is only fields.
            /// </summary>
            const string Structs = """
                struct.Box<Item>
                {
                	Item kept;
                	Item slots[8];
                	int sets;

                	[Set: Item value;]
                		kept is value;
                		sets++;
                	[end]

                	[Add: Item value;]
                		kept++ value;
                	[end]

                	[Get]
                	[end: kept]

                	[Store: int place; Item value;]
                		slots:(place & 7) is value;
                	[end]

                	[Load: int place;]
                	[end: slots:(place & 7)]

                	[Sum]
                		Item total: 0;
                		while int i: 0; i < 8; i++;
                			total++ slots:i;
                		;;
                	[end: total + kept]
                }

                struct.Pair<First Second>
                {
                	First first;
                	Second second;
                }


                """;

            public string Print()
            {
                var sb = new StringBuilder();
                sb.Append("# Made by phi fuzz code: what it prints is worked out as it's written.\n");
                sb.Append(Structs.Replace("\r\n", "\n"));
                sb.Append("phi.Fuzz:Program\n{\n");
                foreach (Box b in Boxes) sb.Append($"\tBox<{(b.Kind == Kind.Int ? "int" : "u32")}> {b.Name};\n");
                sb.Append("\tPair<int u32> duo;\n\tPair<u32 int> turned;\n");
                foreach (Variable v in Globals.Where(g => !g.Name.StartsWith("idx") && !g.Name.Contains('.') && !g.InBlock))
                    sb.Append($"\t{Word(v.Kind)} {v.Name}: {Literal(v.Kind, v.Start, bare: true)};\n");
                foreach (ArrayInfo a in Arrays) sb.Append($"\t{a.TypeName} {a.Name}[{a.Length}];\n");
                sb.Append($"\tint grid[{Rows}][{Columns}];\n");
                // methods as values: each held in a variable, tables of them, and one for each array
                // that gives back a pointer to an element (a pointer's 64 bits through a method value)
                foreach (MethodValue v in MethodValues)
                    sb.Append($"\t{v.Methods[0].ValueType} {v.Name}: {string.Join(" ", v.Methods.Select(m => "addr " + m.Name))};\n");
                foreach (ArrayInfo a in Arrays) sb.Append($"\tmethod<int: ptr<{a.TypeName}>> at_{a.Name}: addr At{Title(a.Name)};\n");
                sb.Append('\n');
                foreach (Stmt s in Main) s.Print(sb, 1);
                foreach (ArrayInfo a in Arrays)
                {
                    string element = a.Kind == ArrayKind.U32 ? "u32" : "int";
                    sb.Append($"\n\t[At{Title(a.Name)}: int place: 0; : ptr<{a.TypeName}>]\n\t[end: addr {a.Name}:(place & {a.Length - 1})]\n");
                    sb.Append($"\n\t[Peek{Title(a.Name)}: int place: 0; : {element}]\n\t\tptr<{a.TypeName}> spot: (at_{a.Name}: place);\n\t[end: spot:0]\n");
                    sb.Append($"\n\t[Poke{Title(a.Name)}: int place: 0; {element} value: 0;]\n\t\tptr<{a.TypeName}> spot: (at_{a.Name}: place);\n");
                    sb.Append(a.Kind == ArrayKind.U8 ? "\t\tspot:0 is (value & 255);\n\t[end]\n" : "\t\tspot:0 is value;\n\t[end]\n");
                    string moved = $"(from:i {a.Slides} {Literal(a.Element, a.By)})";
                    if (a.Kind == ArrayKind.U8) moved = $"({moved} & 255)";
                    sb.Append($"\n\t[Slide{Title(a.Name)}: ptr<{a.TypeName}> to: 0; ptr<{a.TypeName}> from: 0; int count: 0;]\n\t\twhile int i: 0; i < count; i++;\n\t\t\tto:i is {moved};\n\t\t;;\n\t[end]\n");
                }
                sb.Append("\n\t[Nudge: ptr<int> spot: 0;]\n\t\tspot:0 is spot:0 + 3;\n\t[end: spot:0]\n");
                foreach (Method m in Methods)
                {
                    sb.Append('\n');
                    sb.Append($"\t[{m.Name}");
                    var parameters = m.Parameters.Select(p => $"{(p.Kind == Kind.Int ? "int" : "u32")} {p.Name}: 0;")
                        .Concat(m.Pointers.Select(p => $"ptr<{(p.Kind == ArrayKind.Int ? "int" : p.Kind == ArrayKind.U32 ? "u32" : "u8")}> {p.Name}: 0;")).ToList();
                    if (parameters.Count > 0) sb.Append(": ").Append(string.Join(" ", parameters));
                    sb.Append("]\n");
                    foreach (Variable v in m.Locals.Where(l => !l.Name.StartsWith("idx")))
                        sb.Append($"\t\t{(v.Kind == Kind.Int ? "int" : "u32")} {v.Name}: {Literal(v.Kind, v.Start, bare: true)};\n");
                    foreach (Stmt s in m.Body) s.Print(sb, 2);
                    sb.Append(m.Result != null ? $"\t[end: {m.Result.Print()}]\n" : "\t[end]\n");
                }
                sb.Append("}\n");
                return sb.ToString();
            }
        }

        static string Title(string name) => char.ToUpperInvariant(name[0]) + name[1..];

        /// <summary>A constant as PHI reads it: a negative int is written (0 - n), since -n after a space is a value of its own.</summary>
        static string Literal(Kind kind, uint value, bool bare = false)
        {
            if (kind != Kind.Int || (int)value >= 0) return value.ToString();
            // (the least int is 0 - 2147483647 - 1: 2147483648 is a u32, and 0 - it isn't one, which PHI 1.2 refuses as C# does)
            string text = value == 0x80000000 ? "0 - 2147483647 - 1" : $"0 - {(uint)(-(long)(int)value)}";
            return bare ? text : $"({text})";
        }

        // ================================================================ working a program out

        sealed class Machine
        {
            public readonly uint[] Globals;
            public readonly uint[][] Arrays;
            public readonly uint[][] Boxes;
            public readonly uint[] Grid = new uint[Rows * Columns];
            public readonly StringBuilder Output = new();
            public int Steps;

            public Machine(ProgramTree tree)
            {
                Globals = new uint[tree.Globals.Count];
                foreach (Variable v in tree.Globals) Globals[v.Slot] = v.Start;
                Arrays = tree.Arrays.Select(a => new uint[a.Length]).ToArray();
                Boxes = tree.Boxes.Select(_ => new uint[Box.Size]).ToArray();
            }

            public void Step()
            {
                if (++Steps > 400_000) throw new TooLong();
            }
        }

        const int Rows = 4, Columns = 8;    // the grid's

        abstract class Expr
        {
            public Kind Kind;
            public abstract uint Value(Machine m, uint[] frame);
            public abstract string Print();
            public virtual bool Simple => false;
        }

        sealed class Constant : Expr
        {
            public uint Number;
            public override uint Value(Machine m, uint[] frame) => Number;
            public override string Print() => Literal(Kind, Number);
        }

        sealed class Read : Expr
        {
            public Variable Variable = null!;
            public override uint Value(Machine m, uint[] frame) => Variable.Global ? m.Globals[Variable.Slot] : frame[Variable.Slot];
            public override string Print() => Variable.Name;
            public override bool Simple => true;
        }

        /// <summary>array:(index &amp; mask), or array:name for a loop's counter that stays inside it.</summary>
        sealed class Element : Expr
        {
            public ArrayRef Array = null!;
            public Expr Index = null!;
            public bool Masked;
            public override uint Value(Machine m, uint[] frame)
            {
                uint i = Index.Value(m, frame);
                if (Masked) i &= (uint)(Array.Length - 1);
                return Array.In(m, frame)[i];
            }
            public override string Print() => Masked ? $"{Array.Name}:({Index.Print()} & {Array.Length - 1})" : $"{Array.Name}:{Index.Print()}";
        }

        sealed class Binary : Expr
        {
            public string Op = "";
            public Expr Left = null!, Right = null!;
            public override uint Value(Machine m, uint[] frame)
            {
                m.Step();
                uint a = Left.Value(m, frame), b = Right.Value(m, frame);
                return Work(Op, Kind == Kind.Int, a, b);
            }
            public static uint Work(string op, bool signed, uint a, uint b)
            {
                return op switch
                {
                    "+" => unchecked(a + b),
                    "-" => unchecked(a - b),
                    "*" => unchecked(a * b),
                    "&" => a & b,
                    "|" => a | b,
                    "^" => a ^ b,
                    "<<" => a << (int)b,
                    ">>" => signed ? (uint)((int)a >> (int)b) : a >> (int)b,
                    "/" => signed ? (uint)((int)a / (int)b) : a / b,
                    _ => signed ? (uint)((int)a % (int)b) : a % b,
                };
            }
            public override string Print() => $"({Left.Print()} {Op} {Right.Print()})";
        }

        /// <summary>grid:row:column.</summary>
        sealed class Cell : Expr
        {
            public Expr Row = null!, Column = null!;
            public override uint Value(Machine m, uint[] frame)
            {
                m.Step();
                uint row = Row.Value(m, frame), column = Column.Value(m, frame);
                return m.Grid[row * Columns + column];
            }
            public override string Print() => $"grid:{Row.Print()}:{Column.Print()}";
        }

        /// <summary>(Nudge: addr x): a variable a method adds 3 to through its address, and gives back.</summary>
        sealed class Nudge : Expr
        {
            public Variable Variable = null!;
            public override uint Value(Machine m, uint[] frame)
            {
                m.Step();
                uint[] where = Variable.Global ? m.Globals : frame;
                return where[Variable.Slot] = unchecked(where[Variable.Slot] + 3);
            }
            public override string Print() => $"(Nudge: addr {Variable.Name})";
        }

        /// <summary>The same bits as the other kind of number.</summary>
        sealed class As : Expr
        {
            public Expr Operand = null!;
            public override uint Value(Machine m, uint[] frame) => Operand.Value(m, frame);
            public override string Print() => $"({Operand.Print()} as {(Kind == Kind.Int ? "int" : "u32")})";
        }

        /// <summary>
        /// (Fn0: 1 2), or the same method through the value that holds it, (mv_Fn0: 1 2), or one of
        /// a table's picked by a number that nothing in the call changes, (tbl0:(idx3 &amp; 1): 1 2).
        /// </summary>
        sealed class Call : Expr
        {
            public Method Method = null!;
            public List<Expr> Arguments = new();
            public List<ArrayRef> Pointers = new();
            public MethodValue? Through;
            public Expr? Pick;              // which of a table's
            public override uint Value(Machine m, uint[] frame)
            {
                Method called = Called(Method, Through, Pick, m, frame);
                uint[] callee = Enter(m, frame, called, Arguments, Pointers);
                foreach (Stmt s in called.Body) s.Run(m, callee);
                return called.Result!.Value(m, callee);
            }
            public override string Print() => $"({CalledName(Method, Through, Pick)}{PrintArguments(Arguments, Pointers)})";
        }

        static Method Called(Method named, MethodValue? through, Expr? pick, Machine m, uint[] frame) =>
            through == null || pick == null ? named : through.Methods[(int)(pick.Value(m, frame) & (uint)(through.Methods.Count - 1))];

        static string CalledName(Method named, MethodValue? through, Expr? pick) =>
            through == null ? named.Name : pick == null ? through.Name : $"{through.Name}:({pick.Print()} & {through.Methods.Count - 1})";

        /// <summary>(PeekInts: place): an array's element read through a pointer a method value gave back.</summary>
        sealed class Peek : Expr
        {
            public ArrayInfo Array = null!;
            public Expr Place = null!;
            public override uint Value(Machine m, uint[] frame)
            {
                m.Step();
                return m.Arrays[Array.Slot][Place.Value(m, frame) & (uint)(Array.Length - 1)];
            }
            public override string Print() => $"(Peek{Title(Array.Name)}{PrintArguments(new List<Expr> { Place }, new List<ArrayRef>())})";
        }

        /// <summary>call PokeInts: place value; an array's element written through a pointer a method value gave back.</summary>
        sealed class Poke : Stmt
        {
            public ArrayInfo Array = null!;
            public Expr Place = null!, Value = null!;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                uint place = Place.Value(m, frame), value = Value.Value(m, frame);
                m.Arrays[Array.Slot][place & (uint)(Array.Length - 1)] = Array.Kind == ArrayKind.U8 ? value & 255 : value;
            }
            public override void Print(StringBuilder sb, int depth) =>
                sb.Append(Tabs(depth)).Append($"call Poke{Title(Array.Name)}{PrintArguments(new List<Expr> { Place, Value }, new List<ArrayRef>())};\n");
        }

        /// <summary>(box.Get), (box.Sum), (box.Load: place) and box.sets: what a Box holds, read through its methods.</summary>
        sealed class BoxRead : Expr
        {
            public Box Box = null!;
            public string What = "";        // Get, Sum, Load, sets
            public Expr? Place;
            public override uint Value(Machine m, uint[] frame)
            {
                m.Step();
                uint[] box = m.Boxes[Box.Slot];
                switch (What)
                {
                    case "Get": return box[Box.Kept];
                    case "sets": return box[Box.Sets];
                    case "Load": return box[Box.Slots + (Place!.Value(m, frame) & 7)];
                    default:
                        uint total = 0;
                        for (int i = 0; i < 8; i++) total = unchecked(total + box[Box.Slots + i]);
                        return unchecked(total + box[Box.Kept]);
                }
            }
            public override string Print() =>
                What == "sets" ? $"{Box.Name}.sets" : $"({Box.Name}.{What}{(Place != null ? PrintArguments(new List<Expr> { Place }, new List<ArrayRef>()) : "")})";
            public override bool Simple => What == "sets";
        }

        /// <summary>call box.Set: value; call box.Add: value; call box.Store: place value;</summary>
        sealed class BoxWrite : Stmt
        {
            public Box Box = null!;
            public string What = "";
            public Expr? Place;
            public Expr Value = null!;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                uint[] box = m.Boxes[Box.Slot];
                uint place = Place?.Value(m, frame) ?? 0;
                uint value = Value.Value(m, frame);
                switch (What)
                {
                    case "Set":
                        box[Box.Kept] = value;
                        box[Box.Sets]++;
                        break;
                    case "Add": box[Box.Kept] = unchecked(box[Box.Kept] + value); break;
                    default: box[Box.Slots + (place & 7)] = value; break;
                }
            }
            public override void Print(StringBuilder sb, int depth)
            {
                var arguments = new List<Expr>();
                if (Place != null) arguments.Add(Place);
                arguments.Add(Value);
                sb.Append(Tabs(depth)).Append($"call {Box.Name}.{What}{PrintArguments(arguments, new List<ArrayRef>())};\n");
            }
        }

        static uint[] Enter(Machine m, uint[] frame, Method method, List<Expr> arguments, List<ArrayRef> pointers)
        {
            m.Step();
            var callee = new uint[method.Slots];
            for (int i = 0; i < arguments.Count; i++) callee[method.Parameters[i].Slot] = arguments[i].Value(m, frame);
            for (int i = 0; i < pointers.Count; i++)
                callee[method.Pointers[i].PointerSlot] = pointers[i].Fixed != null ? (uint)pointers[i].Fixed!.Slot : frame[pointers[i].PointerSlot];
            foreach (Variable v in method.Locals) callee[v.Slot] = v.Start;
            return callee;
        }

        static string PrintArguments(List<Expr> arguments, List<ArrayRef> pointers)
        {
            var parts = arguments.Select(a => a is Element or Cell ? $"({a.Print()})" : a.Print()).Concat(pointers.Select(p => p.Name)).ToList();
            return parts.Count == 0 ? "" : ": " + string.Join(" ", parts);
        }

        sealed class Condition
        {
            public string Op = "";
            public Expr Left = null!, Right = null!;
            public string? Joiner;      // and, or
            public Condition? Next;

            public bool Holds(Machine m, uint[] frame)
            {
                m.Step();
                uint a = Left.Value(m, frame), b = Right.Value(m, frame);
                bool signed = Left.Kind == Kind.Int;
                bool holds = Op switch
                {
                    "is" => a == b,
                    "is not" => a != b,
                    "<" => signed ? (int)a < (int)b : a < b,
                    "<=" => signed ? (int)a <= (int)b : a <= b,
                    ">" => signed ? (int)a > (int)b : a > b,
                    _ => signed ? (int)a >= (int)b : a >= b,
                };
                if (Next == null) return holds;
                // (PHI's and and or stop at the first side that decides it)
                return Joiner == "and" ? holds && Next.Holds(m, frame) : holds || Next.Holds(m, frame);
            }

            public string Print() => $"{Left.Print()} {Op} {Right.Print()}" + (Next != null ? $" {Joiner} {Next.Print()}" : "");
        }

        abstract class Stmt
        {
            public abstract void Run(Machine m, uint[] frame);
            public abstract void Print(StringBuilder sb, int depth);
            protected static string Tabs(int depth) => new('\t', depth);
        }

        sealed class Assign : Stmt
        {
            public Variable Target = null!;
            public string Op = "is";    // is, ++, --
            public Expr Value = null!;
            public bool Called;         // written call x is Method;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                uint[] where = Target.Global ? m.Globals : frame;
                // (x++ v is x is x + v: x is read before v is worked out, the left side first)
                uint old = where[Target.Slot];
                uint v = Value.Value(m, frame);
                uint made = Op switch { "++" => unchecked(old + v), "--" => unchecked(old - v), _ => v };
                where[Target.Slot] = Target.Kind == Kind.U8 ? made & 255 : made;
            }
            public override void Print(StringBuilder sb, int depth) =>
                sb.Append(Called ? $"{Tabs(depth)}call {Target.Name} is {Value.Print()[1..^1]};\n" : "").Append(Called ? "" : Line(depth));
            string Line(int depth) =>
                new StringBuilder().Append(Tabs(depth)).Append(Op == "is" ? $"{Target.Name} is {Value.Print()};\n" : $"{Target.Name}{Op} {Value.Print()};\n").ToString();
        }

        sealed class CellWrite : Stmt
        {
            public Cell Cell = null!;
            public Expr Value = null!;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                uint v = Value.Value(m, frame), row = Cell.Row.Value(m, frame), column = Cell.Column.Value(m, frame);
                m.Grid[row * Columns + column] = v;
            }
            public override void Print(StringBuilder sb, int depth) => sb.Append(Tabs(depth)).Append($"{Cell.Print()} is {Value.Print()};\n");
        }

        /// <summary>call SlideInts: addr ints:a addr ints:b 5; elements worked out of others that may be the same ones.</summary>
        sealed class Slide : Stmt
        {
            public ArrayInfo Array = null!;
            public Expr To = null!, From = null!;
            public int Count;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                uint[] cells = m.Arrays[Array.Slot];
                uint to = To.Value(m, frame), from = From.Value(m, frame);
                for (uint i = 0; i < Count; i++)
                {
                    uint moved = Binary.Work(Array.Slides, Array.Kind != ArrayKind.U32, cells[from + i], Array.By);
                    cells[to + i] = Array.Kind == ArrayKind.U8 ? moved & 255 : moved;
                }
            }
            public override void Print(StringBuilder sb, int depth) =>
                sb.Append(Tabs(depth)).Append($"call Slide{Title(Array.Name)}: addr {Array.Name}:{To.Print()} addr {Array.Name}:{From.Print()} {Count};\n");
        }

        /// <summary>int ta: value; in a block: a variable from here to the block's end, and set again each time the statement runs.</summary>
        sealed class Declare : Stmt
        {
            public Variable Target = null!;
            public Expr Value = null!;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                (Target.Global ? m.Globals : frame)[Target.Slot] = Value.Value(m, frame);
            }
            public override void Print(StringBuilder sb, int depth) =>
                sb.Append(Tabs(depth)).Append($"{(Target.Kind == Kind.Int ? "int" : "u32")} {Target.Name}: {Value.Print()};\n");
        }

        sealed class Store : Stmt
        {
            public ArrayRef Array = null!;
            public Expr Index = null!;
            public bool Masked;
            public Expr Value = null!;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                // (a store works out its value first, then where it goes)
                uint v = Value.Value(m, frame);
                uint i = Index.Value(m, frame);
                if (Masked) i &= (uint)(Array.Length - 1);
                Array.In(m, frame)[i] = Array.Kind == ArrayKind.U8 ? v & 255 : v;
            }
            public override void Print(StringBuilder sb, int depth)
            {
                string index = Masked ? $"({Index.Print()} & {Array.Length - 1})" : Index.Print();
                string value = Array.Kind == ArrayKind.U8 ? $"({Value.Print()} & 255)" : Value.Print();
                sb.Append(Tabs(depth)).Append($"{Array.Name}:{index} is {value};\n");
            }
        }

        sealed class If : Stmt
        {
            public Condition Condition = null!;
            public List<Stmt> Then = new();
            public List<Stmt>? Else;
            public override void Run(Machine m, uint[] frame)
            {
                if (Condition.Holds(m, frame)) foreach (Stmt s in Then) s.Run(m, frame);
                else if (Else != null) foreach (Stmt s in Else) s.Run(m, frame);
            }
            public override void Print(StringBuilder sb, int depth)
            {
                sb.Append(Tabs(depth)).Append($"if {Condition.Print()}\n");
                foreach (Stmt s in Then) s.Print(sb, depth + 1);
                sb.Append(Tabs(depth)).Append(";;\n");
                if (Else == null) return;
                sb.Append(Tabs(depth)).Append("else\n");
                foreach (Stmt s in Else) s.Print(sb, depth + 1);
                sb.Append(Tabs(depth)).Append(";;\n");
            }
        }

        /// <summary>when subject / is values ... / else ...: the first branch with the subject's value, or else.</summary>
        sealed class When : Stmt
        {
            public Expr Subject = null!;
            public List<(List<int> Values, List<Stmt> Body)> Branches = new();
            public List<Stmt>? Else;
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                int subject = (int)Subject.Value(m, frame);
                foreach (var (values, body) in Branches)
                    if (values.Contains(subject))
                    {
                        foreach (Stmt s in body) s.Run(m, frame);
                        return;
                    }
                if (Else != null) foreach (Stmt s in Else) s.Run(m, frame);
            }
            public override void Print(StringBuilder sb, int depth)
            {
                sb.Append(Tabs(depth)).Append($"when {Subject.Print()}\n");
                foreach (var (values, body) in Branches)
                {
                    sb.Append(Tabs(depth + 1)).Append("is ").Append(string.Join(" ", values)).Append('\n');
                    foreach (Stmt s in body) s.Print(sb, depth + 2);
                    sb.Append(Tabs(depth + 1)).Append(";;\n");
                }
                if (Else != null)
                {
                    sb.Append(Tabs(depth + 1)).Append("else\n");
                    foreach (Stmt s in Else) s.Print(sb, depth + 2);
                    sb.Append(Tabs(depth + 1)).Append(";;\n");
                }
                sb.Append(Tabs(depth)).Append(";;\n");
            }
        }

        sealed class BreakIf : Stmt
        {
            public Condition Condition = null!;
            public override void Run(Machine m, uint[] frame)
            {
                if (Condition.Holds(m, frame)) throw new Break();
            }
            public override void Print(StringBuilder sb, int depth) => sb.Append(Tabs(depth)).Append($"if {Condition.Print()} break;\n");
        }

        /// <summary>while int idx: 0; idx &lt; limit; idx++; with a limit of a few rounds.</summary>
        sealed class Loop : Stmt
        {
            public Variable Counter = null!;
            public Expr Limit = null!;
            public List<Stmt> Body = new();
            public override void Run(Machine m, uint[] frame)
            {
                uint[] where = Counter.Global ? m.Globals : frame;
                where[Counter.Slot] = 0;
                try
                {
                    while ((int)where[Counter.Slot] < (int)Limit.Value(m, frame))
                    {
                        m.Step();
                        foreach (Stmt s in Body) s.Run(m, frame);
                        where[Counter.Slot]++;
                    }
                }
                catch (Break) { }
            }
            public override void Print(StringBuilder sb, int depth)
            {
                sb.Append(Tabs(depth)).Append($"while int {Counter.Name}: 0; {Counter.Name} < {Limit.Print()}; {Counter.Name}++;\n");
                foreach (Stmt s in Body) s.Print(sb, depth + 1);
                sb.Append(Tabs(depth)).Append(";;\n");
            }
        }

        sealed class Log : Stmt
        {
            public string Tag = "";
            public List<Expr> Values = new();
            public override void Run(Machine m, uint[] frame)
            {
                m.Step();
                m.Output.Append(Tag);
                foreach (Expr e in Values)
                {
                    uint v = e.Value(m, frame);
                    m.Output.Append(' ').Append(e.Kind == Kind.Int ? ((int)v).ToString() : v.ToString());
                }
                m.Output.Append('\n');
                if (m.Output.Length > 200_000) throw new TooLong();
            }
            public override void Print(StringBuilder sb, int depth)
            {
                sb.Append(Tabs(depth)).Append($"log '{Tag}'");
                foreach (Expr e in Values) sb.Append(" ' ' ").Append(e.Simple ? e.Print() : e is Binary or Call or As or BoxRead or Nudge ? e.Print() : $"({e.Print()})");
                sb.Append(" '\\n';\n");
            }
        }

        sealed class CallStatement : Stmt
        {
            public Method Method = null!;
            public List<Expr> Arguments = new();
            public List<ArrayRef> Pointers = new();
            public MethodValue? Through;
            public Expr? Pick;
            public override void Run(Machine m, uint[] frame)
            {
                Method called = Called(Method, Through, Pick, m, frame);
                uint[] callee = Enter(m, frame, called, Arguments, Pointers);
                foreach (Stmt s in called.Body) s.Run(m, callee);
            }
            public override void Print(StringBuilder sb, int depth) =>
                sb.Append(Tabs(depth)).Append($"call {CalledName(Method, Through, Pick)}{PrintArguments(Arguments, Pointers)};\n");
        }

        // ================================================================ making a program

        sealed class Maker
        {
            readonly Random random;
            readonly ProgramTree tree = new();
            int counters, tags;

            // where statements are being made now
            Method? method;                              // null in the class's own code
            readonly List<(Variable Counter, int Rounds)> loops = new();   // the loops around, with a constant limit's rounds (0 if it isn't one)

            // names used again. A block is a method's (or the class's) own statements, a branch of an
            // if or a when, or a loop: blocks[^1] is the one being written. A variable declared in a
            // block is seen from there to the block's end, in it and the blocks inside it; its name
            // can be declared again wherever no earlier one of that name is seen. A loop can declare
            // a counter an earlier loop (not one around it) declared, and shares it.
            sealed class BlockNode { }
            readonly List<BlockNode> blocks = new();
            readonly List<(Variable Variable, BlockNode Block)> declared = new();   // in the method (or class code) being written
            readonly List<Variable> countersHere = new();
            static readonly string[] BlockNames = { "ta", "tb", "tc" };     // in methods
            static readonly string[] ClassBlockNames = { "ca", "cb", "cc" };  // in the class's own code (a method's own can't have a class variable's name)

            List<Variable> Seen() => declared.Where(d => blocks.Contains(d.Block)).Select(d => d.Variable).ToList();

            void StartCode()
            {
                blocks.Clear();
                declared.Clear();
                countersHere.Clear();
                blocks.Add(new BlockNode());
            }

            List<Stmt> Inner(int count, int depth)
            {
                blocks.Add(new BlockNode());
                List<Stmt> made = Block(count, depth);
                blocks.RemoveAt(blocks.Count - 1);
                return made;
            }

            static readonly uint[] Interesting =
            {
                0, 1, 2, 3, 4, 5, 7, 8, 9, 10, 15, 16, 31, 32, 60, 100, 127, 128, 255, 256, 641, 1000, 4095, 4096, 65535, 65536,
                1000000, 0x7FFFFFFE, 0x7FFFFFFF, 0x80000000, 0x80000001, 0xFFFFFF00, 0xFFFFFFFE, 0xFFFFFFFF,
            };

            public Maker(Random random) => this.random = random;

            static readonly string[] PlainOps = { "+", "+", "-", "*", "&", "|", "^", ">>" };

            bool Chance(int percent) => random.Next(100) < percent;
            T Pick<T>(IReadOnlyList<T> from) => from[random.Next(from.Count)];

            public ProgramTree MakeProgram()
            {
                for (int i = 0; i < 5; i++) tree.Globals.Add(new Variable { Name = $"gv{i}", Kind = Kind.Int, Global = true, Start = SomeNumber(Kind.Int) });
                for (int i = 0; i < 3; i++) tree.Globals.Add(new Variable { Name = $"hv{i}", Kind = Kind.U32, Global = true, Start = SomeNumber(Kind.U32) });
                // ones no method names: a loop in the class's own code may keep these in registers
                for (int i = 0; i < 4; i++) tree.Globals.Add(new Variable { Name = $"own{i}", Kind = Kind.Int, Global = true, Own = true, Start = SomeNumber(Kind.Int) });
                for (int i = 0; i < 2; i++) tree.Globals.Add(new Variable { Name = $"mine{i}", Kind = Kind.U32, Global = true, Own = true, Start = SomeNumber(Kind.U32) });
                // the fields of two Pairs, which are variables like any other but for their names
                tree.Globals.Add(new Variable { Name = "duo.first", Kind = Kind.Int, Global = true });
                tree.Globals.Add(new Variable { Name = "duo.second", Kind = Kind.U32, Global = true });
                tree.Globals.Add(new Variable { Name = "turned.first", Kind = Kind.U32, Global = true });
                tree.Globals.Add(new Variable { Name = "turned.second", Kind = Kind.Int, Global = true });
                // small ones, which hold 8 bits
                for (int i = 0; i < 2; i++) tree.Globals.Add(new Variable { Name = $"tiny{i}", Kind = Kind.U8, Global = true, Start = (uint)random.Next(256) });
                for (int i = 0; i < tree.Globals.Count; i++) tree.Globals[i].Slot = i;
                tree.Boxes.Add(new Box { Name = "numbers", Kind = Kind.Int, Slot = 0 });
                tree.Boxes.Add(new Box { Name = "counts", Kind = Kind.U32, Slot = 1 });
                tree.Arrays.Add(new ArrayInfo { Name = "ints", Kind = ArrayKind.Int, Length = 16, Slot = 0 });
                tree.Arrays.Add(new ArrayInfo { Name = "words", Kind = ArrayKind.U32, Length = 8, Slot = 1 });
                tree.Arrays.Add(new ArrayInfo { Name = "bytes", Kind = ArrayKind.U8, Length = 32, Slot = 2 });
                foreach (ArrayInfo a in tree.Arrays)
                {
                    a.Slides = Pick(PlainOps);
                    a.By = a.Slides == ">>" ? (uint)random.Next(0, 32) : SomeNumber(a.Element);
                }

                // the methods, last first: one calls only those made before it, so none reaches itself
                // (each is held in a method value as well, and the first of each kind gets a twin that
                // takes the same, the two in a table a number picks from)
                int functions = random.Next(2, 5), procedures = random.Next(1, 4);
                for (int i = 0; i < functions; i++) Add(MakeMethod($"Fn{i}", function: true));
                Twin("Tw0", tree.Methods[0]);
                int firstProcedure = tree.Methods.Count;
                for (int i = 0; i < procedures; i++) Add(MakeMethod($"Do{i}", function: false));
                Twin("Tv0", tree.Methods[firstProcedure]);

                method = null;
                StartCode();
                tree.Main.AddRange(Block(random.Next(8, 16), depth: 0));
                blocks.Clear();     // (what's logged at the end names no variable of a block)

                // at the end, everything there is: each class variable, and each array added up
                tree.Main.Add(new Log { Tag = $"end", Values = tree.Globals.Where(g => !g.Name.StartsWith("idx") && !g.InBlock).Select(g => (Expr)new Read { Variable = g, Kind = g.Kind }).ToList() });
                foreach (Box b in tree.Boxes)
                    tree.Main.Add(new Log
                    {
                        Tag = b.Name,
                        Values =
                        {
                            new BoxRead { Box = b, What = "Get", Kind = b.Kind },
                            new BoxRead { Box = b, What = "Sum", Kind = b.Kind },
                            new BoxRead { Box = b, What = "sets", Kind = Kind.Int },
                        },
                    });
                foreach (ArrayInfo a in tree.Arrays)
                {
                    Variable sum = tree.Globals.First(g => g.Kind == a.Element && g.Own && !g.InBlock);
                    Variable counter = NewCounter();
                    var element = new Element { Array = Whole(a), Index = new Read { Variable = counter, Kind = Kind.Int }, Kind = a.Element };
                    var times = new Binary { Op = "*", Kind = a.Element, Left = new Read { Variable = sum, Kind = a.Element }, Right = new Constant { Kind = a.Element, Number = 31 } };
                    tree.Main.Add(new Loop
                    {
                        Counter = counter,
                        Limit = new Constant { Kind = Kind.Int, Number = (uint)a.Length },
                        Body = { new Assign { Target = sum, Value = new Binary { Op = "+", Kind = a.Element, Left = times, Right = element } } },
                    });
                    tree.Main.Add(new Log { Tag = a.Name, Values = { new Read { Variable = sum, Kind = a.Element } } });
                }

                // and the grid, a row at a time
                Variable whole = tree.Globals.First(g => g.Kind == Kind.Int && g.Own && !g.InBlock), row = NewCounter(), column = NewCounter();
                Expr Reads(Variable v) => new Read { Variable = v, Kind = Kind.Int };
                Expr Number(int n) => new Constant { Kind = Kind.Int, Number = (uint)n };
                var adds = new Assign
                {
                    Target = whole,
                    Value = new Binary { Op = "+", Kind = Kind.Int, Left = new Binary { Op = "*", Kind = Kind.Int, Left = Reads(whole), Right = Number(31) },
                                         Right = new Cell { Kind = Kind.Int, Row = Reads(row), Column = Reads(column) } },
                };
                tree.Main.Add(new Loop { Counter = row, Limit = Number(Rows), Body = { new Loop { Counter = column, Limit = Number(Columns), Body = { adds } } } });
                tree.Main.Add(new Log { Tag = "grid", Values = { Reads(whole) } });
                return tree;
            }

            static ArrayRef Whole(ArrayInfo a) => new() { Name = a.Name, Fixed = a, Kind = a.Kind, Length = a.Length };

            void Add(Method made)
            {
                tree.Methods.Add(made);
                if (made.HasValueType) tree.MethodValues.Add(new MethodValue { Name = "mv_" + made.Name, Methods = { made } });
            }

            /// <summary>A second method that takes and gives what the first does, and a table of the two.</summary>
            void Twin(string name, Method first)
            {
                if (!first.HasValueType) return;
                Method twin = MakeMethod(name, first.Function, like: first);
                Add(twin);
                tree.MethodValues.Add(new MethodValue { Name = "tbl_" + first.Name, Methods = { first, twin } });
            }

            /// <summary>How a call of this method is made: by name, through the value that holds it, or through a table it's in.</summary>
            (MethodValue? Through, Expr? Pick) HowCalled(Method callee)
            {
                if (!Chance(45)) return (null, null);
                // (a method that takes nothing is called from a variable, (mv_Fn0), and not from a table:
                // (tbl_Fn0:1) is the method itself, which PHI says when it's built)
                bool takesNothing = callee.Parameters.Count + callee.Pointers.Count == 0;
                List<MethodValue> holding = tree.MethodValues.Where(v => v.Methods.Contains(callee) && (v.Methods.Count == 1 || !takesNothing)).ToList();
                if (holding.Count == 0) return (null, null);
                MethodValue through = Pick(holding);
                if (through.Methods.Count == 1) return (through, null);
                // (picked by a loop's counter, which nothing in a call changes, or by a number written there)
                Expr pick = loops.Count > 0 && Chance(70) ? new Read { Variable = Pick(loops).Counter, Kind = Kind.Int }
                                                            : new Constant { Kind = Kind.Int, Number = (uint)random.Next(0, 8) };
                return (through, pick);
            }

            Variable NewCounter()
            {
                // an earlier loop's counter, declared again: the two loops share it (not a loop around this one's)
                if (blocks.Count > 0 && Chance(45) && countersHere.Where(c => loops.All(l => l.Counter != c)).ToList() is { Count: > 0 } free)
                    return Pick(free);
                var counter = new Variable { Name = $"idx{counters++}", Kind = Kind.Int, Global = method == null };
                if (blocks.Count > 0) countersHere.Add(counter);
                if (method == null)
                {
                    counter.Slot = tree.Globals.Count;
                    tree.Globals.Add(counter);
                }
                else
                {
                    counter.Slot = method.Slots++;
                    method.Locals.Add(counter);
                }
                return counter;
            }

            Method MakeMethod(string name, bool function, Method? like = null)
            {
                var made = new Method { Name = name, Function = function, Changes = function && Chance(50) };
                method = made;
                int parameters = like?.Parameters.Count ?? random.Next(0, 4);
                for (int i = 0; i < parameters; i++)
                    made.Parameters.Add(new Variable { Name = $"par{i}", Kind = like?.Parameters[i].Kind ?? (Chance(70) ? Kind.Int : Kind.U32), Slot = made.Slots++ });
                int pointers = like?.Pointers.Count ?? random.Next(0, 3);
                for (int i = 0; i < pointers; i++)
                {
                    ArrayKind kind = like?.Pointers[i].Kind ?? Pick(tree.Arrays).Kind;
                    made.Pointers.Add(new ArrayRef { Name = $"ptr{i}", Kind = kind, Length = tree.Arrays.First(a => a.Kind == kind).Length, PointerSlot = made.Slots++ });
                }
                int locals = random.Next(1, 5);
                for (int i = 0; i < locals; i++)
                {
                    Kind kind = Chance(70) ? Kind.Int : Kind.U32;
                    made.Locals.Add(new Variable { Name = $"loc{i}", Kind = kind, Slot = made.Slots++, Start = SomeNumber(kind) });
                }
                StartCode();
                made.Body.AddRange(Block(random.Next(3, 9), depth: 0));
                // (its result is worked out at the method's own level: of the variables declared in
                // blocks it sees the ones declared there, whatever a block inside declared before)
                if (function) made.Result = Expression(Kind.Int, 2);
                blocks.Clear();
                method = null;
                return made;
            }

            uint SomeNumber(Kind kind)
            {
                uint any = Chance(55) ? (uint)random.Next(0, 20) : Chance(50) ? Pick(Interesting) : (uint)random.NextInt64(0, 0x100000000);
                // (an int's smallest number has no literal: 0 - 2147483648 doesn't fit on the way)
                return kind == Kind.Int && any == 0x80000000 ? 0x80000001 : any;
            }

            // ---------------------------------------------------------------- what can be read and written here

            List<Variable> Readable(Kind kind)
            {
                var all = tree.Globals.Where(g => g.Kind == kind && (!g.Own || method == null)
                                                  && (!g.Name.StartsWith("idx") || loops.Any(l => l.Counter == g))).ToList();
                // (in the class's own code, its own variables as often as all the others)
                if (method == null && Chance(50) && all.Any(g => g.Own)) all = all.Where(g => g.Own).ToList();
                all.RemoveAll(g => g.InBlock);
                if (method != null)
                    all.AddRange(method.Parameters.Concat(method.Locals).Where(v => v.Kind == kind && (!v.Name.StartsWith("idx") || loops.Any(l => l.Counter == v))));
                // (the ones declared in the blocks around, as often as all the others when there are any)
                List<Variable> seen = Seen().Where(v => v.Kind == kind).ToList();
                if (seen.Count > 0 && Chance(35)) return seen;
                all.AddRange(seen);
                return all;
            }

            /// <summary>Most functions change only their own variables; nothing changes a loop's counter.</summary>
            List<Variable> Writable(Kind kind)
            {
                var all = new List<Variable>();
                if (method == null || !method.Function || method.Changes)
                    all.AddRange(tree.Globals.Where(g => g.Kind == kind && !g.Name.StartsWith("idx") && (!g.Own || method == null)));
                all.RemoveAll(g => g.InBlock);
                if (method == null && Chance(50) && all.Any(g => g.Own)) all = all.Where(g => g.Own).ToList();
                if (method != null) all.AddRange(method.Parameters.Concat(method.Locals).Where(v => v.Kind == kind && !v.Name.StartsWith("idx")));
                all.AddRange(Seen().Where(v => v.Kind == kind));
                return all;
            }

            List<ArrayRef> ArraysHere()
            {
                var all = tree.Arrays.Select(Whole).ToList();
                if (method != null) all.AddRange(method.Pointers);
                return all;
            }

            List<Method> Callable(bool function) =>
                tree.Methods.Where(m => m != method && m.Function == function).ToList();   // (the one being made isn't in the list yet)

            // ---------------------------------------------------------------- expressions

            Expr Leaf(Kind kind)
            {
                List<Variable> readable = Readable(kind);
                List<ArrayRef> arrays = ArraysHere().Where(a => a.Element == kind).ToList();
                if (arrays.Count > 0 && Chance(25)) return ElementOf(Pick(arrays), 1);
                if (Chance(8) && tree.Arrays.Where(a => a.Element == kind).ToList() is { Count: > 0 } peeked)
                    return new Peek { Array = Pick(peeked), Kind = kind, Place = Expression(Kind.Int, 0) };
                if (Chance(12) && tree.Boxes.FirstOrDefault(b => b.Kind == kind) is Box box)
                {
                    string what = Pick(new[] { "Get", "Sum", "Load" });
                    return new BoxRead { Box = box, What = what, Kind = kind, Place = what == "Load" ? Expression(Kind.Int, 0) : null };
                }
                if (kind == Kind.Int && Chance(8)) return new Cell { Kind = kind, Row = Inside(Rows, 0), Column = Inside(Columns, 0) };
                if (kind == Kind.Int && Chance(5)) return new Read { Variable = Tiny(), Kind = kind };
                if (readable.Count > 0) return new Read { Variable = Pick(readable), Kind = kind };
                if (arrays.Count > 0) return ElementOf(Pick(arrays), 1);
                // nothing of this kind to read: the other kind's bits
                return new As { Kind = kind, Operand = Leaf(kind == Kind.Int ? Kind.U32 : Kind.Int) };
            }

            /// <summary>One of the variables that hold 8 bits.</summary>
            Variable Tiny() => Pick(tree.Globals.Where(g => g.Kind == Kind.U8).ToList());

            /// <summary>An index below length: a loop's counter that stays there, or anything masked into it.</summary>
            Expr Inside(int length, int depth)
            {
                var inside = loops.Where(l => l.Rounds > 0 && l.Rounds <= length).ToList();
                if (inside.Count > 0 && Chance(50)) return new Read { Variable = Pick(inside).Counter, Kind = Kind.Int };
                return new Binary { Op = "&", Kind = Kind.Int, Left = Expression(Kind.Int, depth), Right = new Constant { Kind = Kind.Int, Number = (uint)(length - 1) } };
            }

            Expr ElementOf(ArrayRef array, int depth)
            {
                // a loop's counter that stays inside the array is the index as it is
                var inside = loops.Where(l => l.Rounds > 0 && l.Rounds <= array.Length).ToList();
                if (inside.Count > 0 && Chance(50))
                    return new Element { Array = array, Kind = array.Element, Index = new Read { Variable = Pick(inside).Counter, Kind = Kind.Int } };
                return new Element { Array = array, Kind = array.Element, Masked = true, Index = Expression(Kind.Int, Math.Max(0, depth - 1)) };
            }

            Expr Expression(Kind kind, int depth)
            {
                if (depth <= 0 || Chance(15)) return Leaf(kind);
                int roll = random.Next(100);
                if (roll < 8) return new As { Kind = kind, Operand = Expression(kind == Kind.Int ? Kind.U32 : Kind.Int, depth - 1) };
                if (roll < 18 && kind == Kind.Int && Callable(function: true) is { Count: > 0 } functions)
                {
                    Method callee = Pick(functions);
                    var (through, pick) = HowCalled(callee);
                    return new Call { Kind = Kind.Int, Method = callee, Arguments = Arguments(callee, depth - 1), Pointers = PointersFor(callee), Through = through, Pick = pick };
                }
                if (roll >= 18 && roll < 22 && kind == Kind.Int && Writable(kind) is { Count: > 0 } nudged)
                    return new Nudge { Kind = kind, Variable = Pick(nudged) };

                Expr left = Expression(kind, depth - 1);
                string op = Pick(new[] { "+", "+", "-", "-", "*", "*", "&", "|", "^", "<<", ">>", "/", "/", "%", "%" });
                Expr right;
                switch (op)
                {
                    case "<<" or ">>":
                        right = new Constant { Kind = Kind.Int, Number = (uint)random.Next(0, 32) };
                        break;
                    case "/" or "%":
                        if (Chance(75))
                        {
                            // a constant: any but zero, and but -1 (the smallest int over it has no answer)
                            uint d = Chance(50) ? (uint)random.Next(1, 70) : SomeNumber(kind);
                            if (d == 0 || kind == Kind.Int && d == 0xFFFFFFFF) d = 7;
                            right = new Constant { Kind = kind, Number = d };
                        }
                        else
                        {
                            // 1 to 256, from anything
                            var low = new Binary { Op = "&", Kind = kind, Left = Expression(kind, depth - 1), Right = new Constant { Kind = kind, Number = 255 } };
                            right = new Binary { Op = "+", Kind = kind, Left = low, Right = new Constant { Kind = kind, Number = 1 } };
                        }
                        break;
                    default:
                        right = Chance(40) ? new Constant { Kind = kind, Number = SomeNumber(kind) } : Expression(kind, depth - 1);
                        break;
                }
                return new Binary { Op = op, Kind = kind, Left = left, Right = right };
            }

            List<Expr> Arguments(Method callee, int depth) =>
                callee.Parameters.Select(p => Expression(p.Kind, Math.Min(depth, 1))).ToList();

            /// <summary>An array of the kind and length each pointer parameter was made for.</summary>
            List<ArrayRef> PointersFor(Method callee) =>
                callee.Pointers.Select(p => Pick(ArraysHere().Where(a => a.Kind == p.Kind && a.Length == p.Length).ToList())).ToList();

            Condition MakeCondition(bool more = true)
            {
                Kind kind = Chance(70) ? Kind.Int : Kind.U32;
                var made = new Condition
                {
                    Op = Pick(new[] { "is", "is not", "<", "<=", ">", ">=" }),
                    Left = Expression(kind, 1),
                    Right = Chance(50) ? new Constant { Kind = kind, Number = SomeNumber(kind) } : Expression(kind, 1),
                };
                if (more && Chance(25))
                {
                    made.Joiner = Chance(50) ? "and" : "or";
                    made.Next = MakeCondition(more: false);
                }
                return made;
            }

            // ---------------------------------------------------------------- statements

            List<Stmt> Block(int count, int depth)
            {
                var block = new List<Stmt>();
                for (int i = 0; i < count; i++) block.Add(Statement(depth));
                return block;
            }

            Stmt Statement(int depth)
            {
                bool function = method is { Function: true };

                // a variable declared here, by a name no variable seen from here has
                if (blocks.Count > 0 && Chance(12))
                {
                    HashSet<string> taken = Seen().Select(v => v.Name).ToHashSet();
                    List<string> names = (method == null ? ClassBlockNames : BlockNames).Where(n => !taken.Contains(n)).ToList();
                    if (names.Count > 0)
                    {
                        Kind declaredKind = Chance(70) ? Kind.Int : Kind.U32;
                        Expr first = Expression(declaredKind, 2);      // (worked out before the name is there to read)
                        var made = new Variable { Name = Pick(names), Kind = declaredKind, Global = method == null, InBlock = true };
                        if (method == null)
                        {
                            made.Slot = tree.Globals.Count;
                            tree.Globals.Add(made);
                        }
                        else made.Slot = method.Slots++;
                        declared.Add((made, blocks[^1]));
                        return new Declare { Target = made, Value = first };
                    }
                }

                int roll = random.Next(100);

                if (roll < 14 && depth < 3)
                {
                    Variable counter = NewCounter();
                    int rounds = 0;
                    Expr limit;
                    if (Chance(70))
                    {
                        rounds = random.Next(1, 9);
                        limit = new Constant { Kind = Kind.Int, Number = (uint)rounds };
                    }
                    else
                    {
                        var low = new Binary { Op = "&", Kind = Kind.Int, Left = Expression(Kind.Int, 1), Right = new Constant { Kind = Kind.Int, Number = 7 } };
                        limit = new Binary { Op = "+", Kind = Kind.Int, Left = low, Right = new Constant { Kind = Kind.Int, Number = 1 } };
                    }
                    loops.Add((counter, rounds));
                    var loop = new Loop { Counter = counter, Limit = limit, Body = Inner(random.Next(1, 5), depth + 1) };
                    if (Chance(20)) loop.Body.Insert(random.Next(loop.Body.Count + 1), new BreakIf { Condition = MakeCondition() });
                    loops.RemoveAt(loops.Count - 1);
                    return loop;
                }
                if (roll < 19 && depth < 3)
                {
                    // a number from 0 to 15, or from -6 to 9: values close together (a table) or
                    // far apart (compared one at a time), some branches with several
                    Expr subject = new Binary { Op = "&", Kind = Kind.Int, Left = Expression(Kind.Int, 1), Right = new Constant { Kind = Kind.Int, Number = 15 } };
                    int shift = Chance(30) ? 6 : 0;
                    if (shift != 0) subject = new Binary { Op = "-", Kind = Kind.Int, Left = subject, Right = new Constant { Kind = Kind.Int, Number = (uint)shift } };
                    var pool = Enumerable.Range(-shift, 16).OrderBy(_ => random.Next()).Take(random.Next(2, 13)).ToList();
                    if (Chance(20)) pool.Add(random.Next(100, 100000));   // one far away: no table then
                    var made = new When { Subject = subject };
                    while (pool.Count > 0)
                    {
                        int take = Math.Min(pool.Count, Chance(70) ? 1 : random.Next(2, 4));
                        made.Branches.Add((pool.Take(take).ToList(), Inner(random.Next(1, 3), depth + 1)));
                        pool.RemoveRange(0, take);
                    }
                    if (Chance(60)) made.Else = Inner(random.Next(1, 3), depth + 1);
                    return made;
                }
                if (roll < 26 && depth < 3)
                {
                    var made = new If { Condition = MakeCondition(), Then = Inner(random.Next(1, 4), depth + 1) };
                    if (Chance(40)) made.Else = Inner(random.Next(1, 3), depth + 1);
                    return made;
                }
                if (roll < 40 && !function)
                {
                    if (Chance(15))
                    {
                        ArrayInfo poked = Pick(tree.Arrays);
                        return new Poke { Array = poked, Place = Expression(Kind.Int, 1), Value = Expression(poked.Element, 2) };
                    }
                    ArrayRef array = Pick(ArraysHere());
                    var inside = loops.Where(l => l.Rounds > 0 && l.Rounds <= array.Length).ToList();
                    if (inside.Count > 0 && Chance(50))
                        return new Store { Array = array, Index = new Read { Variable = Pick(inside).Counter, Kind = Kind.Int }, Value = Expression(array.Element, 2) };
                    return new Store { Array = array, Masked = true, Index = Expression(Kind.Int, 1), Value = Expression(array.Element, 2) };
                }
                if (roll < 46 && !function)
                {
                    Box box = Pick(tree.Boxes);
                    string what = Pick(new[] { "Set", "Add", "Store", "Store" });
                    return new BoxWrite { Box = box, What = what, Place = what == "Store" ? Expression(Kind.Int, 1) : null, Value = Expression(box.Kind, 2) };
                }
                if (roll < 54 && !function)
                {
                    var log = new Log { Tag = $"L{tags++}" };
                    int values = random.Next(1, 4);
                    for (int i = 0; i < values; i++) log.Values.Add(Expression(Chance(70) ? Kind.Int : Kind.U32, 2));
                    return log;
                }
                if (roll < 61 && !function && Callable(function: false) is { Count: > 0 } procedures && loops.Count < 2)
                {
                    Method callee = Pick(procedures);
                    var (through, pick) = HowCalled(callee);
                    return new CallStatement { Method = callee, Arguments = Arguments(callee, 2), Pointers = PointersFor(callee), Through = through, Pick = pick };
                }

                Kind kind = Chance(70) ? Kind.Int : Kind.U32;
                if (roll >= 61 && roll < 67 && Copy(kind) is Stmt copy) return copy;
                if (roll >= 67 && roll < 72 && !function && depth < 3 && loops.Count < 2) return Plain();
                if (roll >= 72 && roll < 76 && !function)
                {
                    Expr written = Expression(Kind.Int, 2);
                    Expr row = Inside(Rows, 1), column = Inside(Columns, 1);
                    return new CellWrite { Cell = new Cell { Kind = Kind.Int, Row = row, Column = column }, Value = written };
                }
                if (roll >= 76 && roll < 79 && !function)
                {
                    ArrayInfo slid = Pick(tree.Arrays);
                    int half = slid.Length / 2;
                    Expr to = Inside(half, 1), from = Inside(half, 1);
                    return new Slide { Array = slid, To = to, From = from, Count = random.Next(1, half + 1) };
                }
                if (roll >= 79 && roll < 83 && !function) return Small();
                List<Variable> writable = Writable(kind);
                if (writable.Count == 0)
                {
                    kind = kind == Kind.Int ? Kind.U32 : Kind.Int;
                    writable = Writable(kind);
                }
                if (writable.Count == 0)
                {
                    // (a function with nothing of its own to change: a test that does nothing)
                    return new If { Condition = MakeCondition(), Then = new List<Stmt>() };
                }
                var assign = new Assign { Target = Pick(writable), Op = Pick(new[] { "is", "is", "is", "++", "--" }), Value = Expression(kind, 3) };
                assign.Called = assign.Op == "is" && assign.Value is Call && Chance(50);
                return assign;
            }

            /// <summary>x is y; another variable as it is, or null when there's no other.</summary>
            Stmt? Copy(Kind kind)
            {
                List<Variable> writable = Writable(kind);
                if (writable.Count == 0) return null;
                Variable target = Pick(writable);
                List<Variable> readable = Readable(kind);
                if (readable.Count == 0) return null;
                Variable from = Pick(readable);
                return from == target ? null : new Assign { Target = target, Value = new Read { Variable = from, Kind = kind } };
            }

            /// <summary>A variable of 8 bits: anything cut to them, or an element or the other one added to it, which goes round at 256.</summary>
            Stmt Small()
            {
                Variable target = Tiny();
                int form = random.Next(3);
                Expr value = form switch
                {
                    0 => new Binary { Op = "&", Kind = Kind.Int, Left = Expression(Kind.Int, 2), Right = new Constant { Kind = Kind.Int, Number = 255 } },
                    1 => ElementOf(Whole(tree.Arrays[^1]), 1),
                    _ => new Read { Variable = Tiny(), Kind = Kind.Int },
                };
                return new Assign { Target = target, Value = value, Op = form == 0 ? "is" : Chance(30) ? "--" : "++" };
            }

            /// <summary>
            /// A loop over an array with one or two statements in it that are each as simple as they can be, which is what's
            /// done several elements at a time.
            /// </summary>
            Stmt Plain()
            {
                Variable counter = NewCounter();
                ArrayRef place = Pick(ArraysHere());
                int rounds = Chance(50) ? random.Next(1, place.Length + 1) : place.Length;
                loops.Add((counter, rounds));
                var body = new List<Stmt>();
                int count = random.Next(1, 3);
                for (int i = 0; i < count; i++)
                {
                    Expr item = At(place, counter);
                    int form = random.Next(4);
                    if (form == 0 && Writable(place.Element) is { Count: > 0 } writable) body.Add(new Assign { Target = Pick(writable), Op = "++", Value = item });
                    else if (form == 1 && place.Kind == ArrayKind.U8) body.Add(new Assign { Target = Tiny(), Op = "++", Value = item });
                    else body.Add(Simple(item, place.Element, counter, rounds));
                }
                loops.RemoveAt(loops.Count - 1);
                Expr limit = new Constant { Kind = Kind.Int, Number = (uint)rounds };
                if (rounds >= 8 && Chance(25))
                {
                    // (an element, which the loop itself may change)
                    var low = new Binary { Op = "&", Kind = Kind.Int, Left = ElementOf(Whole(tree.Arrays[0]), 1), Right = new Constant { Kind = Kind.Int, Number = 7 } };
                    limit = new Binary { Op = "+", Kind = Kind.Int, Left = low, Right = new Constant { Kind = Kind.Int, Number = 1 } };
                }
                return new Loop { Counter = counter, Limit = limit, Body = body };
            }

            /// <summary>The element a loop's counter is at.</summary>
            static Expr At(ArrayRef place, Variable counter) =>
                new Element { Array = place, Kind = place.Element, Index = new Read { Variable = counter, Kind = Kind.Int } };

            /// <summary>An array's element, worked out of another's and one more thing, in a plain loop.</summary>
            Stmt Simple(Expr item, Kind element, Variable counter, int rounds)
            {
                List<ArrayRef> fits = ArraysHere().Where(a => a.Element == element && a.Length >= rounds).ToList();
                string op = Pick(PlainOps);
                Expr right;
                if (op == ">>") right = new Constant { Kind = Kind.Int, Number = (uint)random.Next(0, 32) };
                else if (Chance(40)) right = At(Pick(fits), counter);
                else if (Chance(50)) right = new Constant { Kind = element, Number = SomeNumber(element) };
                else if (Readable(element) is { Count: > 0 } readable) right = new Read { Variable = Pick(readable), Kind = element };
                else right = new Constant { Kind = element, Number = 3 };
                return new Store
                {
                    Array = Pick(fits),
                    Index = new Read { Variable = counter, Kind = Kind.Int },
                    Value = new Binary { Op = op, Kind = element, Left = item, Right = right },
                };
            }
        }
    }
}
