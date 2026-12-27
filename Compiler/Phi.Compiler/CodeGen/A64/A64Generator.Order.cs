using System.Text.RegularExpressions;
using Phi.Compiler.Semantics;
using Phi.Compiler.CodeGen.Ir;

namespace Phi.Compiler.CodeGen.A64
{
    // The memory model's promises for plain reads and writes of a class's memory (its variables,
    // and fields and elements of them: docs/language.md, "What threads see of each other's
    // writes"): each thread's writes are seen by the others in the order it made them, and its
    // reads happen in the order it made them. x86 gives that by itself; ARM's CPUs don't (an M2
    // showed a flag's new value with the data written before it still old, and the same with the
    // flag set by an atomic step). So here a read of a class's memory is followed by dmb ishld
    // (what's read or written after it waits for it) and a write is stlur (what was read or
    // written before it is seen first): x86's order. Measured on an M2: ldapr, the ordered read,
    // takes nearly four times as long as ldr where what's read next depends on it (a table
    // looked up a byte at a time: 2.9 ns a step, 0.8 with ldr and the barrier, as with ldr
    // alone), and a barrier before each write three times as long as stlur, which costs nothing.
    // What's reached through a pointer is read and written plainly, as C#'s is, but a class
    // variable read or written before or after it orders it too: a record on the heap with a
    // class variable that says it's ready is seen whole. A vec's 16 bytes have no ordered write:
    // dmb ish goes before one.
    public sealed partial class A64Generator
    {
        bool? ordered;

        /// <summary>
        /// True when the program may have another thread, so its class memory is read and written in
        /// order: it starts one (OS.ThreadCreate, which user.threads calls, in its code or an assembly
        /// block's or a compiled library's), or C may call it back, maybe from a thread of C's own; and a
        /// compiled library always, as it can't know what program it goes into. A program with one
        /// thread can't see an order, and pays nothing (the benchmarks', a single thread each, took
        /// up to 1.19 times as long with every read and write ordered).
        /// </summary>
        bool Ordered => ordered ??= program.Library != null
            || unit.ForeignC.Count > 0 || unit.ForeignEntries.Count > 0
            || unit.CompiledLibraries.Any(c => c.RuntimeSymbols.Contains("OS_ThreadCreate"))
            || unit.RawBlocks.Any(r => r.Text.Contains("ThreadCreate") || r.Text.Contains("pthread_create"))
            || unit.Classes.SelectMany(c => c.Body).Concat(unit.Methods.Where(m => !m.IsOutside).SelectMany(m => m.Decl.Body))
                .SelectMany(Syntax.SyntaxWalker.Nodes)
                .Any(n => n is Syntax.CallExpr { Resolved: Semantics.BuiltinFunction { Label: "OS_ThreadCreate" } }
                       or Syntax.CallStmt { Resolved: Semantics.BuiltinFunction { Label: "OS_ThreadCreate" } });

        /// <summary>
        /// The class variables (their labels) a method writes, or whose address goes anywhere but
        /// into a read of them: what may change once threads run. The others (a table written in
        /// as the program's data, read and never written) can't be seen to change, so a read of
        /// one is in order whenever it's made, and needs no barrier: see DropOrders.
        /// </summary>
        readonly HashSet<string> classWritten = new(StringComparer.Ordinal);

        /// <summary>What a barrier after a read of the class variable at label is marked with, for DropOrders.</summary>
        const string OrderMark = " ; order ";

        static readonly Regex OrderLine = new(@"^\tdmb ishld ; order (\S+)\r?\n", RegexOptions.Multiline);

        /// <summary>
        /// A whole program's code, with the barrier after each read of a class variable nothing writes
        /// taken out (AV1's tables, which its inverse transforms read for every block: the decoder on
        /// four threads was 1.03 times slower with them). A compiled library keeps them all, as a
        /// program it goes into may write its variables.
        /// </summary>
        string DropOrders(string text)
        {
            var written = new HashSet<string>(classWritten, StringComparer.Ordinal);
            foreach (VariableSymbol v in reachedByAddress ??= X86Generator.ReachedByAddress(unit)) written.Add(v.Label);
            return OrderLine.Replace(text, m => written.Contains(m.Groups[1].Value) || written.Contains(m.Groups[1].Value.Replace("VALUE_", "")) ? m.Value : "");
        }

