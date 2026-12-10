using System.Text.RegularExpressions;
using Phi.Compiler;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// A Linux or a Windows program's variables are a part of the file of their own, a page after
    /// its code: the library's (written between phi_data and phi_code in lib/) with the program's.
    /// A CPU that has run code from a cache line starts again when the line is written to, every
    /// time, so a variable written among code made a log or a throw several times slower. A
    /// variable added to the library among its code fails here.
    /// </summary>
    public class DataSectionTests
    {
        const string Program =
            "phi.T:Program\n{\n\tint got: 0;\n\tf64 half: 0.5;\n\tlog 'n ' got ' ' half ' ' (Twice: 4) '\\n';\n" +
            "\tif call got is Risky: 3 throws err\n\t\tlog err '\\n';\n\t;;\n\texit 0;\n\n" +
            "\t[Twice: int n: 0;]\n\t[end: n * 2]\n\n\t[Risky: int k: 0;]\n\t\tif k > 2\n\t\t\tthrow 'no';\n\t\t;;\n\t[end: k]\n}\n";

        static readonly Regex Variable = new(@"^[A-Za-z_][A-Za-z0-9_]*:\s*(times\s+\S+\s+)?d[bwdq]\s+(0|-1)\b");

        [Theory]
        [InlineData(Host.Linux64)]
        [InlineData(Host.Linux)]
        [InlineData(Host.Windows64)]
        [InlineData(Host.Windows)]
        public void KeepsEveryVariableAwayFromTheCode(Host host)
        {
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", Program), host: host);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string text = string.Join("\n", result.Units.Select(u => u.Text));
            Assert.Contains("section .data follows=.text align=4096", text);
            bool data = false;
            int found = 0;
            var among = new List<string>();
            foreach (string line in text.Split('\n'))
            {
                string word = line.Trim();
                if (word is "phi_data" or "section .data") data = true;
                else if (word is "phi_code" or "section .text") data = false;
                else if (Variable.IsMatch(line))
                {
                    found++;
                    if (!data) among.Add(line.Split(':')[0]);
                }
            }
            Assert.True(found > 8, $"only {found} variables found");
            Assert.True(among.Count == 0, "written among the code: " + string.Join(", ", among));
            // (the file ends in the variables' part: its size, in the header, is up to there)
            Assert.EndsWith("phi_image_end:", text.TrimEnd());
        }

        [Fact]
        public void LeavesPhiOSFilesAsTheyWere()
        {
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", Program), host: Host.PhiOS);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            string text = string.Join("\n", result.Units.Select(u => u.Text));
            Assert.DoesNotContain("section .data", text);
        }
    }
}
