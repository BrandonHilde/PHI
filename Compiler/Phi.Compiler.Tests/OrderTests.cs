using System.Text.RegularExpressions;
using Phi.Compiler;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// ARM's reads and writes of a class's memory are ordered in a program that may have another
    /// thread, as the memory model promises and x86 does by itself (A64Generator.Order.cs): a read
    /// is followed by dmb ishld, a write is stlur, a vec's has a barrier. What a pointer reaches,
    /// and a method's own variables, are read and written plainly, and so is everything in a
    /// program with one thread. Read from the listing of the method Run; that two threads see it
    /// so is tests/memory_order_program's.
    /// </summary>
    public class OrderTests
    {
        static string Run(string run, string more = "", bool threads = true)
        {
            string text = (threads ? "use user.threads;\n\n" : "") + "struct.Pt\n{\n\tint x;\n\tint y;\n}\n\nphi.T:Program\n{\n\tu32 flag: 0;\n\tu8 bytes[100];\n\ti16 halves[8];\n\tPt where;\n\tf64 ratio: 0.5;\n\tptr<u32> heap: 0;\n\texit 0;\n\n"
                + more + Writes + "\t[Run: int n: 0;]\n\t\tint total: 0;\n" + run + "\t[end: total]\n}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text), host: Host.MacOS);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string all = string.Join("\n", result.Units.Select(u => u.Text));
            Match found = Regex.Match(all, @"^M_T_Run:\r?\n(.*?)(?=^; ----|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
            Assert.True(found.Success, "no method Run in the listing");
            // (the lines of code, not the listing's notes)
            return string.Join("\n", found.Groups[1].Value.Split('\n').Where(l => !l.TrimStart().StartsWith(';')));
        }

        /// <summary>A method that writes each of the program's variables: one nothing writes has no barrier (Unwritten).</summary>
        const string Writes = "\t[Writes]\n\t\tflag is 1;\n\t\tbytes:1 is 1;\n\t\thalves:1 is 1;\n\t\twhere.x is 1;\n\t\tratio is 1.0;\n\t\theap is 0;\n\t[end]\n\n";

        static int Count(string code, string pattern) => Regex.Matches(code, pattern, RegexOptions.Multiline).Count;

        [Theory]
        // a class's variable, an element of its array, a field of its struct
        [InlineData("\t\ttotal is flag;\n", @"ldr w\d+, \[x16, VALUE_T_flag@PAGEOFF\]\s+dmb ishld")]
        [InlineData("\t\tflag is n as u32;\n", @"stlur w\d+, \[x16\]")]
        [InlineData("\t\tif n >= 0 and n < 100\n\t\t\ttotal is bytes:n;\n\t\t;;\n", @"ldrb w\d+, \[x\d+, \w+(, \w+)?\]\s+dmb ishld")]
        [InlineData("\t\tif n >= 0 and n < 100\n\t\t\tbytes:n is 7;\n\t\t;;\n", @"stlurb w\d+, \[x16\]")]
        [InlineData("\t\tif n >= 0 and n < 8\n\t\t\ttotal is halves:n;\n\t\t;;\n", @"ldrsh w\d+, \[x\d+, \w+, \w+ #1\]\s+dmb ishld")]
        [InlineData("\t\ttotal is where.y;\n", @"ldr w\d+, \[x16, VALUE_T_where\+4@PAGEOFF\]\s+dmb ishld")]
        [InlineData("\t\twhere.y is n;\n", @"stlur w\d+, \[x16, #4\]")]
        // a float: read as it is, written through x9
        [InlineData("\t\ttotal is ratio as int;\n", @"ldr d\d+, \[x16, VALUE_T_ratio@PAGEOFF\]\s+dmb ishld")]
        [InlineData("\t\tratio is 2.5;\n", @"fmov x9, d\d+[\s\S]*stlur x9, \[x16\]")]
        public void AClassMemoryIsOrdered(string run, string expected) => Assert.Matches(expected, Run(run));

        [Fact]
        public void APointersAndAMethodsAreNot()
        {
            string code = Run("\t\theap:n is 5;\n\t\ttotal is heap:(n + 1);\n");
            // (the pointer itself is a class's variable, read in order; what it reaches isn't)
            Assert.Equal(2, Count(code, @"dmb ishld"));
            Assert.Equal(0, Count(code, @"stlur"));
            Assert.Equal(1, Count(code, @"\bstr w\d+, \[x\d+, x\d+, lsl #2\]|\bstr w\d+, \[x\d+, w\d+, sxtw #2\]"));
        }

        [Fact]
        public void AProgramWithOneThreadIsPlain()
        {
            string code = Run("\t\ttotal is flag;\n\t\tflag is n as u32;\n\t\twhere.y is bytes:3;\n", threads: false);
            Assert.Equal(0, Count(code, @"dmb|stlur|ldapr|ldapur"));
        }

        [Fact]
        public void ATableNothingWritesHasNone()
        {
            // (written in as the program's data, never written after: its reads can't be seen out of order)
            string code = Run("\t\tif n >= 0 and n < 4\n\t\t\ttotal is table:n + flag;\n\t\t;;\n", "\tu32 table: 1 2 3 4;\n\n");
            Assert.Equal(1, Count(code, @"dmb ishld"));
            Assert.Matches(@"dmb ishld ; order VALUE_T_flag", code);
            // (one whose address is taken may be written through it)
            string reached = Run("\t\tif n >= 0 and n < 4\n\t\t\ttotal is table:n + flag;\n\t\t;;\n", "\tu32 table: 1 2 3 4;\n\tptr<u32> place: addr table;\n\n");
            Assert.Equal(2, Count(reached, @"dmb ishld"));
        }

        [Fact]
        public void AVecsHasABarrier()
        {
            const string vecs = "\tvec<u32> lanes;\n\n";
            string code = Run("\t\tvec<u32> v: lanes;\n\t\tlanes is v + v;\n", vecs);
            Assert.Matches(@"ldr q\d+, \[x16\]\s+dmb ishld", code);
            Assert.Matches(@"dmb ish\s+str q\d+", code);
        }
    }
}
