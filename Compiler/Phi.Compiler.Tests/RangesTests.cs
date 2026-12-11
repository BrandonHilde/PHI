using System.Text.RegularExpressions;
using Phi.Compiler;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// x64's index checks left out where the form shows they can't fail (IrRanges), read from the
    /// listing: a check is a cmp against the array's size. What the programs do, and that an
    /// index a step further still stops on its line, is opt_ranges_program's to say.
    /// </summary>
    public class RangesTests
    {
        /// <summary>How many checks against bytes' 100 are left in the method Run of the program T.</summary>
        static int Checks(string run, string more = "", Host host = Host.Linux64)
        {
            string text = "phi.T:Program\n{\n\tu8 bytes[100];\n\texit 0;\n\n" + more + "\t[Run: int n: 0;]\n\t\tint total: 0;\n" + run + "\t[end: total]\n}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text), host: host);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string all = string.Join("\n", result.Units.Select(u => u.Text));
            Match found = Regex.Match(all, @"^M_T_Run:\r?\n(.*?)(?=^M_|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
            Assert.True(found.Success, "no method Run in the listing");
            return Regex.Matches(found.Groups[1].Value, @"cmp \w+, 100\b").Count;
        }

        const string Put = "\t[Put: int pos: 0; int value: 0;]\n\t\tbytes:pos is value as u8;\n\t\tbytes:(pos + 1) is (value >> 8) as u8;\n\t[end]\n\n";

        [Theory]
        // an index worked out a line before, from a counter under a number
        [InlineData("\t\twhile int i: 0; i < 10; i++;\n\t\t\tint pos: i * 10;\n\t\t\tbytes:pos is 1;\n\t\t\tbytes:(pos + 9) is 2;\n\t\t;;\n", 0)]
        // one more time round is past the end: both stay (the first could fail too, at 100)
        [InlineData("\t\twhile int i: 0; i < 11; i++;\n\t\t\tint pos: i * 10;\n\t\t\tbytes:pos is 1;\n\t\t\tbytes:(pos + 9) is 2;\n\t\t;;\n", 2)]
        // a counter under a value that isn't known
        [InlineData("\t\twhile int i: 0; i < n; i++;\n\t\t\tint pos: i * 10;\n\t\t\tbytes:pos is 1;\n\t\t;;\n", 1)]
        // a test the code makes
        [InlineData("\t\tint pos: n * 2;\n\t\tif pos >= 0 and pos < 99\n\t\t\ttotal is bytes:pos + bytes:(pos + 1);\n\t\t;;\n", 0)]
        // (<= 99, so the test itself isn't a cmp against 100: pos + 1 can be 100)
        [InlineData("\t\tint pos: n * 2;\n\t\tif pos >= 0 and pos <= 99\n\t\t\ttotal is bytes:pos + bytes:(pos + 1);\n\t\t;;\n", 1)]
        // the variable is changed after its test
        [InlineData("\t\tint pos: n * 2;\n\t\tif pos >= 0 and pos < 50\n\t\t\tpos is pos * 3;\n\t\t\ttotal is bytes:pos;\n\t\t;;\n", 1)]
        [InlineData("\t\tint pos: n * 2;\n\t\tif pos >= 0 and pos < 50\n\t\t\tpos is pos * 2;\n\t\t\ttotal is bytes:pos;\n\t\t;;\n", 0)]
        // down to 0, and down past it
        [InlineData("\t\twhile int j: 99; j >= 0; j--;\n\t\t\ttotal++ bytes:j;\n\t\t;;\n", 0)]
        [InlineData("\t\twhile int j: 99; j >= -1; j--;\n\t\t\ttotal++ bytes:j;\n\t\t;;\n", 1)]
        // arithmetic that can wrap is anything
        [InlineData("\t\twhile int i: 0; i < 3; i++;\n\t\t\tint pos: i * 2147483647 + i;\n\t\t\ttotal++ bytes:pos;\n\t\t;;\n", 1)]
        // reached through its address: never known
        [InlineData("\t\tint pos: 3;\n\t\tptr<int> p: addr pos;\n\t\tp:0 is n;\n\t\tif pos >= 0 and pos < 100\n\t\t\tp:0 is n + 1;\n\t\t\ttotal is bytes:pos;\n\t\t;;\n", 1)]
        public void LeavesOutOnlyWhatCantFail(string run, int left) => Assert.Equal(left, Checks(run));

        [Fact]
        public void SeesThroughASmallMethodPutIn()
        {
            // Put's pos is the caller's i * 2: at most 98, and pos + 1 99
            Assert.Equal(0, Checks("\t\twhile int i: 0; i < 50; i++;\n\t\t\tcall Put: i * 2 i;\n\t\t;;\n", Put));
            Assert.Equal(2, Checks("\t\twhile int i: 0; i <= 50; i++;\n\t\t\tcall Put: i * 2 i;\n\t\t;;\n", Put));
        }

        [Fact]
        public void IsX64s()
        {
            // (32-bit code's checks are as they were: the binder's proofs only)
            Assert.Equal(2, Checks("\t\twhile int i: 0; i < 10; i++;\n\t\t\tint pos: i * 10;\n\t\t\tbytes:pos is 1;\n\t\t\tbytes:(pos + 9) is 2;\n\t\t;;\n", host: Host.Linux));
        }
    }
}
