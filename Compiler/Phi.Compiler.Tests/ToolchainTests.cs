using Phi.Cli;

namespace Phi.Compiler.Tests
{
    /// <summary>--assembler (Toolchain): which assembler is meant, and what's said when the two differ.</summary>
    public class ToolchainTests
    {
        [Theory]
        [InlineData("nasm", Assembler.Nasm)]
        [InlineData("phi", Assembler.Phi)]
        [InlineData(" Both ", Assembler.Both)]
        public void AnAssemblerIsChosenByName(string name, Assembler expected) =>
            Assert.Equal(expected, Toolchain.ParseAssembler(name, "--assembler"));

        [Fact]
        public void AnotherNameIsAnErrorThatListsThem()
        {
            var e = Assert.Throws<ArgumentException>(() => Toolchain.ParseAssembler("gas", "PHI_ASSEMBLER"));
            Assert.StartsWith("PHI_ASSEMBLER takes the assembler: nasm (for x86) or clang (for ARM), phi", e.Message);
        }

        [Fact]
        public void TheFirstByteThatDiffersIsSaid()
        {
            Assert.Null(Toolchain.Difference(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }));
            Assert.Contains("the first that differs is 1,", Toolchain.Difference(new byte[] { 1, 2, 3 }, new byte[] { 1, 9, 3 }));
            Assert.Contains("is 2, and NASM made 3 where phiasm made 2", Toolchain.Difference(new byte[] { 1, 2, 3 }, new byte[] { 1, 2 }));
        }
    }
}
