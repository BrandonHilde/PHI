using Phi.Cli;

namespace Phi.Compiler.Tests
{
    /// <summary>phi fuzz parsers (ParserFuzzer): the programs it writes, and what it says they print.</summary>
    public class ParserFuzzerTests
    {
        static IEnumerable<CodeFuzzer.Case> Cases() => Enumerable.Range(1, 6).Select(ParserFuzzer.Make).Select(c => c!);

        [Fact]
        public void TheSameSeedMakesTheSameProgram()
        {
            CodeFuzzer.Case first = ParserFuzzer.Make(7)!, again = ParserFuzzer.Make(7)!;
            Assert.Equal(first.Source, again.Source);
            Assert.Equal(first.Expected, again.Expected);
            Assert.NotEqual(first.Source, ParserFuzzer.Make(8)!.Source);
        }

        [Theory]
        [InlineData(Host.Linux)]
        [InlineData(Host.Linux64)]
        [InlineData(Host.Windows)]
        [InlineData(Host.Windows64)]
        [InlineData(Host.MacOS)]
        public void ItsProgramsAreProgramsOnEverySystem(Host host)
        {
            // (running them needs the system, which is phi fuzz parsers' own job)
            foreach (CodeFuzzer.Case made in Cases().Take(2))
            {
                CompileResult result = PhiCompiler.Compile(new SourceFile("fuzz.phi", made.Source), host: host);
                Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
                Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Severity.Warning);
            }
        }

        [Fact]
        public void ItRunsOnlyOnTheCheckingHeapAndSaysEachInputItIsOn()
        {
            foreach (CodeFuzzer.Case made in Cases())
            {
                Assert.True(made.CheckedHeap);
                Assert.True(made.OnlyChecked);
                string[] lines = made.Expected.TrimEnd('\n').Split('\n');
                Assert.Equal("end", lines[^1]);
                // a log of each input's line, then its call, in the order it expects them
                int at = 0;
                foreach (string line in lines[..^1])
                {
                    at = made.Source.IndexOf($"\tlog '{line}\\n';\n\tcall ", at, StringComparison.Ordinal);
                    Assert.True(at >= 0, line);
                }
                Assert.Contains(lines, l => l.StartsWith("dns "));
                Assert.Contains(lines, l => l.StartsWith("certificate "));
                Assert.Contains(lines, l => l.StartsWith("tls "));
                Assert.Contains(lines, l => l.StartsWith("http "));
            }
        }

        [Fact]
        public void ItsInputsAreTheRealOnesChanged()
        {
            // each input is hex in a call, with its length; most aren't the real one as it was,
            // and a handshake message is never less than its 4 bytes of header
            var real = new HashSet<string>
            {
                ParserSeeds.Root, ParserSeeds.Middle, ParserSeeds.Leaf, ParserSeeds.ClientHello, ParserSeeds.ServerHello,
                ParserSeeds.EncryptedExtensions, ParserSeeds.Certificate, ParserSeeds.CertificateVerify,
                ParserSeeds.ServerFinished, ParserSeeds.ClientFinished, ParserSeeds.ServerFlight, ParserSeeds.ClientHelloRecord,
            };
            var call = new System.Text.RegularExpressions.Regex(@"call (Dns|Cert|Tls|Http): (?:(\d) )?'([0-9a-f]*)' (\d+);");
            int inputs = 0, unchanged = 0;
            foreach (CodeFuzzer.Case made in Cases())
                foreach (System.Text.RegularExpressions.Match m in call.Matches(made.Source))
                {
                    inputs++;
                    string hex = m.Groups[3].Value;
                    Assert.Equal(hex.Length / 2, int.Parse(m.Groups[4].Value));
                    Assert.True(hex.Length >= 2);
                    if (m.Groups[1].Value == "Tls" && int.Parse(m.Groups[2].Value) <= 6) Assert.True(hex.Length >= 8);
                    if (real.Contains(hex)) unchanged++;
                }
            Assert.True(inputs >= 6 * 60, $"{inputs} inputs");
            Assert.True(unchanged < inputs / 20, $"{unchanged} of {inputs} unchanged");
        }
    }
}
