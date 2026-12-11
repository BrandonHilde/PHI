using System.Text.RegularExpressions;
using Phi.Compiler;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// x64's stores into an array, read from the listing: the array's address made once in a
    /// block (IrOptimiser.Bases), a byte stored without being narrowed first
    /// (IrPeephole.NarrowStores), and elements a number apart reached at one stepped pointer
    /// (IrStrides). What the programs do is opt_strides_program's and opt_ranges_program's to say.
    /// </summary>
    public class StoresTests
    {
        static string Run(string run, Host host = Host.Linux64)
        {
            string text = "phi.T:Program\n{\n\tu8 bytes[100];\n\texit 0;\n\n\t[Run: int n: 0; u32 value: 0;]\n" + run + "\t[end]\n}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text), host: host);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string all = string.Join("\n", result.Units.Select(u => u.Text));
            Match found = Regex.Match(all, @"^M_T_Run:\r?\n(.*?)(?=^M_|^align |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
            Assert.True(found.Success, "no method Run in the listing");
            return found.Groups[1].Value;
        }

        const string Three = "\t\tbytes:3 is (value >> 16) as u8;\n\t\tbytes:4 is (value >> 8) as u8;\n\t\tbytes:5 is value as u8;\n";

        [Fact]
        public void MakesAnArraysAddressOnceInABlock()
        {
            Assert.Single(Regex.Matches(Run(Three), @"lea \w+, \[rel VALUE_T_bytes\]"));
            // (32-bit code names the array in each store, as it did)
            Assert.Empty(Regex.Matches(Run(Three, Host.Linux), @"lea \w+, \[rel VALUE_T_bytes\]"));
        }

        [Fact]
        public void StoresAByteWithoutNarrowingItFirst()
        {
            string run = Run(Three);
            Assert.Equal(3, Regex.Matches(run, @"mov byte \[").Count);
            Assert.DoesNotContain("movzx", run);
            // a mask to a byte, stored as a byte, isn't made either
            Assert.DoesNotMatch(new Regex(@"^\s+and ", RegexOptions.Multiline), Run("\t\tbytes:7 is (value + 5) & 0xFF;\n"));
            // one that's read again is
            Assert.Contains("movzx", Run("\t\tu8 low: value as u8;\n\t\tbytes:7 is low;\n\t\tbytes:8 is low / 3;\n"));
        }

        [Fact]
        public void ReachesElementsANumberApartAtOnePointer()
        {
            // i under 25, so pos + 3 is at most 99: no checks, and the four stores are at one
            // pointer, stepped by 4; the checks as the loop starts leave room for the + 3
            string run = Run("\t\twhile int i: 0; i < 25; i++;\n\t\t\tint pos: i * 4;\n\t\t\tbytes:pos is value as u8;\n\t\t\tbytes:(pos + 1) is (value >> 8) as u8;\n" +
                             "\t\t\tbytes:(pos + 2) is (value >> 16) as u8;\n\t\t\tbytes:(pos + 3) is (value >> 24) as u8;\n\t\t;;\n");
            Match first = Regex.Match(run, @"mov byte \[(\w+)\], ");
            Assert.True(first.Success, "no store at the pointer itself");
            string pointer = first.Groups[1].Value;
            foreach (int plus in new[] { 1, 2, 3 }) Assert.Contains($"mov byte [{pointer} + {plus}], ", run);
            Assert.Contains($"add {pointer}, 4", run);
            Assert.Contains($", {int.MaxValue - 3}", run);
        }
    }
}
