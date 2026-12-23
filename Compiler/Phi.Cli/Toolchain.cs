using System.Diagnostics;

namespace Phi.Cli
{
    /// <summary>
    /// Locates the external tools PHI depends on (an assembler, qemu) and runs them.
    /// Set PHI_NASM, PHI_PHIASM or PHI_QEMU to override the executable paths.
    /// </summary>
    public static class Toolchain
    {
        static readonly string[] NasmFallbacks =
        {
            @"C:\Program Files\NASM\nasm.exe",
            @"C:\Program Files (x86)\NASM\nasm.exe",
            // (where NASM's installer puts it for one user, with no administrator: not on the PATH)
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bin", "NASM", "nasm.exe"),
        };

        static readonly string[] QemuFallbacks =
        {
            @"C:\Program Files\qemu\qemu-system-i386.exe",
        };

        public static string Nasm => Find("PHI_NASM", "nasm", NasmFallbacks);

        /// <summary>
        /// PHI Assembler (github.com/BrandonHilde/PHI-Assembler), which takes NASM's options and makes
        /// its bytes. The one beside phi comes first: it's the one that phi was released with.
        /// </summary>
        public static string Phiasm => Find("PHI_PHIASM", "phiasm", BesidePhi("phiasm"), preferFallbacks: true);

        static string[] BesidePhi(string name)
        {
            string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
            return new[] { Path.GetDirectoryName(Environment.ProcessPath), AppContext.BaseDirectory }
                .Where(folder => !string.IsNullOrEmpty(folder)).Select(folder => Path.Combine(folder!, exe)).ToArray();
        }

        /// <summary>What turns x86 assembly into machine code: --assembler, or PHI_ASSEMBLER, or NASM.</summary>
        public static Assembler Assembler { get; set; } = Assembler.Nasm;

        /// <summary>The one a name says (nasm, phi or both), or an error that lists them.</summary>
        public static Assembler ParseAssembler(string name, string from) => name.Trim().ToLowerInvariant() switch
        {
            "nasm" or "clang" => Assembler.Nasm,
            "phi" => Assembler.Phi,
            "both" => Assembler.Both,
            _ => throw new ArgumentException($"{from} takes the assembler: nasm (for x86) or clang (for ARM), phi (PHI's own), or both (which checks that they make the same bytes)"),
        };

        /// <summary>What to say of phiasm's bytes beside NASM's: nothing (null) when they're the same.</summary>
        public static string? Difference(byte[] nasms, byte[] phiasms)
        {
            int same = nasms.AsSpan().CommonPrefixLength(phiasms);
            return same == nasms.Length && same == phiasms.Length ? null
                : $"its bytes aren't NASM's: the first that differs is {same}, and NASM made {nasms.Length} where phiasm made {phiasms.Length}";
        }

        /// <summary>
        /// Assembles one file with the assembler that's chosen, into <paramref name="made"/>. With both,
        /// what NASM makes is used, and bytes of phiasm's that aren't the same are a failure.
        /// </summary>
        /// <param name="options">-f, and any -l and -d: what comes before the output and the input</param>
        public static Assembled Assemble(string source, string made, IReadOnlyList<string> options, string? folder = null)
        {
            Assembled With(string tool, string exe, string output, IEnumerable<string> chosen)
            {
                var clock = Stopwatch.StartNew();
                var (code, text) = Run(exe, chosen.Concat(new[] { "-o", output, source }), folder);
                return new Assembled(tool, code == 0, text, clock.Elapsed);
            }

            if (Assembler == Assembler.Nasm) return With("nasm", Nasm, made, options);
            if (Assembler == Assembler.Phi)
            {
                Assembled phi = With("phiasm", Phiasm, made, options);
                return phi.Worked ? phi : phi with { Output = phi.Output + "\n(--assembler nasm builds with NASM instead)" };
            }

            string other = made + ".phiasm";
            try
            {
                // (phiasm first: where there's a listing or a map, NASM's is the one left)
                Assembled phi = With("phiasm", Phiasm, other, options);
                Assembled nasm = With("nasm", Nasm, made, options);
                if (!nasm.Worked) return nasm;
                if (!phi.Worked) return phi with { Output = phi.Output + "\n(NASM assembles it)" };
                return Difference(File.ReadAllBytes(made), File.ReadAllBytes(other)) is string difference
                    ? new Assembled("phiasm", false, difference, phi.Took)
                    : nasm;
            }
            finally
            {
                try { File.Delete(other); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Which compiler builds a macOS program: this one, or the one written in PHI (Compiler/phi), or
        /// both, which fails where they differ. PHI_COMPILER says; it's for the time there are two.
        /// </summary>
        public static WhichCompiler Compiler { get; } = (Environment.GetEnvironmentVariable("PHI_COMPILER") ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "cs" => WhichCompiler.CSharp,
            "phi" => WhichCompiler.Phi,
            "both" => WhichCompiler.Both,
            _ => throw new ArgumentException("PHI_COMPILER takes the compiler: cs, phi (the one written in PHI), or both (which checks that they make the same program)"),
        };

        /// <summary>The phi written in PHI, which PHI_SELF names, or phi-self beside this one.</summary>
        public static string SelfHosted => Find("PHI_SELF", "phi-self", BesidePhi("phi-self"), preferFallbacks: true);

        public static string Qemu => Find("PHI_QEMU", "qemu-system-i386", QemuFallbacks);

        /// <summary>
        /// Apple's clang, which assembles a macOS program's ARM code and links it with libSystem
        /// (and signs it, as Apple Silicon needs). /usr/bin/clang first: it finds the SDK itself,
        /// where another clang on the PATH (Homebrew's LLVM) may not.
        /// </summary>
        public static string Clang => Find("PHI_CLANG", "clang", ClangFallbacks, preferFallbacks: true);

        static readonly string[] ClangFallbacks = { "/usr/bin/clang", "/Library/Developer/CommandLineTools/usr/bin/clang" };

        static string Find(string envVar, string name, string[] fallbacks, bool preferFallbacks = false)
        {
            string? env = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(env)) return env;

            if (preferFallbacks)
                foreach (string candidate in fallbacks)
                    if (File.Exists(candidate)) return candidate;

            string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
            string[] dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);

            foreach (string dir in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }

            foreach (string candidate in fallbacks)
                if (File.Exists(candidate)) return candidate;

            throw new ToolNotFoundException(name, envVar);
        }

        /// <summary>Runs a tool to completion and captures its output.</summary>
        public static (int ExitCode, string Output) Run(string exe, IEnumerable<string> args, string? folder = null)
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            if (folder != null) psi.WorkingDirectory = folder;
            foreach (string a in args) psi.ArgumentList.Add(a);

            using Process p = Process.Start(psi)!;
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            p.WaitForExit();

            return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
        }
    }

    public enum Assembler { Nasm, Phi, Both }

    public enum WhichCompiler { CSharp, Phi, Both }

    /// <param name="Tool">the one that made it, or that failed, for a message</param>
    /// <param name="Output">what it printed</param>
    public sealed record Assembled(string Tool, bool Worked, string Output, TimeSpan Took);

    public class ToolNotFoundException : Exception
    {
        public ToolNotFoundException(string tool, string envVar)
            : base($"Could not find '{tool}'. Install it and add it to PATH, or set {envVar} to its full path.") { }
    }
}
