using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.Tests
{
    public class CompilerTests
    {
        static CompileResult Compile(string text) => PhiCompiler.Compile(new SourceFile("test.phi", text));

        static string Boot(string body) => "phi.Test:Bootloader\n{\n" + body + "\n}\n";

        static void AssertError(string text, string message)
        {
            CompileResult result = Compile(text);
            Assert.False(result.Success);
            Assert.Contains(result.Diagnostics, d => d.Message.Contains(message));
        }

        [Theory]
        [InlineData("struct.A { int n; A grid[2][2]; }")]
        [InlineData("struct.A { int n; B grid[2][2]; }\nstruct.B { A one; }")]
        [InlineData("struct.A { B one; }\nstruct.B { A two; }\nstruct.C { ptr<A> p; A many[2]; }")]
        [InlineData("struct.A { int many[]; A one; }")]
        public void AStructThatHoldsItselfIsAnError(string structs)
        {
            // (each of these ended phi: with a stack overflow, or a .NET exception)
            CompileResult result = PhiCompiler.Compile(new SourceFile("rows.phi", structs + "\nphi.T:Program { log 1; }"), host: Host.MacOS, generate: false);
            Diagnostic error = Assert.Single(result.Diagnostics);
            Assert.StartsWith("struct A contains itself", error.Message);
        }

        [Fact]
        public void AnErrorAfterAnotherFilesStructIsSaidInTheFieldsFile()
        {
            string folder = Directory.CreateTempSubdirectory("phi-layout-").FullName;
            try
            {
                // (each uses the other, so Outer is laid out before the struct in its field)
                string one = Path.Combine(folder, "one.phi"), two = Path.Combine(folder, "two.phi");
                File.WriteAllText(one, "use two;\nphi.T:Program { log 1; }\nstruct.Plain { int a; }\n");
                File.WriteAllText(two, "use one;\nstruct.Outer\n{\n\tPlain many[0];\n}\n");
                Diagnostic error = Assert.Single(PhiCompiler.Compile(SourceFile.Load(one), host: Host.MacOS, generate: false).Diagnostics);
                Assert.Equal("two.phi:4", $"{Path.GetFileName(error.File!.Path)}:{error.File.GetLocation(error.Span.Start).Line}");
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        [Theory]
        [InlineData("/")]
        [InlineData("%")]
        public void TheLeastIntDividedByMinusOneIsLeftForWhenItRuns(string op)
        {
            // (worked out while building, it ended phi with a .NET overflow; the code stops there, as at a division by 0)
            string text = $"phi.T:Program\n{{\n\tint x: (0 - 2147483647 - 1) {op} (0 - 1);\n\tlog x;\n}}\n";
            CompileResult result = PhiCompiler.Compile(new SourceFile(Path.GetFullPath("least.phi"), text), host: Host.Linux64);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void ParsesTheMainStatementForms()
        {
            CompileResult result = Compile(Boot("""
                int a: 1;
                a is 2;
                a++;
                a++ 3;
                a-- a;
                if a > 1 and not (a is 5)
                    log 'x' a;
                ;;
                elif a < 0
                    log 'y';
                ;;
                else
                    log 'z';
                ;;
                while int i: 0; i < 3; i++;
                    debug i;
                ;;
                call a is Twice: a;
                [Twice: int n: 0;]
                [end: n * 2]
                """));

            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Single(result.Units);
        }

        [Fact]
        public void CompoundAssignmentsBecomePlainOnes()
        {
            CompileResult result = Compile(Boot("int a: 1;\na++ 4;"));
            var assign = result.Syntax!.Classes[0].Body.OfType<AssignStmt>().Single();
            Assert.Equal(AssignOp.Set, assign.Op);
            Assert.IsType<BinaryExpr>(assign.Value);
        }

        [Fact]
        public void ElifNestsInsideElse()
        {
            CompileResult result = Compile(Boot("int a: 1;\nif a is 1\n log 'a';\n;;\nelif a is 2\n log 'b';\n;;"));
            var ifs = result.Syntax!.Classes[0].Body.OfType<IfStmt>().Single();
            Assert.IsType<IfStmt>(Assert.Single(ifs.Else!));
        }

        [Fact]
        public void BinaryOperatorsDoNotContinueOnTheNextLine()
        {
            // the condition is just "flag"; "-x" on the next line isn't part of it
            CompileResult result = Compile(Boot("bln flag: true;\nint x: 1;\nif flag\n x is -x;\n;;"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [InlineData("int a: 3 -1 -2;", 3)]       // a spaced '-1' is its own value
        [InlineData("int a: 3 - 1 -2;", 2)]      // 3 - 1, then -2
        [InlineData("int a: 3-1 3 -1;", 3)]      // unspaced subtracts
        [InlineData("int a: (3 -1) 4;", 2)]      // inside ( ) it always subtracts
        public void NegativeValuesInLists(string declaration, int count)
        {
            CompileResult result = Compile(Boot(declaration));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var decl = result.Syntax!.Classes[0].Body.OfType<VarDecl>().Single();
            Assert.Equal(count, decl.Values.Count);
        }

        [Fact]
        public void SpacedMinusStillSubtractsOutsideLists()
        {
            CompileResult result = Compile(Boot("int a: 5;\na is a -1;"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var assign = result.Syntax!.Classes[0].Body.OfType<AssignStmt>().Single();
            Assert.IsType<BinaryExpr>(assign.Value);
        }

        [Theory]
        [InlineData("int s: sizeof str;", "the size of a str depends on its declaration")]
        [InlineData("int s: sizeof Missing;", "unknown name 'Missing'")]
        [InlineData("str days: 'Mon' 'Tue';\nint s: sizeof days;", "the size of a str depends on its declaration")]
        [InlineData("int sizeof: 1;", "'sizeof' is a keyword and can't be a variable name; try 'size'")]
        public void SizeofErrors(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("break;", "break can only be used inside a while loop")]
        [InlineData("continue;", "continue can only be used inside a while loop")]
        [InlineData("return;", "return can only be used inside a method")]
        [InlineData("call Show;\n[Show]\n return 1;\n[end]", "Show doesn't return a value (it ends with [end]), so return can't take one")]
        [InlineData("[Get]\n return;\n[end: 1]", "Get returns a value (it ends with [end: value]), so return needs one")]
        [InlineData("[Get]\n return 'xy';\n[end: 1]", "Get returns a number (from its [end: value]), but this is a str")]        [InlineData("int x: (Show);\n[Show]\n[end]", "Show doesn't return a value (it ends with [end]), so it can't be used as one")]
        [InlineData("int list: 1 2;\nint x: (list: 1);", "'list' isn't a method; for an element, leave out the space after ':' (list:i)")]
        [InlineData("int x: (Missing: 1);", "unknown method 'Missing'")]
        [InlineData("int x: (Twice: 1 2);\n[Twice: int n: 0;]\n[end: n * 2]", "Twice takes 1 argument but was given 2")]
        [InlineData("call M: 1;\n[M: int c: 0;]\nif c is 1 return;\nelse\n log 'x';\n;;\n[end]", "an if on one line can't have an else; write the if as a block, ending in ;;")]
        public void EarlyExitAndCallErrors(string body, string message) => AssertError(Boot(body), message);

        [Fact]
        public void AnAssignmentInAOneLineIfIsReportedAtTheIf()
        {
            // it used to read as a block that never closed, reported at the end of the method
            CompileResult result = Compile(Boot("call M: 1;\n[M: int k: 0;]\nint tool: 0;\nif k is 1 tool is 2;\nif k is 2\n log 'y';\n;;\n[end]"));
            Diagnostic error = Assert.Single(result.Diagnostics);
            Assert.Contains("an if on one line can only return, break, continue, call or exit", error.Message);
            Assert.Equal(6, error.File!.GetLocation(error.Span.Start).Line);
        }

        [Fact]
        public void ElseIfIsReportedWhereItIsWritten()
        {
            // it used to read as an if inside the else that never closed, reported at the method's end
            CompileResult result = Compile(Boot("call M: 1;\n[M: int k: 0;]\nif k is 1\n log 'a';\n;;\nelse if k is 2\n log 'b';\n;;\n[end]"));
            Diagnostic error = Assert.Single(result.Diagnostics);
            Assert.Equal("else if is written elif here, as in elif count is 2", error.Message);
            Assert.Equal(8, error.File!.GetLocation(error.Span.Start).Line);
        }

        [Theory]
        [InlineData("[Count: int n: 0;]\n if n > 0\n  call Count: n - 1;\n ;;\n[end]")]
        [InlineData("[Factorial: int n: 0;]\n if n < 2\n  return 1;\n ;;\n[end: n * (Factorial: n - 1)]")]
        [InlineData("[Ping: int n: 0;]\n if n > 0\n  call Pong: n - 1;\n ;;\n[end]\n[Pong: int n: 0;]\n call Ping: n;\n[end]")]
        public void MethodsCanCallThemselves(string body)
        {
            CompileResult result = Compile(Boot(body));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [InlineData("[Echo: str t: [8];]\n[end: t]\n[Name: int n: 0;]\n[end: (Echo: (Name: n))]", "Name returns a str and uses its own result in [end: ...]")]
        [InlineData("call OS.SetInterruptHandler: 9 addr Handler;\n[Handler: int x: 0;]\n[end]", "Handler takes parameters, so OS.SetInterruptHandler can't call it")]
        [InlineData("[Pad: int width: 0; int fill: width;]\n[end]", "a parameter's default can't use the method's own variables or parameters ('width')")]
        [InlineData("[Big]\n u8 buffer[5000];\n[end]", "Big needs 5000 bytes of stack for its variables (at most 4096 in a 16-bit program); declare large buffers in the class, or make them with new")]
        public void FrameErrors(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("method<int: int> f: addr Add;\n[Add: int a: 0; int b: 0;]\n[end: a + b]", "'f' needs a method<int: int>, but this is a method<int int: int>")]
        [InlineData("method<int> f: 5;", "'f' needs a method<int>, like addr Name")]
        [InlineData("method<int: int> f;\nint x: (f: 1 2);", "f is a method<int: int>, which takes 1 argument, but was given 2")]
        [InlineData("method<int> f;\nint x: (f: 1);", "f is a method<int>, which doesn't return a value, so it can't be used as one")]
        [InlineData("int n: 3;\ncall n: 1;", "'n' is an int, not a method")]
        [InlineData("method<: str> f;", "a method called through a variable returns a str only in 32-bit code")]
        [InlineData("call Show:x;\nint x: 1;\n[Show: int v: 0;]\n[end]", "put a space after the ':' that starts the arguments: Show: ...")]
        public void MethodPointerErrors(string body, string message) => AssertError(Boot(body), message);

        [Fact]
        public void PointersOfDifferentKindsWarnUnlessCast()
        {
            string structs = "struct.A\n{\n int x;\n}\nstruct.B\n{\n int y;\n}\n";
            CompileResult warned = Compile(structs + Boot("A a;\nptr<A> pa: addr a;\nptr<B> pb: pa;"));
            Assert.True(warned.Success);
            Assert.Contains(warned.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("write `as ptr<B>` if that's meant"));

            // with as, or through ptr<u8> (bytes), there's nothing to warn about
            CompileResult quiet = Compile(structs + Boot("A a;\nptr<A> pa: addr a;\nptr<B> pb: pa as ptr<B>;\nptr<u8> bytes: pa;\nptr<B> pc: bytes;"));
            Assert.Empty(quiet.Diagnostics);
        }

        [Theory]
        [InlineData("str s: 'x';\nint n: s as int;", "a str can't be used as an int; only numbers, pointers and methods can")]
        [InlineData("int n: 5 as str;", "str can't be used here")]
        public void CastErrors(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("call M;\n[M]\nbln has: 1;\nif has\n log 'y';\n;;\n[end]", "'has' is a keyword and can't be a variable name")]
        [InlineData("int when: 1;", "'when' is a keyword and can't be a variable name")]
        [InlineData("i64 n: 1;", "i64 needs 32-bit code (a Kernel or a Program)")]
        [InlineData("f32 n: 1;", "f32 needs 32-bit code (a Kernel or a Program)")]
        [InlineData("int scores[];", "an array without a size grows on the heap, which needs 32-bit code")]
        [InlineData("int n: 5;\nwhile each x in n\n log x;\n;;", "while each goes through an array, and this is an int")]
        [InlineData("int a: 1 2;\nwhile each x a\n log x;\n;;", "expected 'in' and an array, like while each x in list")]
        [InlineData("int each: 1;", "'each' is a keyword and can't be a variable name")]
        [InlineData("log 2.5;", "numbers with a point need 32-bit code")]
        [InlineData("int n: 99999999999999999999;", "number is not a valid 64-bit value")]
        [InlineData("int enum: 1;", "'enum' is a keyword and can't be a variable name")]
        [InlineData("int k: 1;\nwhen k\n log 'x';\n;;", "expected 'is' (a branch), 'else' or ';;'")]
        [InlineData("if Ok: 3\n log 'y';\n;;\n[Ok: int n: 0;]\n[end: n > 1]", "'Ok' is a method; to use its result as a value, put the call in parentheses: (Ok: 3)")]
        [InlineData("int n: Seven;\n[Seven]\n[end: 7]", "put the call in parentheses: (Seven)")]
        [InlineData("u8 text[8];\nlog text;", "can't print a u8 array; to print the text in it (up to a zero byte), write addr text")]
        public void MistakesGetMessagesThatNameThem(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("ptr<u8> kept: (Pick: 1);")]
        [InlineData("ptr<u8> kept: '';\nkept is (Pick: 1);")]
        [InlineData("ptr<u8> kept: '';\nkept is (Name);\n[Name]\n[end: 'xy']")]
        public void AStrResultCantBeKeptByAPointer(string body)
        {
            string methods = "\n[Pick: int n: 0;]\n if n > 1 return 'first';\n[end: 'second']";
            AssertError(Boot(body + methods), "returns a str, which only lasts until the end of this statement");
        }

        [Theory]
        [InlineData("ptr<u8> kept: (Name);\n[Name]\n[end: 'x']")]
        [InlineData("chr c: 'x';\nptr<u8> kept: c;")]
        [InlineData("str s: 'text';\ncall Takes: s:0;\n[Takes: ptr<u8> p: 0;]\n[end]")]
        public void ACharacterIsntAnAddress(string body) => AssertError(Boot(body), "an address, and this is a chr, a character");

        [Fact]
        public void ACharacterCanBeAnAddressIfItSaysSo() =>
            Assert.True(Compile(Boot("chr c: 'x';\nptr<u8> kept: c as ptr<u8>;")).Success);

        [Fact]
        public void AStrResultCanBePassedAsAPointer()
        {
            CompileResult result = Compile(Boot("call Show: (Pick);\nstr kept: [8];\nkept is (Pick);\n[Show: ptr<u8> text: 0;]\n log text;\n[end]\n[Pick]\n[end: 'second']"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [InlineData("call M;\n[M]\nbln has: 1;\nif has\n log 'y';\n;;\nelse\n log 'n';\n;;\n[end]")]
        [InlineData("int out: 12;\nout++ 4;\nout is out * 2;\nout--;\nlog out;")]
        [InlineData("u8 free[4];\nfree:0 is 1;\nfree:1 is free:0;")]
        [InlineData("call M: 1;\n[M: int out: 0;]\nout++;\n[end]")]
        public void AKeywordAsANameIsReportedOnce(string body)
        {
            // its later uses read as the name, instead of each causing errors of their own
            CompileResult result = Compile(Boot(body));
            Assert.Single(result.Diagnostics);
        }

        [Theory]
        [InlineData("int x: 5;\ncall Show: x -1;\n[Show: int a: 0; int b: 0;]\n[end]", "'x -1' is two arguments, x and -1")]
        [InlineData("int h: 64;\nbln b: 0;\nb is h is 64;", "this stores whether h is 64 in 'b'")]
        [InlineData("str info: [24];\ncall Fill: info info.len;\n[Fill: ptr<u8> to: 0; int size: 0;]\n[end]", "'info.len' is how much text is in info now")]
        public void EasilyMisreadCodeWarns(string body, string message)
        {
            CompileResult result = Compile(Boot(body));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains(result.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains(message));
        }

        [Fact]
        public void AnArgumentLeftOutInTheMiddleWarns()
        {
            const string edge = "[Edge: int x: 0; int y: 0; int h: 0; u32 color: 0; int z: 0;]\n[end]\n";
            CompileResult shifted = Compile(Kernel("u32 shade: 7;\nint x: 1;\nint h: 2;\ncall Edge: x h shade 4;\n" + edge));
            Assert.True(shifted.Success, string.Join("\n", shifted.Diagnostics));
            Assert.Contains(shifted.Diagnostics, d => d.Severity == Severity.Warning
                && d.Message.Contains("Edge has 5 parameters and this call gives 4, so 'shade' (a u32) goes to 'h' (an int), where it would fit 'color'"));

            // a call that leaves off only its last ones, or gives each its own kind, doesn't warn
            // (nor does math on a pointer, typed as a number but a whole address, going to a pointer,
            // nor a written 0 for a pointer, which is no object: imagelib's test scales nothing that way)
            const string fetch = "[Fetch: ptr<u8> url: 0; u32 n: 0; int kind: 0; int more: 0;]\n[end]\n";
            const string scale = "[Scale: ptr<u8> image: 0; int w: 0; int h: 0; int how: 1;]\n[end]\n";
            foreach (string call in new[] { "call Edge: 1 2;", "call Edge: 1 2 3 shade;", "call Edge: 1 2 3 shade 5;",
                                            "ptr<u8> text: 0;\nu32 from: 2;\ncall Fetch: text + from shade 1;\n" + fetch,
                                            "call Scale: 0 3 3;\n" + scale })
            {
                CompileResult fine = Compile(Kernel("u32 shade: 7;\n" + call + "\n" + edge));
                Assert.True(fine.Success, string.Join("\n", fine.Diagnostics));
                Assert.DoesNotContain(fine.Diagnostics, d => d.Severity == Severity.Warning);
            }
        }

        [Theory]
        [InlineData("int n: 42;\nu64 a: 1 << n;", "this shift is done in 32 bits and its answer then made a u64")]
        [InlineData("int n: 3;\ni64 a: n << 31;", "(n as i64) << 31")]
        public void AShiftWidenedAfterItsDoneWarns(string body, string message)
        {
            CompileResult result = Compile(Kernel(body));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains(result.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains(message));
        }

        [Theory]
        [InlineData("u64 a: 1 << 4;\nint n: 3;\nu64 b: (1 as u64) << n;\nu64 c: (n << 2) as u64;\nint d: 1 << 31;")]
        public void AShiftThatFitsDoesNotWarn(string body)
        {
            CompileResult result = Compile(Kernel(body));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Severity.Warning);
        }

        [Theory]
        [InlineData("u64 a: 1 << 42;", "a shift by 42 of an int, 32 bits: a count must be 0 to 31; to shift in 64 bits, make the value one first: (1 as u64) << 42")]
        [InlineData("int n: 1;\nint a: n >> 32;", "a shift by 32 of an int, 32 bits")]
        [InlineData("u64 one: 1;\nu64 a: one << 64;", "a shift by 64 of a u64, 64 bits: a count must be 0 to 63")]
        [InlineData("int n: 1;\nint a: n << -1;", "a shift by -1 of an int")]
        public void AShiftByMoreThanItsWidthIsAnError(string body, string message) =>
            AssertError(Kernel(body), message);

        [Fact]
        public void AnAsmBlockInsideAClassSaysWhereItGoes() =>
            AssertError(Boot("asm.Beep\n{\n\tret\n}"), "asm. blocks go at the top level of the file, outside any class");

        [Fact]
        public void AStrArrayIsntTextWhereAPtrU8Goes()
        {
            AssertError(Boot("str days: 'Mon' 'Tue';\ncall Show: days;\n[Show: ptr<u8> text: 0;]\n[end]"),
                        "parameter 'text' of Show is text (a ptr<u8>), but 'days' is a str array");

            // one element is text; an array of literals doesn't warn
            CompileResult element = Compile(Boot("str days: 'Mon' 'Tue';\ncall Show: days:0;\n[Show: ptr<u8> text: 0;]\n[end]"));
            Assert.True(element.Success, string.Join("\n", element.Diagnostics));
            Assert.DoesNotContain(element.Diagnostics, d => d.Severity == Severity.Warning);
        }

        [Theory]
        [InlineData("int x: 5;\ncall Show: 5 -1;\ncall Show: x - 1 (-1);\n[Show: int a: 0; int b: 0;]\n[end]")]
        [InlineData("int h: 64;\nbln b: 0;\nb is (h is 64);\nb = h is 64;")]
        public void ClearlyWrittenCodeDoesNotWarn(string body)
        {
            CompileResult result = Compile(Boot(body));
            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void AFailingAnswerDroppedWarnsAndOneKeptTestedOrGuardedDoesNot()
        {
            const string methods = "[Save: int n: 0;]\n[end: n is 1 throws false]\n[Draw: int n: 0;]\n[end: n * 8]\n}\n";
            CompileResult dropped = Compile("phi.Main:Kernel\n{\ncall Save: 1;\n" + methods);
            Assert.True(dropped.Success, string.Join("\n", dropped.Diagnostics));
            Diagnostic warning = Assert.Single(dropped.Diagnostics);
            Assert.Equal(Severity.Warning, warning.Severity);
            Assert.Contains("Main.Save can fail (an answer of false says it did), and its answer is dropped here", warning.Message);

            // kept, tested, guarded; and an answer that isn't about failing, dropped
            CompileResult heard = Compile("phi.Main:Kernel\n{\nbln kept: (Save: 1);\nif (Save: 2)\nlog 'saved';\n;;\n" +
                "if call Save: 3 throws err\nlog err;\n;;\ncall Draw: 4;\n" + methods);
            Assert.True(heard.Success, string.Join("\n", heard.Diagnostics));
            Assert.Empty(heard.Diagnostics);
        }

        [Fact]
        public void ANameFromAnotherFilesClassWarnsUntilItsClassIsWritten()
        {
            string dir = Path.Combine(Path.GetTempPath(), "phi-names-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "state.phi"), "phi.State:Library\n{\n int dirty: 0;\n}\n");
                string main = Path.Combine(dir, "main.phi");

                File.WriteAllText(main, "use state;\nphi.Main:Kernel\n{\n dirty is 1;\n log dirty;\n}\n");
                CompileResult loose = PhiCompiler.Compile(main);
                Assert.True(loose.Success, string.Join("\n", loose.Diagnostics));
                Diagnostic warning = Assert.Single(loose.Diagnostics);
                Assert.Contains("'dirty' is a variable of State, in state.phi; write State.dirty to say so", warning.Message);

                File.WriteAllText(main, "use state;\nphi.Main:Kernel\n{\n State.dirty is 1;\n log State.dirty;\n}\n");
                Assert.Empty(PhiCompiler.Compile(main).Diagnostics);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        [Fact]
        public void ANameFromAnotherClassInTheSameFileDoesNotWarn()
        {
            CompileResult result = Compile("phi.State:Library\n{\n int dirty: 0;\n}\nphi.Main:Kernel\n{\n dirty is 1;\n}\n");
            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void ANameCanBeDeclaredAgainInASeparateBlock()
        {
            CompileResult result = Compile(Boot("""
                call M: 1;
                [M: int c: 0;]
                if c < 2
                    while int i: 0; i < 3; i++;
                    ;;
                ;;
                else
                    str i: 'x';
                    log i;
                ;;
                int i: 7;
                [end]
                """));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [InlineData("if c < 2\n int t: 1;\n;;\nelse\n int t: 2;\n;;\nlog t;", "'t' is declared only inside blocks (if, else, while) that have ended here")]
        [InlineData("int t: 0;\nif c < 2\n int t: 1;\n;;", "'t' is already declared in method Test.M; a name can be declared again only in a separate block")]
        [InlineData("while int q: 0; q < 3; q++;\n while int q: 0; q < 2; q++;\n  c is q;\n ;;\n;;", "'q' is already declared in method Test.M; a name can be declared again only in a separate block")]
        // (inside the second of two loops that share a counter: the first loop's block has ended, but the counter is the second's too)
        [InlineData("while int q: 0; q < 2; q++;\n c++;\n;;\nwhile int q: 0; q < 3; q++;\n while int q: 0; q < 2; q++;\n  c is q;\n ;;\n;;", "'q' is already declared in method Test.M; a name can be declared again only in a separate block")]
        [InlineData("while int q: 0; q < 2; q++;\n c++;\n;;\nwhile int q: 0; q < 3; q++;\n if c < 2\n  int q: 5;\n  c is q;\n ;;\n;;", "'q' is already declared in method Test.M; a name can be declared again only in a separate block")]
        public void BlockScopeErrors(string body, string message) => AssertError(Boot("call M: 1;\n[M: int c: 0;]\n" + body + "\n[end]"), message);

        [Fact]
        public void AStrArrayIsPassedAsItsTableOfPointers()
        {
            CompileResult result = Compile(Boot("str rows: 'ab' 'c';\ncall Lines: rows;\n[Lines: ptr<ptr<u8>> lines: 0;]\nlog lines:0;\n[end]"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Empty(result.Diagnostics);
        }

        const string CounterStruct = "struct.Counter\n{\n int count;\n [Add: int n: 1;]\n  count++ n;\n [end: count]\n}\n";

        [Theory]
        [InlineData("int x: (Counter.Add: 1);", "Add is a method of struct Counter; call it on one, like value.Add")]
        [InlineData("Counter c;\ncall c.Add: 1 2;", "Counter.Add takes 1 argument but was given 2")]
        [InlineData("Counter c;\ncall c.Missing;", "unknown method 'c.Missing'")]
        public void StructMethodErrors(string body, string message) => AssertError(CounterStruct + Boot(body), message);

        [Fact]
        public void StructMethodsInABootSectorStayInIt()
        {
            // a boot sector alone doesn't grow an OS unit for the struct's methods
            CompileResult result = Compile(CounterStruct + Boot("Counter c;\nint n: (c.Add: 2);"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Equal(UnitKind.Boot, Assert.Single(result.Units).Kind);
        }

        [Fact]
        public void HandlersCantTakeParameters()
        {
            string kernel = "phi.K:Kernel\n{\ncall OS.SetIrqHandler: 1 addr Key;\n[Key: int code: 0;]\n[end]\n}\n";
            AssertError(kernel, "Key takes parameters, so OS.SetIrqHandler can't call it");
        }

        [Fact]
        public void ParenthesizedVariablesStayVariables()
        {
            // (x) is a variable when one has the name; (list:i) with no space is an element
            CompileResult result = Compile(Boot("const int SIZE: 4;\nint list: 1 2 3 4;\nint a: (SIZE);\nint b: (list:1) + list:(SIZE - 1);"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void ArraysBecomePointersOnlyWhereAPointerIsExpected()
        {
            AssertError(Boot("u8 buf[4];\nint n: 0;\ncall n is Count: buf;\n[Count: int p: 0;]\n[end: p]"),
                "needs a number, but this is a u8 array");
        }

        [Fact]
        public void StorageIsWorkedOutFromTheDeclaration()
        {
            CompileResult result = Compile(Boot("""
                str name: 'abc';
                str buffer: [40];
                str fromNumber: 256;
                int list: 1 2 3;
                str days: 'Mon' 'Tuesday';
                var inferred: 'text';
                """));

            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var vars = result.Bound!.Boot!.Variables.ToDictionary(v => v.Name);
            Assert.Equal(4, vars["name"].Capacity);
            Assert.Equal(41, vars["buffer"].Capacity);
            Assert.Equal(12, vars["fromNumber"].Capacity);
            Assert.Equal(PhiType.Int.ArrayOf(3), vars["list"].Type);
            Assert.Equal(3, vars["list"].Count);
            Assert.Equal(PhiType.Str.ArrayOf(2), vars["days"].Type);
            Assert.Equal(8, vars["days"].Capacity);
            Assert.Equal(PhiType.Str, vars["inferred"].Type);
        }

        [Fact]
        public void ClassConstantsAreStaticButMethodLocalsAreSetEachCall()
        {
            CompileResult result = Compile(Boot("int a: 5;\ncall M;\n[M]\n int b: 6;\n[end]"));
            var vars = result.Bound!.Boot!.Variables.ToDictionary(v => v.Name);
            Assert.False(vars["a"].NeedsInitCode);
            Assert.True(vars["b"].NeedsInitCode);
        }

        [Fact]
        public void BootAndKernelBecomeSeparateUnits()
        {
            CompileResult result = Compile("phi.B:Bootloader\n{\n call Bootloader.JumpToSectorTwo;\n}\nphi.K:OS\n{\n log 'k';\n}\n");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Equal(new[] { UnitKind.Boot, UnitKind.Os }, result.Units.Select(u => u.Kind));
        }

        [Theory]
        [InlineData("log nope;", "unknown name 'nope'")]
        [InlineData("int x: 'abc';", "needs a number")]
        [InlineData("str s: 'a';\ns-- 1;", "only works on numbers")]
        [InlineData("call Missing;", "unknown method 'Missing'")]
        [InlineData("call OS.DrawPixel: 1;", "takes 3 arguments")]
        [InlineData("int x: 1;\nint x: 2;", "already declared")]
        [InlineData("int log: 1;", "keyword")]
        [InlineData("[OS.Unknown]\n[end]", "isn't an event")]
        [InlineData("str a: 'x';\na ^^ 2;", "only works on numbers")]
        [InlineData("str home: 'HOME';\nstr docs: home '/DOCS';", "for one text built from them, put them in parentheses: str docs: (home '/DOCS')")]
        public void SemanticErrors(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("log 'a'\nlog 'b'", "expected ';'")]
        [InlineData("str s: [9];\ns is 'a'\ns is 'b';", "expected ';'")]      // only a deeper line carries on the values
        [InlineData("if 1\n log 'a';", "expected ';;'")]
        [InlineData("[M]\n log 'a';", "missing its [end]")]
        [InlineData("else\n;;", "must directly follow")]
        public void SyntaxErrors(string body, string message) => AssertError(Boot(body), message);

        static string Kernel(string body) => "phi.Test:Kernel\n{\n" + body + "\n}\n";

        const string ThreadKernel = "use proc.threads;\nuse proc.cores;\nphi.Test:Kernel\n{\n int total: 0;\n int sums[4];\n lock guard;\n Point where;\n";

        [Theory]
        [InlineData("call Threads.Start: addr Work 0;\n[Work: int n: 0;]\n total++;\n[end]", "Threads.Start runs Work on another thread, which shares 'total'")]
        [InlineData("call Threads.Start: addr Work 0;\n[Work: int n: 0;]\n call Add: n;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]", "Threads.Start runs Add on another thread, which shares 'total'")]
        [InlineData("call Cores.Run: addr Work;\n[Work: int n: 0;]\n where.x is n;\n[end]", "Cores.Run runs Work on another thread, which shares 'where'")]
        // a method called with a lock held in one place and without it in another is warned about still,
        // as is one whose address is taken (it may be called from anywhere)
        [InlineData("call Threads.Start: addr Work 0;\n[Work: int n: 0;]\n locked guard\n  call Add: n;\n ;;\n call Add: 1;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]", "Threads.Start runs Add on another thread, which shares 'total'")]
        [InlineData("call Threads.Start: addr Work 0;\nmethod<int> f: addr Add;\n[Work: int n: 0;]\n locked guard\n  call Add: n;\n ;;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]", "Threads.Start runs Add on another thread, which shares 'total'")]
        // (since 1.5) a call counts wherever it is: in an [end: value], or by nothing but a name in parentheses
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n call Give: n;\n[end]\n[Give: int n: 0;]\n[end: (Add: n)]\n[Add: int n: 0;]\n total is total + n;\n[end: total]", "Threads.Start runs Add on another thread, which shares 'total'")]
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n int got: (Next);\n[end]\n[Next]\n total++;\n[end: total]", "Threads.Start runs Next on another thread, which shares 'total'")]
        [InlineData("int t: (Begin);\n[Begin]\n[end: (Threads.Start: addr Work 0)]\n[Work: int n: 0;]\n total++;\n[end]", "Threads.Start runs Work on another thread, which shares 'total'")]
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked guard\n  int a: (Add: n);\n ;;\n call Give: n;\n[end]\n[Give: int n: 0;]\n[end: (Add: n)]\n[Add: int n: 0;]\n total is total + n;\n[end: total]", "Threads.Start runs Add on another thread, which shares 'total'")]
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked guard\n  int a: (Next);\n ;;\n int b: (Next);\n[end]\n[Next]\n total++;\n[end: total]", "Threads.Start runs Next on another thread, which shares 'total'")]
        // nor has a call beside the one that starts the thread a lock held
        [InlineData("call Add: 1;\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked guard\n  call Add: n;\n ;;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]", "Threads.Start runs Add on another thread, which shares 'total'")]
        public void AThreadWritingASharedVariableWarns(string body, string message)
        {
            CompileResult result = Compile("struct.Point\n{\n int x;\n}\n" + ThreadKernel + body + "\n}\n");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains(result.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains(message));
        }

        [Theory]
        // what a class's own code calls before anything has started a thread has nothing to be locked against ...
        [InlineData("phi.First:Kernel\n{\n int total: 0;\n lock guard;\n call Add: 1;\n[Add: int n: 0;]\n total is total + n;\n[end]\n}\n" +
                    "phi.Test:Kernel\n{\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked First.guard\n  call First.Add: n;\n ;;\n[end]\n}\n", false)]
        // ... and what one calls after that has
        [InlineData("phi.Test:Kernel\n{\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked Last.guard\n  call Last.Add: n;\n ;;\n[end]\n}\n" +
                    "phi.Last:Kernel\n{\n int total: 0;\n lock guard;\n call Add: 1;\n[Add: int n: 0;]\n total is total + n;\n[end]\n}\n", true)]
        // a struct's method called by nothing but its name
        [InlineData("struct.Tally\n{\n int x;\n[Use]\n Test.total++;\n[end: x]\n}\n" +
                    "phi.Test:Kernel\n{\nint total: 0;\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n Tally one;\n int got: (one.Use);\n[end]\n}\n", true)]
        // what's between a CoreLock's Take and its Give runs with a lock held, and what's after it doesn't
        [InlineData("phi.Test:Kernel\n{\nint total: 0;\nCoreLock core;\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n call core.Take;\n if n > 9\n  call core.Give;\n  return;\n ;;\n call Add: n;\n total++;\n call core.Give;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]\n}\n", false)]
        [InlineData("phi.Test:Kernel\n{\nint total: 0;\nCoreLock core;\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n call core.Take;\n call Add: n;\n call core.Give;\n call Add: n;\n[end]\n[Add: int n: 0;]\n total is total + n;\n[end]\n}\n", true)]
        public void WhatAThreadSharesIsKnownAcrossClasses(string classes, bool warns)
        {
            CompileResult result = Compile("use proc.threads;\nuse proc.corelock;\n" + classes);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Equal(warns, result.Diagnostics.Any(d => d.Severity == Severity.Warning && d.Message.Contains("which shares 'total'")));
        }

        [Fact]
        public void AMethodAThreadRunsGetsOneWarningWithAllItWrites()
        {
            // one for the method, however many writes there are, which says that it may be fine and what to do if it isn't
            CompileResult result = Compile("struct.Point\n{\n int x;\n}\n" + ThreadKernel +
                "int most: 0;\nint t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n total++ n;\n if n > most\n  most is n;\n ;;\n total++;\n where.x is n;\n[end]" + "\n}\n");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Diagnostic said = Assert.Single(result.Diagnostics, d => d.Severity == Severity.Warning);
            Assert.Equal("Threads.Start runs Work on another thread, which shares 'total', 'most' and 'where' with the rest of the program. " +
                         "This may be fine: PHI can't see whether two threads ever use them at the same moment. If that can happen, write them " +
                         "in a locked block or with atomic, or use variables of the method's own instead", said.Message);
        }

        [Fact]
        public void AProgramsThreadWritingASharedVariableWarns()
        {
            // a program's threads (user.threads) are told apart from the rest of it the same way
            CompileResult result = Compile("use user.threads;\nphi.Test:Program\n{\n int total: 0;\n int t: (Threads.Start: addr Work 0);\n" +
                                           "[Work: int n: 0;]\n total++;\n[end]\n}\n");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains(result.Diagnostics, d => d.Severity == Severity.Warning
                && d.Message.Contains("Threads.Start runs Work on another thread, which shares 'total' with the rest of the program"));
        }

        [Theory]
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n atomic total++ n;\n locked guard\n  total is total + 1;\n ;;\n sums:n is n;\n int mine: n;\n mine++;\n[end]")]
        [InlineData("total++;\ncall Work: 1;\n[Work: int n: 0;]\n total++;\n[end]")]      // no thread runs it
        // (since 1.2.1) a method only ever called with a lock held, or from one that is: as PHI Media's assessment asked
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked guard\n  call Add: n;\n ;;\n[end]\n[Add: int n: 0;]\n total is total + n;\n call More;\n[end]\n[More]\n total++;\n[end]")]
        // (since 1.5) the same for one called by nothing but its name
        [InlineData("int t: (Threads.Start: addr Work 0);\n[Work: int n: 0;]\n locked guard\n  int a: (Next);\n ;;\n[end]\n[Next]\n total++;\n[end: total]")]
        public void AThreadsGuardedOrOwnWritesDontWarn(string body)
        {
            CompileResult result = Compile("struct.Point\n{\n int x;\n}\n" + ThreadKernel + body + "\n}\n");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Severity.Warning);
        }

        [Theory]
        // a pointer into the method's own text, handed back through a variable (the PhiOS wallpaper bug)
        [InlineData("call W: 1;\n[W: int n: 0;]\n str names: 'Ocean' 'Meadow';\n ptr<u8> name: names:n;\n[end: name]", "this points into 'names', which belongs to W")]
        [InlineData("call W;\n[W]\n str s: 'hi';\n ptr<u8> p: s;\n return p;\n[end: p]", "this points into 's'")]
        [InlineData("call W;\n[W]\n int x: 5;\n[end: addr x]", "this points into 'x'")]
        [InlineData("ptr<u8> kept: 0;\ncall W;\n[W]\n str s: 'hi';\n kept is s;\n[end]", "can't be kept in a class variable")]
        public void PointersIntoAMethodsOwnMemoryCantOutliveIt(string body, string message) => AssertError(Kernel(body), message);

        [Theory]
        [InlineData("str names: 'Ocean' 'Meadow';\ncall W: 1;\n[W: int n: 0;]\n ptr<u8> name: names:n;\n[end: name]")]   // the class's own array
        [InlineData("call W: 1;\n[W: int n: 0;]\n str names: 'Ocean' 'Meadow';\n str name: names:n;\n[end: name]")]    // a copy, as a str
        [InlineData("call W: 0;\n[W: ptr<u8> text: 0;]\n ptr<u8> p: text + 1;\n[end: p]")]                              // the caller's text
        public void PointersThatOutliveTheMethodAreFine(string body)
        {
            CompileResult result = Compile(Kernel(body));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [InlineData("struct.A\n{\n str name;\n}\n", "a str field needs a size: str name: [24];")]
        [InlineData("struct.A\n{\n int n: [4];\n}\n", "only text takes a size after ':'")]
        [InlineData("struct.A\n{\n u8 big[20000000];\n}\n", "holds at most 16777216; put a bigger one on the heap, like ptr<u8> buffer: new u8[20000000];")]
        [InlineData("struct.A\n{\n u64 big[16000000];\n}\nstruct.B\n{\n A all[16];\n}\n", "is 2048000000 bytes, and an array holds at most 1073741824 (1 GB)")]
        public void TextFieldErrors(string structs, string message) => AssertError(structs + Kernel(""), message);

        [Theory]
        [InlineData("call Name: 'x';\n[Name: str target;]\n target is 'a';\n[end]", "Name writes 'target', so it needs a str to write into (a str variable or field), not a string literal")]
        [InlineData("call Pass: 5;\n[Pass: str t;]\n call Add: t;\n[end]\n[Add: str t;]\n t++ '!';\n[end]", "Pass writes 't', so it needs a str to write into (a str variable or field), not a number")]
        [InlineData("ptr<u8> p: 'x';\ncall Name: p;\n[Name: str target;]\n target:0 is 'a';\n[end]", "not 'p', a ptr<u8>")]
        [InlineData("method<str> f: addr Name;\n[Name: str target;]\n[end]", "needs a method<str>, but this is a method<str into>")]
        [InlineData("str s: '';\ncall Name: s;\n[Name: str target;]\n log sizeof target;\n[end]", "use target.max")]
        [InlineData("str s: '';\ncall Name: s;\n[Name: str target;]\n ask target;\n[end]", "ask into a str of this method's own")]
        public void TextParameterErrors(string body, string message) => AssertError(Kernel(body), message);

        [Theory]
        [InlineData("str names[4];", "texts that grow need 32-bit code")]
        [InlineData("str rows: [4];\ncall F: rows;\n[F: str rows[];]\n[end]", "a str array parameter needs 32-bit code")]
        public void TextArraysNeed32BitCodeToGrow(string body, string message) => AssertError(Boot(body), message);

        [Theory]
        [InlineData("struct.A\n{\n str lines[4];\n}\n", "a str array in a struct needs a size for each text: str lines[8]: [40];")]
        [InlineData("phi.B:Kernel\n{\n str names[];\n call F: names;\n [F: str rows[];]\n  int other[2];\n  rows is other;\n [end]\n}\n", "they have to hold the same kind")]
        [InlineData("phi.B:Kernel\n{\n str codes[2]: [3];\n call F: codes;\n [F: str rows[];]\n [end]\n}\n", "")]
        public void TextArrayErrors(string text, string message)
        {
            CompileResult result = Compile(text + (text.Contains("Kernel") ? "" : Kernel("")));
            Assert.False(result.Success);
            Assert.Contains(result.Diagnostics, d => d.Message.Contains(message));
        }

        const string GrowingBio = "struct.Account\n{\n new str bio;\n}\n";

        [Theory]
        [InlineData("Account a;", "Account owns objects (new fields, or arrays without a size), so PHI has to manage it: declare it with new")]
        [InlineData("Account list[4];", "Account owns objects")]
        [InlineData("new Account a;\nlog sizeof Account;", "Account's bio is text that grows, so Account's bytes hold where it is, not the text")]
        [InlineData("new Account a;\nlog sizeof a.bio;", "use .max")]
        public void AStructWithTextThatGrowsIsManaged(string body, string message) => AssertError(GrowingBio + Kernel(body), message);

        [Fact]
        public void AStrFieldWithoutASizeSaysBothWays() =>
            AssertError("struct.A\n{\n str bio;\n}\n" + Kernel(""), "or new str bio; is text that grows");

        [Fact]
        public void AListBoxTakesAStrArrayFilledAsItGoes()
        {
            CompileResult result = Compile("use gui.widgets;\n" + Kernel("ListBox list;\nstr names[atmost 8];\nnames++ 'a' 'b';\ncall list.SetList: names;"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void ATextParameterNeeds32BitCode() =>
            AssertError(Boot("str s: [4];\ncall Name: s;\n[Name: str target;]\n[end]"), "needs 32-bit code");

        [Fact]
        public void TextAMethodOnlyReadsCanBeAnything()
        {
            CompileResult result = Compile(Kernel("call Show: 'x';\ncall Show: 5;\nptr<u8> p: 'y';\ncall Show: p;\n[Show: str text;]\n log text;\n[end]"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void ParserRecoversAndReportsSeveralErrors()
        {
            CompileResult result = Compile(Boot("log 'a'\nint : 1;\nlog 'fine';\ncall ;"));
            Assert.True(result.Diagnostics.Count(d => d.Severity == Severity.Error) >= 3, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void ProgramsNeedABootloader()
        {
            AssertError("phi.K:OS\n{\n}\n", "needs a class that inherits Bootloader");
        }

        [Fact]
        public void VariablesAreNotSharedBetweenBootAndKernel()
        {
            AssertError("phi.B:Bootloader\n{\n int x: 1;\n call Bootloader.JumpToSectorTwo;\n}\nphi.K:OS\n{\n log x;\n}\n",
                        "built separately");
        }

        [Fact]
        public void ErrorsHaveLineAndColumn()
        {
            Diagnostic d = Compile(Boot("log 'ok';\n  log nope;")).Diagnostics.Single();
            Assert.StartsWith("test.phi:4:7: error:", d.ToString());
        }

        static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PHI.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
        }

        public static IEnumerable<object[]> RunnableSamples() =>
            new[] { "arcade.phi", "kernel.phi", "terminal.phi", "os.phi", "web.phi", "music.phi" }.Select(f => new object[] { f });

        // net.net and net.tcp use each other: checking one from disk (as an editor does, by its
        // full path) must not load it a second time as the embedded copy
        [Theory]
        [InlineData("net/tcp.phi")]
        [InlineData("net/net.phi")]
        [InlineData("net/http.phi")]
        public void LibraryFilesThatUseEachOtherCompileFromDisk(string file)
        {
            string path = Path.GetFullPath(Path.Combine(RepoRoot(), "lib", "phi", file));
            CompileResult result = PhiCompiler.Compile(path);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Theory]
        [MemberData(nameof(RunnableSamples))]
        public void SamplesCompile(string sample)
        {
            CompileResult result = PhiCompiler.Compile(Path.Combine(RepoRoot(), "samples", sample));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        public static IEnumerable<object[]> TutorialExamples() =>
            Directory.GetFiles(Path.Combine(RepoRoot(), "docs", "examples"), "*.phi").Select(f => new object[] { Path.GetFileName(f) });

        [Theory]
        [MemberData(nameof(TutorialExamples))]
        public void TutorialExamplesCompile(string example)
        {
            CompileResult result = PhiCompiler.Compile(Path.Combine(RepoRoot(), "docs", "examples", example));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }

        [Fact]
        public void SyntaxShowcaseParses()
        {
            // code.phi demonstrates syntax ideas rather than being a runnable program
            var diagnostics = new DiagnosticBag();
            Parser.Parse(SourceFile.Load(Path.Combine(RepoRoot(), "Syntax", "code.phi")), diagnostics);
            Assert.Empty(diagnostics.Items);
        }
    }
}
