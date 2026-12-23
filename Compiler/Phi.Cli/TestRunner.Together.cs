using System.Text;
using System.Text.RegularExpressions;
using Phi.Compiler;
using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Cli
{
    /// <summary>
    /// Tests run together (all testing is, from 2026-11-30): the tests of a folder that can share
    /// a program are built as one for each system, a kernel for QEMU and a program for each of
    /// the others, where each was a build and a start of its own. What a test prints is found
    /// between two lines the suite prints around it ("=== suite begin NAME", "=== suite end
    /// NAME"), and compared with its NAME.expected as it is when it runs alone.
    ///
    /// Nothing is taken on trust from running together. A test passes that way or it runs alone
    /// afterwards, exactly as it did before, and what's reported for it then is that run: so a
    /// test that fails only in company (it left something behind, or the suite's build broke)
    /// still passes or fails on its own account, and the summary says how many ran alone.
    ///
    /// How a test becomes one of many, without a line of it moving (its errors' line numbers are
    /// its own): each is copied under its own file name, and the suite `use`s the copies in turn.
    /// A class's own statements run when the program starts, in the order the files are used,
    /// so the tests run one after the other with a file between each pair that prints the two
    /// lines. In a copy, a Kernel or Program class is a Library; the `exit 0;` that ends a
    /// program's code is blanked; and a struct, enum or class whose name another test of the
    /// suite has too is renamed in both (its name with the test's number after it), everywhere
    /// that file names it.
    ///
    /// What stays a test of its own: one with files beside it (input, a disk, a web server,
    /// machines, errors it must give, lines it must contain, a library to build), one that says
    /// how it must be run (# runs only on..., # takes up to..., # runs alone: why), one that isn't only its own code
    /// (it uses a file beside it, assembly, a system call, a C library), and one that touches
    /// what the others would see or that ends the program (the heap's counts, threads, ports,
    /// the system's calls, an exit that isn't its last line, an error nothing catches).
    /// </summary>
    public static partial class TestRunner
    {
        /// <summary>phi test --apart: every test is built and run alone, as before.</summary>
        public static bool Apart { get; set; }

        /// <summary>How many tests one program or kernel holds, at most.</summary>
        const int TogetherAtMost = 40;

        const string SuiteDone = "=== suite done";

        /// <summary>A test as one of a suite's: its text, what it declares, and what changes in its copy.</summary>
        sealed class Joined
        {
            public string File = "", Name = "", Text = "";
            public List<Token> Tokens = new();
            public HashSet<string> Declares = new();
            public HashSet<string> TypeNames = new();      // the names its structs and methods that take types give those types (Item)
            public List<(Span Span, string With)> Edits = new();
            public bool Catches, Volatile, Program, Kernel;
        }

        /// <summary>What says a test must be run its own way, or touches what the tests after it would see.</summary>
        static readonly Regex NotTogether = new(
            @"^#\s*(runs only on|runs alone|runs phi|library:|takes up to|needs )"                                    // how it's to be run (not "runs only in 32 and 64 bits": a suite is)
            + @"|\b(OS|Bootloader|Heap|Mem|Threads|Cores|Process|Supervisor|Mailbox|Paging|Frames)\s*\."     // the system, memory, other threads
            + @"|^\s*(out|outw|outd|ask|atomic|locked|free)\b|\b(in|inw|ind)\s*\(|\bisr\b|\block\s+\w+\s*;|\bat\s+0x",
            RegexOptions.Multiline);

        static readonly Dictionary<string, Joined?> joined = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The test as one of many, or null when it's to be run alone.</summary>
        static Joined? AsOneOfMany(string phiFile)
        {
            string full = Path.GetFullPath(phiFile);
            if (joined.TryGetValue(full, out Joined? known)) return known;
            return joined[full] = Read(full);

            static Joined? Read(string file)
            {
                string dir = Path.GetDirectoryName(file)!;
                string name = Path.GetFileNameWithoutExtension(file);
                if (!Regex.IsMatch(name, "^[a-z_][a-z0-9_]*$") || Parser.ReservedWords.Contains(name)) return null;   // (it's used by its name)
                if (name.StartsWith(BenchCheck.Prefix, StringComparison.OrdinalIgnoreCase) || name.StartsWith("phi_", StringComparison.Ordinal)) return null;
                // anything beside it but what it must print (and what it did print, kept from a run)
                foreach (string other in Directory.EnumerateFileSystemEntries(dir, name + ".*"))
                {
                    string rest = Path.GetFileName(other)[name.Length..];
                    if (rest == ".phi" || rest.EndsWith(".expected", StringComparison.Ordinal) || rest.EndsWith(".actual", StringComparison.Ordinal)) continue;
                    return null;
                }
                string expected = Path.Combine(dir, name + ".expected");
                if (!System.IO.File.Exists(expected) || System.IO.File.ReadAllText(expected).Contains("PHI: ")) return null;

                string text = System.IO.File.ReadAllText(file);
                if (NotTogether.IsMatch(text)) return null;

                var diagnostics = new DiagnosticBag();
                var source = new SourceFile(file, text);
                ProgramNode syntax;
                List<Token> tokens;
                try
                {
                    syntax = Parser.Parse(source, diagnostics);
                    tokens = new Lexer(source, new DiagnosticBag()).Lex();
                }
                catch (Exception e) when (e is not OutOfMemoryException) { return null; }
                if (diagnostics.HasErrors) return null;
                if (syntax.RawBlocks.Count + syntax.SysCalls.Count + syntax.Libraries.Count + syntax.OutsideFunctions.Count > 0) return null;
                // (a file beside it that it uses is part of it, and may be part of another test too)
                foreach (UseDecl use in syntax.Uses)
                {
                    string beside = Path.Combine(dir, use.Path.Replace('.', Path.DirectorySeparatorChar));
                    if (System.IO.File.Exists(beside + ".phi") || System.IO.File.Exists(beside + ".philib")) return null;
                }

                var made = new Joined { File = file, Name = name, Text = text, Tokens = tokens };
                List<ClassDecl> own = syntax.Classes.Where(c => c.ForStruct == null).ToList();
                if (own.Any(c => c.Base is not (Binder.LibraryBase or Binder.Kernel32Base or Binder.ProgramBase))) return null;
                made.Program = own.Any(c => c.Base == Binder.ProgramBase);
                made.Kernel = own.Any(c => c.Base == Binder.Kernel32Base);
                if (made.Program && made.Kernel || own.Count(c => c.Base != Binder.LibraryBase) > 1) return null;

                // the exit that ends a program's own code is the one exit a test of many may have
                ClassDecl? main = own.FirstOrDefault(c => c.Base == Binder.ProgramBase);
                Stmt? last = main?.Body.LastOrDefault();
                foreach (ExitStmt exit in SyntaxWalker.Nodes(syntax).OfType<ExitStmt>())
                {
                    if (exit != last || exit.Code is not NumberExpr { Value: 0 }) return null;
                    int end = exit.Span.End;
                    while (end < text.Length && text[end] is ' ' or '\t') end++;
                    if (end < text.Length && text[end] == ';') end++;       // (its ; with it, if that isn't in its span)
                    made.Edits.Add((Span.FromBounds(exit.Span.Start, Math.Max(end, exit.Span.End)), new string(' ', Math.Max(end, exit.Span.End) - exit.Span.Start)));
                }
                foreach (ClassDecl c in own.Where(c => c.Base != Binder.LibraryBase))
                    made.Edits.Add((c.BaseSpan, Binder.LibraryBase));

                foreach (StructDecl s in syntax.Structs) made.Declares.Add(s.Name);
                foreach (StructTemplate t in syntax.Templates) made.Declares.Add(t.Name);
                foreach (StructTemplate t in syntax.Templates) made.TypeNames.UnionWith(t.Parameters.Select(p => p.Name));
                foreach (MethodTemplate t in syntax.MethodTemplates) made.TypeNames.UnionWith(t.Parameters.Select(p => p.Name));
                foreach (StructAlias a in syntax.StructAliases) made.Declares.Add(a.Name);
                foreach (EnumDecl e in syntax.Enums) made.Declares.Add(e.Name);
                foreach (ClassDecl c in own) made.Declares.Add(c.Name);
                made.Catches = SyntaxWalker.Nodes(syntax).Any(n => n is ThrowsExpr or ThrowStmt);
                made.Volatile = Regex.IsMatch(text, @"\bvolatile\b");
                return made;
            }
        }

        /// <summary>The test's copy for a suite: its text with its edits, and each name in the map renamed wherever the file names it.</summary>
        static string CopyFor(Joined test, Dictionary<string, string> renamed)
        {
            var changes = new List<(Span Span, string With)>(test.Edits);
            if (renamed.Count > 0)
                foreach (Token t in test.Tokens)
                    if (t.Kind == TokenKind.Identifier && renamed.TryGetValue(t.Text, out string? now)
                        && !test.Edits.Any(e => e.Span.Start <= t.Span.Start && t.Span.End <= e.Span.End))
                        changes.Add((t.Span, now));
            var sb = new StringBuilder();
            int at = 0;
            foreach (var (span, with) in changes.OrderBy(c => c.Span.Start))
            {
                if (span.Start < at) continue;
                sb.Append(test.Text, at, span.Start - at).Append(with);
                at = span.End;
            }
            return sb.Append(test.Text, at, test.Text.Length - at).ToString();
        }

        /// <summary>
        /// Runs together the runs that can be; gives the ones that passed that way (a test's file,
        /// and its mode's name or ""). The rest run alone, as every one did before.
        /// </summary>
        static HashSet<(string File, string Mode)> RunTogether(IReadOnlyList<(string File, Mode? Mode)> runs, TimeSpan timeout)
        {
            var passed = new HashSet<(string, string)>();
            var groups = new Dictionary<string, List<(Joined Test, Mode? Mode)>>();
            foreach (var (file, mode) in runs)
            {
                if (mode != null && (mode.Card != null || mode.Disk != null || mode.Debugger)) continue;
                if (mode != null && mode.Host == Host.PhiOS && mode != BothModes[1]) continue;      // (not 16-bit: a program of 64 KB holds few)
                if (AsOneOfMany(file) is not Joined test) continue;
                bool kernel = mode == null || mode.Host == Host.PhiOS;
                if (kernel ? test.Program : test.Kernel) continue;
                // (a program that catches errors, or has a volatile, is built another way all through:
                // tests that don't are kept among themselves, so each is built as it is alone)
                string key = $"{(kernel ? "kernel" : mode!.Host.FlagName())}{(test.Catches ? " catching" : "")}{(test.Volatile ? " volatile" : "")}";
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new();
                list.Add((test, mode));
            }

            int programs = 0, joinedRuns = 0;
            foreach (var (key, list) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                // (one test in two modes, a kernel and a library both: one suite can't use a file twice)
                foreach (var part in list.GroupBy(x => x.Mode?.Name ?? "").SelectMany(g => g.Chunk(TogetherAtMost)))
                {
                    if (part.Length < 2) continue;
                    joinedRuns += part.Length;
                    programs += TryTogether(key.Split(' ')[0], part.ToList(), timeout, passed);
                }
            }
            if (joinedRuns > 0)
            {
                Console.WriteLine($"together: {passed.Count} of {runs.Count} runs passed as {programs} programs and kernels"
                    + (joinedRuns > passed.Count ? $"; {joinedRuns - passed.Count} that didn't run alone below, with the {runs.Count - joinedRuns} that always do" : $"; the other {runs.Count - joinedRuns} run alone below"));
            }
            return passed;
        }

        /// <summary>
        /// One suite of these tests, built and run; those that printed what they must are added to
        /// passed. A suite that doesn't build is tried as two halves (one test's trouble with the
        /// others is then that half's), and what comes after a test that stopped the suite is run
        /// as a suite again. Gives how many suites were built and run.
        /// </summary>
        static int TryTogether(string way, List<(Joined Test, Mode? Mode)> tests, TimeSpan timeout, HashSet<(string, string)> passed)
        {
            if (tests.Count < 2) return 0;
            Joined first = tests[0].Test;
            string dir = Path.GetDirectoryName(first.File)!;
            string modeName = tests[0].Mode?.Name ?? "";
            string folder = Path.Combine(dir, "build", "together", $"{way}{(modeName.Length > 0 && modeName != way ? "." + modeName : "")}.{first.Name}");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);

            // a name two tests declare is each one's own, with the test's number after it
            var declaredBy = tests.SelectMany((t, i) => t.Test.Declares.Select(n => (Name: n, Index: i))).ToLookup(x => x.Name, x => x.Index);
            // (and one that's another test's name for a type it takes: a struct Item beside a Stack<Item>)
            HashSet<string> typeNames = tests.SelectMany(t => t.Test.TypeNames).ToHashSet();
            var uses = new StringBuilder();
            for (int i = 0; i < tests.Count; i++)
            {
                Joined t = tests[i].Test;
                var renamed = t.Declares.Where(n => declaredBy[n].Count() > 1 || typeNames.Contains(n) || n.StartsWith("Phi", StringComparison.Ordinal))
                    .ToDictionary(n => n, n => $"{n}_t{i}");
                File.WriteAllText(Path.Combine(folder, t.Name + ".phi"), CopyFor(t, renamed));
                string between = (i > 0 ? $"\\n=== suite end {tests[i - 1].Test.Name}\\n" : "") + $"=== suite begin {t.Name}\\n";
                File.WriteAllText(Path.Combine(folder, $"phi_mark_{i}.phi"), $"phi.PhiMark{i}:Library\n{{\n\tlog '{between}';\n}}\n");
                uses.Append($"use phi_mark_{i};\nuse {t.Name};\n");
            }
            string ending = $"\tlog '\\n=== suite end {tests[^1].Test.Name}\\n{SuiteDone}\\n';\n";
            bool kernel = way == "kernel";
            string suite = Path.Combine(folder, "phi_suite.phi");
            File.WriteAllText(suite, uses + (kernel ? $"\nphi.PhiSuite:Kernel\n{{\n{ending}}}\n" : $"\nphi.PhiSuite:Program\n{{\n{ending}\texit 0;\n}}\n"));

            Host host = tests[0].Mode?.Host ?? Host.PhiOS;
            string outDir = Path.Combine(folder, "build");
            BuildResult build;
            try { build = kernel ? Builder.Build(suite, outDir) : Builder.Build(suite, outDir, host: host); }
            catch (Exception e) when (e is InvalidOperationException or NullReferenceException or ArgumentException or KeyNotFoundException or IOException) { build = new BuildResult { Errors = { e.Message } }; }
            if (!build.Success)
            {
                // (what one test can't share with the others: found by halves, down to the test)
                if (Environment.GetEnvironmentVariable("PHI_TEST_WHY") == "1")
                    Console.Error.WriteLine($"why apart ({way}, {tests.Count} from {first.Name}): {build.Errors.FirstOrDefault()}");
                int half = tests.Count / 2;
                return 1 + TryTogether(way, tests.Take(half).ToList(), timeout, passed) + TryTogether(way, tests.Skip(half).ToList(), timeout, passed);
            }

            // (each test's own time, were they all to need it, would be hours: a few seconds each is plenty for what passes)
            TimeSpan limit = TimeSpan.FromSeconds(Math.Max(timeout.TotalSeconds, 20) + 2 * tests.Count);
            string output;
            if (kernel)
                output = Qemu.RunHeadless(build.ImagePath, limit, text => text.Contains(SuiteDone)).Serial;
            else
                output = HostRunner.Run(build.ExecutablePath!, host, limit).Output;
            output = output.Replace("\r\n", "\n");
            File.WriteAllText(Path.Combine(folder, "printed.txt"), output);     // (what the suite printed, to look at when a test of it didn't pass)
            bool why = Environment.GetEnvironmentVariable("PHI_TEST_WHY") == "1";

            int again = tests.Count;        // where a suite of what's left starts, when this one stopped early
            for (int i = 0; i < tests.Count; i++)
            {
                var (test, mode) = tests[i];
                string begin = $"=== suite begin {test.Name}\n", end = $"\n=== suite end {test.Name}\n";
                int from = output.IndexOf(begin, StringComparison.Ordinal);
                if (from < 0)                                   // (the suite stopped before it)
                {
                    if (why) Console.Error.WriteLine($"why apart ({way}): the suite from {first.Name} stopped before {test.Name}");
                    again = i;
                    break;
                }
                from += begin.Length;
                // (a test that printed nothing has its end where its begin ended)
                int to = output.IndexOf(end, Math.Max(0, from - 1), StringComparison.Ordinal);
                if (to < 0)                                     // (it stopped the suite: it runs alone, and what's after it together again)
                {
                    if (why) Console.Error.WriteLine($"why apart ({way}): {test.Name} stopped the suite from {first.Name} ({folder}/printed.txt)");
                    again = i + 1;
                    break;
                }
                string variant = mode == null ? test.Name : $"{test.Name}.{mode.Name}";
                string expectedFile = ExpectedFile(dir, test.Name, variant, mode?.Host);
                if (!File.Exists(expectedFile)) continue;
                string printed = to >= from ? output[from..to] : "";
                if (Normalize(printed) == Normalize(File.ReadAllText(expectedFile)))
                    passed.Add((test.File, mode?.Name ?? ""));
                else if (why)
                    Console.Error.WriteLine($"why apart ({way}): {test.Name} printed something else in the suite from {first.Name} ({folder}/printed.txt)");
            }
            // (it stopped before its first test began, so it would again, as a program that can't
            // start does, a C library it was built against being missing: they all run alone. Until
            // 2026-12-01 it was run again as the suite of what's left, which was all of it, forever.)
            if (again == 0) return 1;
            int more = again < tests.Count - 1 ? TryTogether(way, tests.Skip(again).ToList(), timeout, passed) : 0;
            return 1 + more;
        }
    }
}
