using Phi.Compiler.Libraries;

namespace Phi.Cli
{
    /// <summary>
    /// A macOS program or library built by the phi that's written in PHI (Compiler/phi), for PHI_COMPILER=phi and both:
    /// so that phi test and the rest try that compiler as they try this one (SelfHostPlan.md, step d).
    /// </summary>
    public static class SelfHosted
    {
        public static BuildResult Build(string phiFile, string outDir, string appendSource, bool debug, bool app, bool withClang = false)
        {
            string name = Path.GetFileNameWithoutExtension(phiFile);
            var result = new BuildResult { ImagePath = Path.Combine(outDir, name + ".img") };
            var arguments = new List<string> { "build", phiFile, "--target", "macos", "-o", outDir };
            if (debug) arguments.Add("--debug");
            if (app) arguments.Add("--app");
            string? added = null;
            try
            {
                if (appendSource.Length > 0)
                {
                    added = Path.GetTempFileName();
                    File.WriteAllText(added, appendSource);
                    arguments.AddRange(new[] { "--added", added });
                }
                if (withClang) arguments.AddRange(new[] { "--assembler", "clang" });
                var (code, output) = Toolchain.Run(Toolchain.SelfHosted, arguments);
                foreach (string line in output.Split('\n'))
                {
                    if (line.Length == 0 || code == 0 && line.StartsWith("built the ")) continue;
                    if (line.StartsWith("warning: ") || line.Contains(": warning:")) result.Warnings.Add(Without("warning: ", line));
                    else result.Errors.Add(Without("error: ", line));
                }
                if (code != 0 && result.Errors.Count == 0) result.Errors.Add($"the phi written in PHI ended with {code}, and said nothing");
            }
            finally
            {
                if (added != null) File.Delete(added);
            }
            if (!result.Success) return result;
            result.IsProgram = true;
            result.ExecutablePath = Path.Combine(outDir, name);
            if (app)
            {
                result.AppPath = Path.GetFullPath(Path.Combine(outDir, name + ".app"));
                result.ExecutablePath = Path.Combine(result.AppPath, "Contents", "MacOS", name);
            }
            return result;
        }

        /// <summary>Builds it again with the other compiler, and adds an error to what this one made where they differ.</summary>
        public static void Compare(BuildResult built, string phiFile, string outDir, string appendSource, bool debug, bool app)
        {
            string folder = Path.Combine(outDir, Builder.WorkFolderName, "self");
            // (with Apple's assembler and linker, as this one's was: its own make the same program but for its UUID)
            BuildResult other = Build(phiFile, folder, appendSource, debug, app, withClang: true);
            string? differs = Different("error", built.Errors, other.Errors) ?? Different("warning", built.Warnings, other.Warnings);
            if (differs == null && built.Success)
            {
                // (with --debug the program names the folder its object file is in, so it's the assembly that's compared)
                string made = debug ? Path.Combine(outDir, Builder.WorkFolderName, "program.s") : built.ExecutablePath!;
                string others = debug ? Path.Combine(folder, Builder.WorkFolderName, "program.s") : other.ExecutablePath!;
                byte[] a = File.ReadAllBytes(made), b = File.ReadAllBytes(others);
                int same = a.AsSpan().CommonPrefixLength(b);
                // (codesign leaves what the linker had after an app's signature, where that was longer)
                if ((same != a.Length || same != b.Length) && !(app && a.Length == b.Length && same >= SignatureEnd(a)))
                    differs = $"the first byte of {made} that differs is {same}, of {a.Length} here and {b.Length} there";
            }
            if (differs != null) built.Errors.Add($"the phi written in PHI doesn't do the same for {phiFile}: {differs}");
            else if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }

        /// <summary>Where a macOS program's signature ends, which isn't always where its file does.</summary>
        static int SignatureEnd(byte[] program)
        {
            int at = 32;
            for (uint i = BitConverter.ToUInt32(program, 16); i > 0; i--)
            {
                if (BitConverter.ToUInt32(program, at) == 0x1D)                      // LC_CODE_SIGNATURE
                {
                    int start = BitConverter.ToInt32(program, at + 8);
                    return start + System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(program.AsSpan(start + 4));
                }
                at += BitConverter.ToInt32(program, at + 4);
            }
            return program.Length;
        }

        /// <summary>A library's version for macOS, into made; or what stopped it, with made null.</summary>
        public static List<string> Library(string phiFile, string work, List<string> warnings, out CompiledTarget? made)
        {
            string folder = Path.Combine(work, "self");
            var (code, output) = Toolchain.Run(Toolchain.SelfHosted, new[] { "build", phiFile, "--library", "--target", "macos", "-o", folder });
            var errors = new List<string>();
            foreach (string line in output.Split('\n'))
            {
                if (line.Length == 0 || code == 0 && line.StartsWith("built the ")) continue;
                bool warning = line.StartsWith("warning: ") || line.Contains(": warning:");
                List<string> list = warning ? warnings : errors;
                string said = Without(warning ? "warning: " : "error: ", line);
                if (!list.Contains(said)) list.Add(said);
            }
            made = null;
            if (code == 0 && errors.Count == 0)
                made = CompiledLibrary.Load(Path.Combine(folder, Path.GetFileNameWithoutExtension(phiFile) + CompiledLibrary.Extension)).Targets["macos"];
            else if (errors.Count == 0) errors.Add($"the phi written in PHI ended with {code}, and said nothing");
            return errors;
        }

        /// <summary>Where the library the phi written in PHI makes differs from this one's version for macOS, or null.</summary>
        public static string? LibraryDiffers(string name, CompiledTarget target, string phiFile, string work)
        {
            List<string> errors = Library(phiFile, work, new List<string>(), out CompiledTarget? made);
            if (made == null) return $"it builds here, and there: {errors[0]}";
            var here = new CompiledLibrary { Name = name };
            here.Targets["macos"] = target;
            string mine = Path.Combine(work, "here" + CompiledLibrary.Extension);
            here.Write(mine);
            byte[] a = File.ReadAllBytes(mine), b = File.ReadAllBytes(Path.Combine(work, "self", name + CompiledLibrary.Extension));
            int same = a.AsSpan().CommonPrefixLength(b);
            return same == a.Length && same == b.Length ? null : $"the first byte that differs is {same}, of {a.Length} here and {b.Length} there";
        }

        static string? Different(string what, List<string> here, List<string> there)
        {
            // (an error can be several lines, a tool's: they come back one by one)
            var ours = here.SelectMany(e => e.Split('\n')).Where(l => l.Length > 0).Select(l => Without(what + ": ", l)).ToList();
            for (int i = 0; i < Math.Max(ours.Count, there.Count); i++)
            {
                string mine = i < ours.Count ? ours[i] : "(nothing)", its = i < there.Count ? there[i] : "(nothing)";
                if (mine != its) return $"{what} {i + 1} is '{mine}' here, and '{its}' there";
            }
            return null;
        }

        static string Without(string start, string line) => line.StartsWith(start) ? line[start.Length..] : line;
    }
}
