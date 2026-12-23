namespace Phi.Cli
{
    /// <summary>
    /// A macOS program built by the phi that's written in PHI (Compiler/phi), for PHI_COMPILER=phi and both:
    /// so that phi test and the rest try that compiler as they try this one (SelfHostPlan.md, step d).
    /// </summary>
    public static class SelfHosted
    {
        public static BuildResult Build(string phiFile, string outDir, string appendSource, bool debug, bool app)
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
            BuildResult other = Build(phiFile, folder, appendSource, debug, app);
            string? differs = Different("error", built.Errors, other.Errors) ?? Different("warning", built.Warnings, other.Warnings);
            if (differs == null && built.Success)
            {
                // (with --debug the program names the folder its object file is in, so it's the assembly that's compared)
                string made = debug ? Path.Combine(outDir, Builder.WorkFolderName, "program.s") : built.ExecutablePath!;
                string others = debug ? Path.Combine(folder, Builder.WorkFolderName, "program.s") : other.ExecutablePath!;
                byte[] a = File.ReadAllBytes(made), b = File.ReadAllBytes(others);
                int same = a.AsSpan().CommonPrefixLength(b);
                if (same != a.Length || same != b.Length)
                    differs = $"the first byte of {made} that differs is {same}, of {a.Length} here and {b.Length} there";
            }
            if (differs != null) built.Errors.Add($"the phi written in PHI doesn't do the same for {phiFile}: {differs}");
            else if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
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