        sealed partial class Emitter
        {
            /// <summary>True when the place is in a class's memory (not the frame).</summary>
            bool ClassPlace(string place) => g.Ordered && !FramePlace.IsMatch(place.Trim()) && GlobalPlace.IsMatch(place.Trim());

            /// <summary>
            /// True when v is a class's variable's address, or that plus an offset, wherever it's given:
            /// an element or field named (data:i, many:k.y). A while's condition is written twice, before
            /// the loop and at its end, so an address in one is given in both places, the same one. A
            /// pointer a loop steps or that's given another address (an interpreter's sp, made from addr
            /// stack) is what a pointer reaches, read and written plainly, as the memory model has it.
            /// </summary>
            bool ClassBase(VReg v) => g.Ordered && (classBases ??= ClassBases()).ContainsKey(v);

            /// <summary>Each value that's a class's variable's address, or that plus an offset, wherever it's given: the variable's label.</summary>
            Dictionary<VReg, string>? classBases;

            Dictionary<VReg, string> ClassBases()
            {
                var defs = Definitions();
                var yes = new Dictionary<VReg, string>();
                var seen = new HashSet<VReg>();
                string? Root(VReg v)
                {
                    if (yes.TryGetValue(v, out string? known)) return known;
                    if (!seen.Add(v) || !defs.TryGetValue(v, out var list)) return null;
                    string? root = null;
                    foreach (Instr def in list)
                    {
                        string? one = def switch
                        {
                            AddrI a => ClassLabel(a.Label),
                            CopyI { Src.Reg: VReg s } => Root(s),
                            BinI { Op: BinOp.Add } add => (add.A.Reg is VReg x ? Root(x) : null) ?? (add.B.Reg is VReg y ? Root(y) : null),
                            _ => null,
                        };
                        if (one == null || (root != null && root != one)) return null;
                        root = one;
                    }
                    if (root != null) yes[v] = root;
                    return root;
                }
                foreach (VReg v in defs.Keys) Root(v);
                return yes;
            }

            Dictionary<VReg, List<Instr>> Definitions()
            {
                var defs = new Dictionary<VReg, List<Instr>>();
                foreach (Block b in fn.Blocks)
                    foreach (Instr i in b.Instrs)
                        if (RegisterAllocator.Def(i) is VReg d)
                        {
                            if (!defs.TryGetValue(d, out var list)) defs[d] = list = new List<Instr>();
                            list.Add(i);
                        }
                return defs;
            }

            /// <summary>A class's variable's label, from a place in it ("label + 8"), or null (the frame, or not a place).</summary>
            static string? ClassLabel(string place)
            {
                place = place.Trim();
                if (FramePlace.IsMatch(place)) return null;
                return GlobalPlace.Match(place) is { Success: true } m ? m.Groups[1].Value : null;
            }

            /// <summary>The barrier after a read of a class's memory, marked with the variable's label when it's known (DropOrders).</summary>
            void ReadOrdered(string? label) => E(label != null ? $"dmb ishld{OrderMark}{label}" : "dmb ishld");

