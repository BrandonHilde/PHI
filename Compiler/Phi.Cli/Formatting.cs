using Phi.Compiler;
using Phi.Compiler.Language;

namespace Phi.Cli
{
    /// <summary>phi fmt: each file or folder of .phi files named, laid out in place.</summary>
    public static class Formatting
    {
        public static int Run(IReadOnlyList<string> paths, bool checkOnly)
        {
            if (paths.Count == 0) throw new ArgumentException("fmt needs a .phi file or a folder");

            var files = new List<string>();
            foreach (string path in paths)
            {
                if (File.Exists(path)) files.Add(path);
                else if (Directory.Exists(path)) files.AddRange(PhiFilesIn(path));
                else throw new ArgumentException($"file not found: {path}");
            }

            int changed = 0, failed = 0;
            foreach (string path in files)
            {
                string text = File.ReadAllText(path);
                var diagnostics = new DiagnosticBag();
                string? laid = Formatter.Format(new SourceFile(path, text), diagnostics);
                if (laid == null)
                {
                    foreach (Diagnostic d in diagnostics.Items.Where(d => d.Severity == Severity.Error)) Console.Error.WriteLine(d);
                    failed++;
                    continue;
                }
                if (laid == text) continue;
                if (Spoiled(path))
                {
                    Console.Error.WriteLine($"{path} isn't all UTF-8, and laying it out would lose the bytes that aren't: save it as UTF-8 first");
                    failed++;
                    continue;
                }
                changed++;
                if (checkOnly) Console.WriteLine($"{path} would change");
                else
                {
                    Save(path, laid);
                    Console.WriteLine($"{path} laid out");
                }
            }

            if (failed > 0) Console.Error.WriteLine($"{failed} file{(failed == 1 ? "" : "s")} left alone, with errors to fix first");
            if (changed == 0 && failed == 0) Console.WriteLine($"{files.Count} file{(files.Count == 1 ? "" : "s")} laid out already");
            return failed > 0 || checkOnly && changed > 0 ? 1 : 0;
        }

        /// <summary>
        /// A file's new text in place of what it has. It's written beside it first, so where there's no room for it the
        /// file is still as it was; then over the file itself, which stays the one it is (its rights, and what links to it).
        /// </summary>
        static void Save(string path, string laid)
        {
            byte[] had = File.ReadAllBytes(path);
            string beside = path + ".new";
            for (int n = 2; Path.Exists(beside); n++) beside = $"{path}.new{n}";
            try { File.WriteAllText(beside, laid); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                File.Delete(beside);
                throw new IOException($"can't write {beside}: {e.Message} {path} is as it was");
            }
            try { File.WriteAllText(path, laid); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(had)) throw new IOException($"can't write all of {path}: {e.Message} Its text is in {beside}");
                File.Delete(beside);
                throw;
            }
            File.Delete(beside);
        }

        /// <summary>Has it bytes that aren't UTF-8's? (What's read in their place can't be undone. One that starts as UTF-16 or UTF-32 does is read as that.)</summary>
        static bool Spoiled(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }) || bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })
                || bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xFE, 0xFF })) return false;
            try { new System.Text.UTF8Encoding(false, true).GetCharCount(bytes); }
            catch (System.Text.DecoderFallbackException) { return true; }
            return false;
        }

        static IEnumerable<string> PhiFilesIn(string folder)
        {
            // (by name: a folder's own order is another on every disk)
            foreach (string file in Directory.GetFiles(folder, "*.phi").Order(StringComparer.Ordinal)) yield return file;
            foreach (string sub in Directory.GetDirectories(folder).Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(sub);
                if (name is "build" or "bin" or "obj" or "node_modules" || name.StartsWith('.')) continue;
                foreach (string file in PhiFilesIn(sub)) yield return file;
            }
        }
    }
}
