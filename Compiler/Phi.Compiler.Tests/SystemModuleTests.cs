namespace Phi.Compiler.Tests
{
    /// <summary>
    /// A system's own modules (phi.Name:Linux, :Windows ...) and the system calls declared in
    /// them (sys.Name: number ...;), H6 step 1: a module for another system is left out, and a
    /// system call goes only where its numbers belong.
    /// </summary>
    public class SystemModuleTests : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "phi-systems-" + Guid.NewGuid().ToString("N"));

        public SystemModuleTests() => Directory.CreateDirectory(root);
        public void Dispose() => Directory.Delete(root, recursive: true);

        /// <summary>Writes the files (name, text) next to each other and builds the first for host.</summary>
        CompileResult Build(Host host, params (string Name, string Text)[] files)
        {
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(root, name), text);
            return PhiCompiler.Compile(SourceFile.Load(Path.Combine(root, files[0].Name)), host: host);
        }

        static string Errors(CompileResult result) => string.Join("\n", result.Diagnostics.Select(d => d.Message));

        const string LinuxRaw = "phi.Raw:Linux\n{\n [Which]\n [end: 1]\n}\n";

        [Fact]
        public void ANameWithNoVersionForTheSystemSaysWhichItHas()
        {
            CompileResult result = Build(Host.Windows, ("main.phi", "use raw_linux;\nphi.Test:Program\n{\n log (Raw.Which) '\\n';\n}\n"),
                                         ("raw_linux.phi", LinuxRaw));
            Assert.False(result.Success);
            Assert.Contains("Raw has no version for Windows: there's only :Linux", Errors(result));
        }

        [Theory]
        [InlineData(Host.Linux64, false)]   // :Linux and :Linux64 are both 64-bit Linux's
        [InlineData(Host.Linux, true)]      // :Linux64 is left out of 32-bit Linux
        public void OneNameHasOneVersionForASystem(Host host, bool builds)
        {
            CompileResult result = Build(host, ("main.phi", "use raw_linux;\nuse raw_linux64;\nphi.Test:Program\n{\n log (Raw.Which) '\\n';\n}\n"),
                                         ("raw_linux.phi", LinuxRaw), ("raw_linux64.phi", "phi.Raw:Linux64\n{\n [Which]\n [end: 3]\n}\n"));
            Assert.Equal(builds, result.Success);
            if (!builds) Assert.Contains("Raw has a :Linux and a :Linux64 version, so which one 64-bit Linux builds is unclear", Errors(result));
        }

        [Fact]
        public void AFileForASystemHasOnlyThatSystemsClasses()
        {
            CompileResult result = Build(Host.Linux, ("main.phi", "use raw_linux;\nphi.Test:Program\n{\n log (Raw.Which) '\\n';\n}\n"),
                                         ("raw_linux.phi", LinuxRaw + "phi.Shared:Library\n{\n}\n"));
            Assert.Contains("this file is for :Linux (Raw), so each of its classes is too; Shared (:Library) goes in a file of its own", Errors(result));
        }

        [Fact]
        public void ASystemCallSaysWhatItGivesWhenItIsntAnInt()
        {
            string module = "phi.Raw:Linux64\n{\n [Page]\n  ptr<u8> page: (sys.Map: 0 4096 3 0x22 -1 0);\n [end: page]\n}\n" +
                            "sys.Map: 9  ptr<u8> address  u64 size  int protect  int flags  int fd  u64 offset: ptr<u8>;\n";
            CompileResult result = Build(Host.Linux64, ("main.phi", "use raw;\nphi.Test:Program\n{\n ptr<u8> p: (Raw.Page);\n p:0 is 7;\n}\n"), ("raw.phi", module));
            Assert.True(result.Success, Errors(result));
            // (whether all 64 bits come back is sys_calls_program's to show: its page is above 4 GB)
        }

        [Theory]
        // in the program's own class: its numbers belong to a system's module
        [InlineData("phi.Test:Program\n{\n}\nsys.GetPid: 20;\n", "", "sys.GetPid goes in a module for the system it calls")]
        // Windows has no system calls of its own
        [InlineData("use raw;\nphi.Test:Program\n{\n}\n", "phi.Raw:Windows\n{\n}\nsys.GetPid: 20;\n", "Windows has no system calls a program makes itself")]
        // used from outside the system's module
        [InlineData("use raw;\nphi.Test:Program\n{\n log (sys.GetPid);\n}\n", "phi.Raw:Linux\n{\n}\nsys.GetPid: 20;\n", "used only in a module for a system that has them")]
        // too few values
        [InlineData("use raw;\nphi.Test:Program\n{\n}\n", "phi.Raw:Linux\n{\n [Say]\n  int n: (sys.Write: 1);\n [end]\n}\nsys.Write: 4  int fd  ptr<u8> data  u32 length;\n",
                    "sys.Write takes 3 values (fd, data, length), but was given 1")]
        // one that isn't declared
        [InlineData("use raw;\nphi.Test:Program\n{\n}\n", "phi.Raw:Linux\n{\n [Say]\n  int n: (sys.Fork: 0);\n [end]\n}\n", "there's no system call sys.Fork for Linux")]
        public void ASystemCallGoesWhereItsNumbersBelong(string main, string module, string error)
        {
            var files = new List<(string, string)> { ("main.phi", main) };
            if (module.Length > 0) files.Add(("raw.phi", module));
            CompileResult result = Build(main.Contains("Windows") || module.Contains(":Windows") ? Host.Windows : Host.Linux, files.ToArray());
            Assert.False(result.Success);
            Assert.Contains(error, Errors(result));
        }

        const string User32 = "use 'user32.dll' as User32;\nphi.Win:Windows\n{\n [Beep]\n [end: (User32.MessageBeep: 0)]\n" +
                              " [Upper: ptr<u8> text: 0;]\n [end: (User32.CharUpperA: text)]\n}\n" +
                              "User32.MessageBeep: u32 kind;\nUser32.CharUpperA: ptr<u8> text: ptr<u8>;\n" +
                              "User32.MessageBoxA: ptr<u8> window  ptr<u8> text  ptr<u8> title  u32 kind;\n";

        [Theory]
        // in a module for another system, or none
        [InlineData("use 'user32.dll' as User32;\nphi.Raw:Linux\n{\n}\n", Host.Linux, "'user32.dll' is an outside library, named in a :Windows or :MacOS module, or in one that's no system's own")]
        [InlineData("phi.Win:Windows\n{\n [Beep]\n [end: (User32.MessageBeep: 0)]\n}\n", Host.Windows, "unknown method 'User32.MessageBeep'")]
        // a name that reads as a class's
        [InlineData("use 'user32.dll' as user32;\nphi.Win:Windows\n{\n}\n", Host.Windows, "a library's name reads as a class's does, so it starts with a capital: as User32")]
        // what it takes is checked, and only what goes in a register
        [InlineData("use 'user32.dll' as User32;\nphi.Win:Windows\n{\n [Beep]\n [end: (User32.MessageBeep)]\n}\nUser32.MessageBeep: u32 kind;\n", Host.Windows,
                    "User32.MessageBeep takes 1 value (kind), but was given 0")]
        [InlineData("use 'msvcrt.dll' as C;\nphi.Win:Windows\n{\n}\nC.half: f16 x;\n", Host.Windows, "C.half's 'x' is an f16, and an outside function's floats are f64 and f32")]
        public void AnOutsideFunctionGoesWhereItsLibraryIs(string module, Host host, string error)
        {
            CompileResult result = Build(host, ("main.phi", "use win;\nphi.Test:Program\n{\n}\n"), ("win.phi", module));
            Assert.False(result.Success);
            Assert.Contains(error, Errors(result));
        }

        [Theory]
        [InlineData(Host.MacOS)]
        [InlineData(Host.Linux64)]
        [InlineData(Host.Windows64)]
        public void ABuiltInAnsweredByItsSystemsMethodTakesWhatTheBuiltInTakes(Host host)
        {
            // HostThreads.ThreadStart has defaults for the stack; OS.ThreadStart doesn't. 1.0 built a
            // two-argument call for macOS, and the thread crashed on no stack (PHI OS: an error)
            CompileResult result = Build(host, ("main.phi", "phi.Test:Program\n{\n int t: (OS.ThreadStart: addr Body 0);\n exit 0;\n [Body: int unused: 0;]\n [end]\n}\n"));
            Assert.Contains("OS.ThreadStart takes 4 arguments (method value stackBottom stackTop) but was given 2", Errors(result));
        }

        [Fact]
        public void AnOutsideFunctionIsCalledOnlyFromItsModule()
        {
            CompileResult result = Build(Host.Windows, ("main.phi", "use win;\nphi.Test:Program\n{\n log (User32.MessageBeep: 0);\n}\n"), ("win.phi", User32));
            Assert.Contains("User32.MessageBeep is a function of 'user32.dll', used only from a :Windows or :MacOS module (for now), not from Test (:Program)", Errors(result));
        }

        [Fact]
        public void TwoModulesMayDeclareTheSameCallTheSameWayButNotDifferently()
        {
            // lib/phi/host/linux32.phi declares sys.Close: 6 int fd; and so may a program's own module
            string same = "phi.Raw:Linux32\n{\n [Shut]\n [end: (sys.Close: 3)]\n}\nsys.Close: 6  int handle;\n";
            CompileResult result = Build(Host.Linux, ("main.phi", "use raw;\nphi.Test:Program\n{\n call OS.Sleep: 1;\n log (Raw.Shut);\n}\n"), ("raw.phi", same));
            Assert.True(result.Success, Errors(result));

            string other = "phi.Raw:Linux32\n{\n [Shut]\n [end: (sys.Close: 3)]\n}\nsys.Close: 7  int handle;\n";
            result = Build(Host.Linux, ("main.phi", "use raw;\nphi.Test:Program\n{\n call OS.Sleep: 1;\n log (Raw.Shut);\n}\n"), ("raw.phi", other));
            Assert.Contains("sys.Close is declared differently in lib/phi/host/linux32.phi (number 6: int)", Errors(result));

            string function = "use 'kernel32.dll' as Kernel32;\nphi.Win:Windows\n{\n [Shut]\n [end: (Kernel32.CloseHandle: 0)]\n}\nKernel32.CloseHandle: u32 handle;\n";
            result = Build(Host.Windows, ("main.phi", "use win;\nphi.Test:Program\n{\n log (OS.FileSize: 'x');\n log (Win.Shut);\n}\n"), ("win.phi", function));
            Assert.Contains("Kernel32.CloseHandle is declared differently in lib/phi/host/files_windows.phi (ptr<u8>)", Errors(result));
        }

        [Theory]
        [InlineData("use 'user32.dll' as User32;\nphi.Win:Windows\n{\n [Go]\n  int n: 1;\n [end: (User32.EnumWindows: addr foreign n 0)]\n}\nUser32.EnumWindows: ptr<u8> callback  ptr<u8> value;\n",
                    Host.Windows, "addr foreign takes a method")]
        [InlineData("use 'user32.dll' as User32;\nphi.Win:Windows\n{\n [On: f16 x: 0;]\n [end: 1]\n [Go]\n [end: (User32.EnumWindows: addr foreign On 0)]\n}\nUser32.EnumWindows: ptr<u8> callback  ptr<u8> value;\n",
                    Host.Windows, "On's 'x' is an f16, and an outside function's floats are f64 and f32")]
        [InlineData("phi.Raw:Linux\n{\n [On]\n [end: 1]\n [Go]\n  ptr<u8> p: addr foreign On;\n [end: 0]\n}\n",
                    Host.Linux, "addr foreign On is for outside code to call, which it does in Windows, macOS and 64-bit Linux programs (for now)")]
        public void AForeignEntryIsForAMethodThatTakesWhatARegisterHolds(string module, Host host, string error)
        {
            CompileResult result = Build(host, ("main.phi", "use win;\nphi.Test:Program\n{\n}\n"), ("win.phi", module));
            Assert.False(result.Success);
            Assert.Contains(error, Errors(result));
        }

        [Theory]
        [InlineData(Host.Linux, 12, 12, 4)]         // a pointer on 4s
        [InlineData(Host.Linux64, 12, 24, 8)]       // a pointer on 8s: padding before it, and at the end
        public void AForeignStructIsLaidOutAsCDoes(Host host, int padded, int withPointer, int pointerAt)
        {
            string main = "struct.Padded foreign\n{\n u8 a;\n u32 b;\n u8 c;\n}\n" +
                          "struct.WithPointer foreign\n{\n u8 a;\n ptr<u8> p;\n u32 c;\n}\n" +
                          "struct.Packed\n{\n u8 a;\n u32 b;\n}\n" +
                          "phi.Test:Program\n{\n log (sizeof Padded) ' ' (sizeof WithPointer) ' ' (sizeof Packed);\n WithPointer w;\n w.p is 0;\n}\n";
            CompileResult result = Build(host, ("main.phi", main));
            Assert.True(result.Success, Errors(result));
            var fields = result.Syntax!.Structs.Single(s => s.Name == "WithPointer").Symbol!.Fields;
            Assert.Equal(pointerAt, fields[1].Offset);
            Assert.Equal(withPointer, result.Syntax.Structs.Single(s => s.Name == "WithPointer").Symbol!.Size);
            Assert.Equal(padded, result.Syntax.Structs.Single(s => s.Name == "Padded").Symbol!.Size);
            Assert.Equal(8, result.Syntax.Structs.Single(s => s.Name == "Packed").Symbol!.Size);   // every struct is laid out the same way
        }

        [Theory]
        [InlineData("str.name", "struct.S foreign\n{\n str name;\n}\n")]
        [InlineData("new", "struct.T\n{\n int x;\n}\nstruct.S foreign\n{\n new T t;\n}\n")]
        [InlineData("inner", "struct.T\n{\n int x;\n}\nstruct.S foreign\n{\n T inner;\n}\n")]
        public void AForeignStructHoldsOnlyWhatCDoes(string _, string structs)
        {
            CompileResult result = Build(Host.Linux, ("main.phi", structs + "phi.Test:Program\n{\n}\n"));
            Assert.False(result.Success);
            Assert.Contains("a foreign struct holds what C does", Errors(result));
        }
    }
}
