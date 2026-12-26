using System.Text;

namespace Phi.Compiler.CodeGen.A64
{
    // What a branch reaches. A branch with a condition reaches 1 MB of code, and a test of one bit 32 KB. In a method bigger
    // than that, one whose label is further goes round a plain branch, which reaches 128 MB.
    public sealed partial class A64Generator
    {
        // (in instructions, with room for the ones that are put in: at most one for each that's there)
        const int Far = 80000, FarBit = 2500;

        /// <summary>A method's code, from started to the end of what's written.</summary>
        void ReachFar(int started)
        {
            if (code.Length - started < Far * 5) return;
            string[] lines = code.ToString(started, code.Length - started).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            var places = new Dictionary<string, int>();
            int count = 0;
            foreach (string line in lines)
            {
                if (!line.StartsWith('\t') && line.EndsWith(':')) places[line[..^1]] = count;
                count += Takes(line);
            }
            if (count < Far) return;

            code.Length = started;
            count = 0;
            for (int i = 0; i < lines.Length - 1; i++)
            {
                if (!Branch(lines[i], places, count)) code.AppendLine(lines[i]);
                count += Takes(lines[i]);
            }
        }

        /// <summary>How many instructions a line is, or the room of as many.</summary>
        static int Takes(string line)
        {
            if (line.Length <= 1 || line[0] != '\t') return 0;
            if (line[1] != '.') return 1;
            int values = line.Count(c => c == ',') + 1;
            return line.Length > 2 && line[2] == 'q' ? values * 2 : values;
        }

        /// <summary>A branch, or an address of something in the method (a jump table, where an error is caught), written so that it gets there; false for a line that does as it is.</summary>
        bool Branch(string line, Dictionary<string, int> places, int count)
        {
            if (line.Length <= 2 || line[0] != '\t') return false;
            string said = line.Split(';')[0].TrimEnd(' ');
            int target = said.LastIndexOf(' ') + 1;
            if (target <= 1) return false;
            int space = said.IndexOf(' ');
            string op = said[1..space], between = said[space..target], label = said[target..];
            bool address = op == "adr", bit = op is "tbz" or "tbnz";
            if (!op.StartsWith("b.") && op is not ("cbz" or "cbnz") && !bit && !address) return false;
            if (!places.TryGetValue(label, out int there) || Math.Abs(there - count) < (bit ? FarBit : Far)) return false;

            if (address)
            {
                string register = between.Trim(' ', ',');
                code.AppendLine($"\tadrp {register}, {label}@PAGE");
                code.AppendLine($"\tadd {register}, {register}, {label}@PAGEOFF");
                return true;
            }
            string round = NewLabel("round");
            code.AppendLine($"\t{Other(op)}{between}{round}");
            code.AppendLine($"\tb {label}");
            code.AppendLine($"{round}:");
            return true;
        }

        /// <summary>The branch taken when this one isn't.</summary>
        static string Other(string op) => op switch
        {
            "cbz" => "cbnz", "cbnz" => "cbz", "tbz" => "tbnz", "tbnz" => "tbz",
            "b.eq" => "b.ne", "b.ne" => "b.eq", "b.hs" => "b.lo", "b.lo" => "b.hs", "b.mi" => "b.pl", "b.pl" => "b.mi", "b.vs" => "b.vc", "b.vc" => "b.vs",
            "b.hi" => "b.ls", "b.ls" => "b.hi", "b.ge" => "b.lt", "b.lt" => "b.ge", "b.gt" => "b.le", "b.le" => "b.gt",
            _ => throw new InvalidOperationException(op),
        };
    }
}
