using Phi.Compiler;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.Tests
{
    /// <summary>
    /// Which index checks the binder proves can't fail (IndexExpr.Proved), so that neither
    /// generator makes them, as C#'s JIT leaves out only the checks it proves: and the ones it
    /// mustn't, where a value can be out of range. Each program has one index of `a` (or `line`).
    /// </summary>
    public class ProvedIndexTests
    {
        static IndexExpr Index(string body, string target = "a")
        {
            string text = "phi.T:Program\n{\n\tu8 a[8];\n\tint big[4096];\n" + body + "\n\texit 0;\n}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            var found = SyntaxWalker.Nodes(result.Syntax!)
                .OfType<IndexExpr>()
                .Where(ix => ix.Target is NameExpr { Name: var name } && name == target)
                .ToList();
            Assert.Single(found);
            return found[0];
        }

        static IndexExpr InMethod(string method, string target = "a")
        {
            string text = "phi.T:Program\n{\n\tu8 a[8];\n\tint big[4096];\n\texit 0;\n" + method + "\n}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile("test.phi", text));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            var found = SyntaxWalker.Nodes(result.Syntax!)
                .OfType<IndexExpr>()
                .Where(ix => ix.Target is NameExpr { Name: var name } && name == target)
                .ToList();
            Assert.Single(found);
            return found[0];
        }

        [Fact]
        public void ACountersLoopBelowTheLengthIsProved()
        {
            Assert.True(Index("\twhile int i: 0; i < 8; i++;\n\t\ta:i is 1;\n\t;;").Proved);
            Assert.True(Index("\twhile u32 i: 0; i < 8; i++;\n\t\ta:i is 1;\n\t;;").Proved);
            Assert.True(Index("\twhile int i: 2; i <= 7; i++ 2;\n\t\ta:i is 1;\n\t;;").Proved);
        }

        [Fact]
        public void ACounterThatReachesTheLengthIsChecked()
        {
            Assert.False(Index("\twhile int i: 0; i <= 8; i++;\n\t\ta:i is 1;\n\t;;").Proved);
            Assert.False(Index("\twhile int i: -1; i < 8; i++;\n\t\ta:i is 1;\n\t;;").Proved);
        }

        [Fact]
        public void ACounterTheBodyChangesIsChecked()
        {
            Assert.False(Index("\twhile int i: 0; i < 8; i++;\n\t\ti is 8;\n\t\ta:i is 1;\n\t;;").Proved);
            Assert.False(Index("\twhile int i: 0; i < 8; i++;\n\t\tcall Set: addr i;\n\t\ta:i is 1;\n\t;;\n\texit 0;\n\t[Set: ptr<int> p: 0;]\n\t\tp:0 is 9;\n\t[end]").Proved);
        }

        [Fact]
        public void ACounterAfterItsLoopIsChecked()
        {
            Assert.False(InMethod("\t[After]\n\t\tint i: 0;\n\t\twhile i < 8\n\t\t\ti++;\n\t\t;;\n\t\ta:i is 1;\n\t[end]").Proved);
        }

        [Fact]
        public void MasksShiftsAndRemaindersThatFitAreProved()
        {
            Assert.True(InMethod("\t[M: u32 x: 0;]\n\t\tbig:(x & 4095) is 1;\n\t[end]", "big").Proved);
            Assert.True(InMethod("\t[M: u32 x: 0;]\n\t\tbig:(x >> 20) is 1;\n\t[end]", "big").Proved);
            Assert.True(InMethod("\t[M: u32 x: 0;]\n\t\ta:(x % 8) is 1;\n\t[end]").Proved);
        }

        [Fact]
        public void MasksShiftsAndRemaindersThatDontFitAreChecked()
        {
            Assert.False(InMethod("\t[M: u32 x: 0;]\n\t\tbig:(x & 4096) is 1;\n\t[end]", "big").Proved);
            Assert.False(InMethod("\t[M: u32 x: 0;]\n\t\tbig:(x >> 19) is 1;\n\t[end]", "big").Proved);
            // (an int's remainder can be below 0)
            Assert.False(InMethod("\t[M: int x: 0;]\n\t\ta:(x % 8) is 1;\n\t[end]").Proved);
        }

        [Fact]
        public void ArithmeticThatCanWrapIsChecked()
        {
            Assert.False(InMethod("\t[M: int r: 0;]\n\t\twhile int k: 0; k < 4; k++;\n\t\t\ta:((r + k) % 8) is 1;\n\t\t;;\n\t[end]").Proved);
            Assert.False(InMethod("\t[M: int r: 0;]\n\t\tbig:((r * 32768) & 0x7FFFFFFF) is 1;\n\t[end]", "big").Proved);
            // (a counter's sum that can't wrap: proved)
            Assert.True(InMethod("\t[M]\n\t\twhile int k: 0; k < 4; k++;\n\t\t\ta:(k + 4) is 1;\n\t\t;;\n\t[end]").Proved);
        }

        [Fact]
        public void AStrsCharacterBelowItsLengthIsProved()
        {
            Assert.True(InMethod("\t[M: : u32]\n\t\tstr line: 'some text';\n\t\tline++ ' more';\n\t\tu32 h: 0;\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\th is h * 31 + line:k;\n\t\t;;\n\t[end: h]", "line").Proved);
            // (a character written doesn't change its room)
            Assert.True(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\tline++ ' more';\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tline:k is 'x';\n\t\t;;\n\t[end]", "line").Proved);
        }

        [Fact]
        public void AStrTheBodyCanChangeIsChecked()
        {
            // (added to, given a new text, passed on, its address taken)
            Assert.False(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tline++ 'x';\n\t\t\tlog line:k;\n\t\t\tbreak;\n\t\t;;\n\t[end]", "line").Proved);
            Assert.False(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tline is 'x';\n\t\t\tlog line:k;\n\t\t;;\n\t[end]", "line").Proved);
            Assert.False(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tcall Other: line;\n\t\t\tlog line:k;\n\t\t;;\n\t[end]\n\t[Other: str s;]\n\t[end]", "line").Proved);
            // (a counter not of the loop, or not below its length)
            Assert.False(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\twhile int k: 0; k <= line.len; k++;\n\t\t\tlog line:k;\n\t\t;;\n\t[end]", "line").Proved);
            Assert.False(InMethod("\t[M]\n\t\tstr line: 'some text';\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tlog line:(k + 1);\n\t\t;;\n\t[end]", "line").Proved);
        }

        [Fact]
        public void AStrParameterIsChecked()
        {
            // (the caller's text: not the method's own)
            Assert.False(InMethod("\t[M: str line;]\n\t\twhile int k: 0; k < line.len; k++;\n\t\t\tlog line:k;\n\t\t;;\n\t[end]", "line").Proved);
        }

        [Fact]
        public void InUnsafeThereIsNoCheckToProve()
        {
            var ix = Index("\tunsafe\n\t\twhile int i: 0; i < 8; i++;\n\t\t\ta:i is 1;\n\t\t;;\n\t;;");
            Assert.Null(ix.CheckLimit);
            Assert.False(ix.Proved);
        }
    }
}
