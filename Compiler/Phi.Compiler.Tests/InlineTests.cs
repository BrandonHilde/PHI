using System.Text.RegularExpressions;
using Phi.Compiler;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// x64's small methods put in where they're called (IrInline, as ARM's are, with x64's own
    /// measure of how much: 12 instructions a call, 48 for a call in a loop, the methods put in
    /// inside one counted with it), and its frame's slots used again once a value's life is over
    /// (RegisterAllocator). What a program does either way is the tests' own programs' to say
    /// (opt_inline_program, inline_errors_program); these read the listing.
    /// </summary>
    public class InlineTests
    {
        const string Puts =
            "\tu8 buffer[64];\n\texit 0;\n\n" +
            "\t[Put16: int pos: 0; u32 value: 0;]\n\t\tbuffer:pos is (value >> 8) as u8;\n\t\tbuffer:(pos + 1) is value as u8;\n\t[end]\n\n" +
            "\t[Put32: int pos: 0; u32 value: 0;]\n\t\tbuffer:pos is value >> 24;\n\t\tbuffer:(pos + 1) is (value >> 16) as u8;\n" +
            "\t\tbuffer:(pos + 2) is (value >> 8) as u8;\n\t\tbuffer:(pos + 3) is value as u8;\n\t[end]\n\n";

        /// <summary>The listing of one method of the program T: from its label to the next method's.</summary>
        static string Method(string methods, string name, Host host = Host.Linux64)
        {
            string text = "phi.T:Program\n{\n" + Puts + methods + "}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text), host: host);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string all = string.Join("\n", result.Units.Select(u => u.Text));
            Match found = Regex.Match(all, $@"^M_T_{name}:\r?\n(.*?)(?=^M_|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
            Assert.True(found.Success, $"no method {name} in the listing");
            return found.Groups[1].Value;
        }

        [Fact]
        public void PutsASmallMethodInWhereALoopCallsIt()
        {
            string fill = Method("\t[Fill]\n\t\twhile int i: 0; i < 10; i++;\n\t\t\tcall Put32: i * 6 i as u32;\n\t\t\tcall Put16: i * 6 + 4 i as u32;\n\t\t;;\n\t[end]\n", "Fill");
            Assert.DoesNotContain("call M_T_Put", fill);
            // (its six stores are there, once or in two ways of the loop; their checks are RangesTests' to count)
            Assert.True(Regex.Matches(fill, @"mov byte \[").Count >= 6, "the methods' stores aren't in Fill");
        }

        [Fact]
        public void OutsideALoopOnlyTheSmallest()
        {
            // Mix is under 12 instructions and Put16 over (15, its two checks among them): a call
            // that isn't in a loop takes only the first
            string methods = "\t[Mix: u32 value: 0; : u32]\n\t[end: (value >> 3) ^ value * 31]\n\n" +
                             "\t[Once: u32 seed: 0;]\n\t\tcall Put16: 4 (Mix: seed);\n\t[end]\n";
            string once = Method(methods, "Once");
            Assert.Contains("call M_T_Put16", once);
            Assert.DoesNotContain("call M_T_Mix", once);
        }

        [Fact]
        public void CountsTheMethodsPutInInsideOne()
        {
            // Both is small itself, but its two calls come to more than a loop's 48 with it: Put32
            // goes in (the first), and what's left isn't enough for the next
            string methods = "\t[Both: int pos: 0; u32 value: 0;]\n\t\tcall Put32: pos value;\n\t\tcall Put32: pos + 4 value;\n\t\tcall Put32: pos + 8 value;\n\t[end]\n\n" +
                             "\t[Fill]\n\t\twhile int i: 0; i < 5; i++;\n\t\t\tcall Both: i * 12 i as u32;\n\t\t;;\n\t[end]\n";
            string fill = Method(methods, "Fill");
            Assert.DoesNotContain("call M_T_Both", fill);
            Assert.Contains("call M_T_Put32", fill);
            Assert.True(Regex.Matches(fill, "call M_T_Put32").Count < 3, "none of Both's calls was put in");
        }

        [Fact]
        public void LeavesThirtyTwoBitCallsAsTheyAre()
        {
            string fill = Method("\t[Fill]\n\t\twhile int i: 0; i < 10; i++;\n\t\t\tcall Put16: i * 2 i as u32;\n\t\t;;\n\t[end]\n", "Fill", Host.Linux);
            Assert.Contains("call M_T_Put16", fill);
        }

        [Fact]
        public void UsesAFramesSlotsAgain()
        {
            // thirty statements, each with five values kept across calls: more than the registers
            // a call leaves alone, so some are in the frame; each statement's are done with before
            // the next's begin, so the frame is one statement's (it was all thirty's: 752 bytes)
            string lines = string.Concat(Enumerable.Range(0, 30).Select(k => $"\t\ttotal++ (Six: (G: {k}) (G: {k + 1}) (G: {k + 2}) (G: {k + 3}) (G: {k + 4}) (G: {k + 5}));\n"));
            string methods = "\t[G: int n: 0;]\n\t\tif n < 1 return 1;\n\t[end: (G: n - 1) + n]\n\n" +
                             "\t[Six: int a: 0; int b: 0; int c: 0; int d: 0; int e: 0; int f: 0;]\n\t[end: a + b * 2 + c * 3 + d * 5 + e * 7 + f * 11]\n\n" +
                             "\t[Run]\n\t\tint total: 0;\n" + lines + "\t[end: total]\n";
            string run = Method(methods, "Run");
            Match frame = Regex.Match(run, @"sub rsp, (\d+)");
            Assert.True(frame.Success, "Run has no frame");
            Assert.True(int.Parse(frame.Groups[1].Value) <= 96, $"Run's frame is {frame.Groups[1].Value} bytes");
        }
    }
}