            /// <summary>
            /// The class variables this method writes, or whose address it uses for anything but a
            /// read through it, into the generator's classWritten: a store to one, its address
            /// stored, passed, compared or written through (data:i is ...), and any place another
            /// instruction names (text, objects, locks). Every value made from an address is followed,
            /// however often it's given.
            /// </summary>
            void NoteWrites()
            {
                var from = new Dictionary<VReg, HashSet<string>>();
                for (bool grew = true; grew;)
                {
                    grew = false;
                    foreach (Block b in fn.Blocks)
                        foreach (Instr i in b.Instrs)
                        {
                            IEnumerable<string>? labels = i switch
                            {
                                AddrI a when ClassLabel(a.Label) is string l => new[] { l },
                                CopyI { Src.Reg: VReg s } when from.ContainsKey(s) => from[s],
                                BinI { Op: BinOp.Add or BinOp.Sub } bin => (bin.A.Reg is VReg x && from.TryGetValue(x, out var fx) ? fx : Enumerable.Empty<string>())
                                    .Concat(bin.B.Reg is VReg y && from.TryGetValue(y, out var fy) ? fy : Enumerable.Empty<string>()),
                                _ => null,
                            };
                            if (labels == null || RegisterAllocator.Def(i) is not VReg d) continue;
                            if (!from.TryGetValue(d, out var set)) from[d] = set = new HashSet<string>(StringComparer.Ordinal);
                            foreach (string l in labels.ToList()) grew |= set.Add(l);
                        }
                }
                void Escapes(VReg v)
                {
                    if (from.TryGetValue(v, out var labels)) g.classWritten.UnionWith(labels);
                }
                foreach (Block b in fn.Blocks)
                {
                    foreach (Instr i in b.Instrs)
                    {
                        switch (i)
                        {
                            case LoadI:
                            case AddrI:
                                continue;
                            case StoreI st:
                                if (ClassLabel(st.Place) is string written) g.classWritten.Add(written);
                                if (st.Src.Reg is VReg stored) Escapes(stored);
                                continue;
                            case LoadIdxI li:
                                // (read through: fine; an index that's an address is used as a number)
                                if (li.Index.Reg is VReg ix) Escapes(ix);
                                continue;
                            case CopyI { Src.Reg: not null }:
                                continue;
                            case BinI { Op: BinOp.Add or BinOp.Sub }:
                                continue;
                        }
                        foreach (VReg used in RegisterAllocator.Uses(i)) Escapes(used);
                        foreach (var property in i.GetType().GetProperties())
                        {
                            object? value = property.GetValue(i);
                            if (value is string place && ClassLabel(place) is string named) g.classWritten.Add(named);
                            else if (value is IEnumerable<StoreI> held)
                                foreach (StoreI h in held)
                                    if (ClassLabel(h.Place) is string heldLabel) g.classWritten.Add(heldLabel);
                        }
                    }
                    foreach (VReg used in RegisterAllocator.Uses(b.End)) Escapes(used);
                }
            }

            /// <summary>The address of base + index * scale, as Access reads it: a register and an offset.</summary>
            (string Base, long Offset) ElementAt(VReg baseValue, Opnd index, int scale, int size, bool? extend)
            {
                if (extend is bool signed)
                {
                    string xb = Get(baseValue, "x16", true);
                    string ew = Get(index.Reg!, "x17", false);
                    int by = scale == 1 ? 0 : size switch { 1 => 0, 2 => 1, 4 => 2, 8 => 3, _ => 4 };
                    E($"add x16, {xb}, {ew}, {(signed ? "sxtw" : "uxtw")}{(by == 0 ? "" : $" #{by}")}");
                    return ("x16", 0);
                }
                return Element(baseValue, index, scale);
            }

            /// <summary>"[b, #off]" for an ordered instruction, whose offset is -256 to 255 (x16 made the address when it isn't).</summary>
            string Ordered(string b, long off)
            {
                if (off < -256 || off > 255)
                {
                    AddImm("x16", b, off);
                    (b, off) = ("x16", 0);
                }
                return off == 0 ? $"[{b}]" : $"[{b}, #{off}]";
            }

            /// <summary>src written to a class's memory at what address gives (made after src is in a register), ordered.</summary>
            void OrderedStore(Opnd src, MemKind kind, Func<(string Base, long Offset)> address)
            {
                string s;
                string op;
                if (kind is MemKind.F64 or MemKind.F32 or MemKind.F16)
                {
                    string d = StoreFloat(src, kind);
                    s = kind == MemKind.F64 ? "x9" : "w9";
                    E($"fmov {s}, {d}");
                    op = kind == MemKind.F16 ? "stlurh" : "stlur";
                }
                else
                {
                    var (_, plain, size) = Ops(kind);
                    s = GetOp(src, "x9", size == 8);
                    op = plain switch { "strb" => "stlurb", "strh" => "stlurh", _ => "stlur" };
                }
                var (b, off) = address();
                E($"{op} {s}, {Ordered(b, off)}");
            }
        }
    }
}
