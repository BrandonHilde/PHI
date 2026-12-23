// What the C# compiler makes of source files, as text, to compare with the port's (Compiler/phi/treedump.phi,
// which takes the same arguments):
//
//   dump FILE.phi           one file's tree, and what's said about it
//   dump LIST               a hash of that for each file a list names
//   dump LIST time          how long reading them all takes
//   dump FILE.phi SYSTEM    the whole program a file is, with all it uses, on a system
//   dump LIST SYSTEM        (macos, linux, linux64, windows, windows64, phios)
//   dump LIST SYSTEM time
//   dump FILE.phi SYSTEM STAGE, dump LIST SYSTEM STAGE    what the binder makes of it too, up to a stage (Bound.cs)
//   dump LIST SYSTEM bound                                0 for each file that binds without an error, 1 for another
//   dump builtins           the built-ins' table
//   dump FILE.phi fold      each expression's value, if it's known when it's built, for types given in turn
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Phi.Compiler;
using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

bool timed = args.Length > 1 && args[^1] == "time";
bool fold = args.Length > 1 && args[1] == "fold";
string? stage = args.Length > 2 && args[2] != "time" ? args[2] : null;
Host? whole = args.Length > 1 && args[1] != "time" && !fold ? args[1] switch
{
    "phios" => Host.PhiOS, "linux" => Host.Linux, "linux64" => Host.Linux64, "windows" => Host.Windows, "windows64" => Host.Windows64, _ => Host.MacOS,
} : null;
var output = new BufferedStream(Console.OpenStandardOutput(), 1 << 20);
void Write(string s) => output.Write(Encoding.UTF8.GetBytes(s));

MethodInfo parseWithUses = typeof(PhiCompiler).GetMethod("ParseWithUses", BindingFlags.NonPublic | BindingFlags.Static)!;
ProgramNode Read(SourceFile file, DiagnosticBag bag)
{
    if (whole == null) return Parser.Parse(file, bag);
    try
    {
        return (ProgramNode)parseWithUses.Invoke(null, new object?[]
        {
            file, null, bag, new Dictionary<string, (SourceFile, UseDecl)>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<UseDecl, (SourceFile, SourceFile)>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, whole.Value, false, null, null,
        })!;
    }
    catch (TargetInvocationException e) { throw e.InnerException!; }
}

string Tree(string path)
{
    var bag = new DiagnosticBag();
    ProgramNode program = Read(SourceFile.Load(path), bag);
    if (whole != null) program.Uses.Clear();    // (their places are in many files)
    var dump = new Dump();
    dump.Program(program);
    if (stage != null && !bag.HasErrors)
    {
        dump.o.Clear();
        new Bound(program, bag, whole!.Value, stage, dump.o);
        if ((stage.StartsWith("ir:") || stage.StartsWith("asm")) && !bag.HasErrors) return dump.o.ToString();
        dump.bound = stage is "all" or "bound" || stage.StartsWith("ir:") || stage.StartsWith("asm");
        if (!dump.bound || !bag.HasErrors) dump.Program(program);
    }
    dump.Said(bag);
    return dump.o.ToString();
}

if (args[0] == "builtins")
    foreach (BuiltinFunction b in Builtins.Functions)
        Write($"{b.Name} {b.Label} [{string.Join(" ", b.Aliases)}] ({string.Join(" ", b.Parameters.Select((p, i) => p + (b.TextParameters.Contains(i) ? "'" : b.BufferParameters.Contains(i) ? "&" : "")))}) " +
              $"{(b.Returns ? b.ResultType.ToString() : "-")} {b.FailsWhen} {b.OnHost} {(b.OnPhiOS ? "phios" : "")} {b.InKernel} {b.InKernelUse} {b.OnlyIn} {b.FloatInstruction} {b.FloatRounding}\n");
else if (fold)
{
    ProgramNode program = Parser.Parse(SourceFile.Load(args[0]), new DiagnosticBag());
    var types = new[] { PhiType.Int, PhiType.U32, PhiType.I64, PhiType.U64, PhiType.Int, PhiType.U8, PhiType.Bool };
    int at = 0;
    foreach (Expr e in SyntaxWalker.Nodes(program).OfType<Expr>()) e.Type = types[at++ % types.Length];
    foreach (Expr e in SyntaxWalker.Nodes(program).OfType<Expr>()) Write($"{e.Span.Start} {(ConstantFolder.Evaluate(e) is long v ? v.ToString() : "-")}\n");
}
else if (args[0].EndsWith(".phi")) Write(Tree(args[0]));
else if (timed)
{
    List<SourceFile> files = File.ReadAllLines(args[0]).Select(SourceFile.Load).ToList();
    for (int round = 0; round < 3; round++)
    {
        var watch = Stopwatch.StartNew();
        long classes = files.Sum(f => (long)Read(new SourceFile(f.Path, f.Text), new DiagnosticBag()).Classes.Count);
        Write($"{files.Count} files, {classes} classes: {watch.ElapsedMilliseconds} ms\n");
    }
}
else
    foreach (string path in File.ReadAllLines(args[0]))
    {
        string text;
        try { text = Tree(path); }
        catch (Exception e) { text = "crash " + e.GetType().Name; }
        if (stage == "bound")       // (0 for one that binds: what compare.py --bent starts from)
        {
            Write($"{(text.StartsWith("program") ? 0 : 1)} {text.Length} {path}\n");
            continue;
        }
        ulong hash = 14695981039346656037;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        foreach (byte b in bytes) hash = (hash ^ b) * 1099511628211;
        Write($"{hash:x} {bytes.Length} {path}\n");
    }
output.Flush();
