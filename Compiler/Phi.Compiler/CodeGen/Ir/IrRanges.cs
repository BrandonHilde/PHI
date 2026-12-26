namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// An index check left out where the form shows it can't fail (64-bit code, x64's and ARM's,
    /// after small methods are put in where they're called): every value an index can have is worked out, and a check
    /// whose index is always inside its limit goes. As the binder's IndexExpr.Proved, which sees
    /// one expression: this sees a variable given an index worked out a line before (int pos:
    /// i * SIZE), a method's parameter once the method is put in (Put16's pos, the caller's
    /// pos + 6), and a test the code makes itself (if x >= 0 and x &lt; CELLS). Only a check that
    /// can't fail goes: a program does what it did, its errors and their lines with it.
    ///
    /// Each whole number's values are kept as a least and a greatest, as the number reads signed
    /// at its width. Arithmetic that could wrap gives the whole width (so it's checked, as the
    /// binder's ranges fall back to the type). Two kinds of value:
    ///  - one a branch tests against (a loop's counter, a variable an if guards): what it can be
    ///    is kept for each place in the method, narrowed along each way out of a test of it
    ///    (i &lt; n's true way: at most n's greatest less 1), and widened where ways meet;
    ///  - any other: everything any of its instructions can give it, wherever it's read. Not one
    ///    read before it's set (alive as the method starts), which could be anything.
    /// A variable whose address is taken is never known. Only what an index check can depend on is
    /// worked out: its index and its limit, what those are made from, and what a test of one is
    /// against. Worked out by going over the blocks
    /// until nothing changes; where ways meet again and a bound has grown, it goes straight to
    /// the nearest bound a test of that variable has given (a counter under i &lt; 100000 goes to
    /// 99999, not up one at a time), or to the width's own. A method it doesn't settle for in
    /// Passes goes is left as it was.
    /// PHI_OPT_OFF=ranges leaves every check; PHI_IR_TRACE says how many went.
    /// </summary>
    public static class IrRanges
    {
        const int Passes = 24;

        /// <summary>More than this many (blocks times tested variables) is left alone: the places kept would be too many.</summary>
        const long MostPlaces = 4_000_000;

        readonly record struct Range(long Lo, long Hi)
        {
            public bool None => Lo > Hi;
            public static readonly Range Nothing = new(1, 0);
            public static Range All(bool wide) => wide ? new(long.MinValue, long.MaxValue) : new(int.MinValue, int.MaxValue);
            public bool Is(bool wide) => this == All(wide);
            public Range Or(Range o) => None ? o : o.None ? this : new(Math.Min(Lo, o.Lo), Math.Max(Hi, o.Hi));
            public Range And(Range o) => None || o.None ? Nothing : new(Math.Max(Lo, o.Lo), Math.Min(Hi, o.Hi));
            public bool Within(Range o) => None || !o.None && Lo >= o.Lo && Hi <= o.Hi;
        }

        /// <summary>How many checks went.</summary>
        public static int Run(IrFunction fn)
        {
            if (!IrOptions.On("ranges")) return 0;
            if (!fn.Blocks.Any(b => b.Instrs.Any(i => i is CheckI))) return 0;
            // (an assembly block may write a variable of the method's where it is in the frame, which the form doesn't show)
            if (fn.Blocks.Any(b => b.Instrs.Any(i => i is RawCallI))) return 0;
            return new Pass(fn).Run();
        }

        sealed class Pass
        {
            readonly IrFunction fn;

            /// <summary>The variables a branch tests, each with its place in a block's state.</summary>
            readonly Dictionary<VReg, int> tested = new();

            /// <summary>The others: everything their instructions have given them so far, and how often that grew.</summary>
            readonly Dictionary<VReg, Range> anywhere = new();
            readonly Dictionary<VReg, int> grew = new();

            /// <summary>Read before they're set, or reached through an address: never known.</summary>
            readonly HashSet<VReg> unknown = new();

            /// <summary>Each tested variable's bounds a test has given: where a bound that grows goes to.</summary>
            readonly List<SortedSet<long>> marks = new();

            /// <summary>A block's state as it starts (null: not reached yet), and what goes along each way out of it.</summary>
            readonly Dictionary<Block, Range[]?> starts = new();

            /// <summary>How often each variable's bounds have grown at a block's start (see Visit).</summary>
            readonly Dictionary<Block, int[]> grown = new();
            const int Plainly = 6;
            readonly Dictionary<(Block From, Block To), Range[]> along = new();
            readonly Dictionary<Block, List<Block>> into = new();
            readonly HashSet<Block> caught = new();
            bool changed;

            /// <summary>An index check's answer can depend on it (the rest could be anything, here).</summary>
            readonly HashSet<VReg> matters = new();

            /// <summary>What an index check can depend on: what it reads, what makes that, and what a test of it is against.</summary>
            void Matter()
            {
                for (bool more = true; more;)
                {
                    int had = matters.Count;
                    for (int k = fn.Blocks.Count - 1; k >= 0; k--)
                    {
                        Block b = fn.Blocks[k];
                        if (b.End is BranchT br && matters.Contains(br.A)) matters.UnionWith(RegisterAllocator.Uses(b.End));
                        for (int n = b.Instrs.Count - 1; n >= 0; n--)
                            if (RegisterAllocator.Def(b.Instrs[n]) is VReg d ? matters.Contains(d) : b.Instrs[n] is CheckI)
                                matters.UnionWith(RegisterAllocator.Uses(b.Instrs[n]));
                    }
                    more = matters.Count > had;
                }
            }

            public Pass(IrFunction fn) => this.fn = fn;

            static bool Whole(VReg v) => !v.Float && !v.Vec;

            public int Run()
            {
                foreach (VReg v in Liveness.Of(fn).In[fn.Blocks[0]]) unknown.Add(v);
                Matter();
                foreach (Block b in fn.Blocks)
                {
                    starts[b] = null;
                    foreach (Block to in IrBuilder.Successors(b).Distinct())
                    {
                        if (!into.TryGetValue(to, out List<Block>? from)) into[to] = from = new List<Block>();
                        from.Add(b);
                    }
                    if (b.End is TryT t) caught.Add(t.Caught);
                    foreach (Instr i in b.Instrs)
                        if (i is CatchI c) caught.Add(c.Caught);
                    if (b.End is BranchT { Float: false, TestMask: null } br && matters.Contains(br.A) && Whole(br.A) && !br.A.Pinned && !tested.ContainsKey(br.A))
                    {
                        tested[br.A] = tested.Count;
                        marks.Add(new SortedSet<long>());
                    }
                }
                if (tested.Count * (long)fn.Blocks.Count > MostPlaces) return 0;

                for (int pass = 0; ; pass++)
                {
                    if (pass == Passes) return 0;
                    changed = false;
                    foreach (Block b in fn.Blocks) Visit(b, null);
                    if (!changed) break;
                }
                // settled: the same again, and each check whose index is always inside its limit goes
                int gone = 0;
                foreach (Block b in fn.Blocks)
                {
                    var leave = new List<Instr>();
                    Visit(b, leave);
                    if (leave.Count == 0) continue;
                    b.Instrs.RemoveAll(leave.Contains);
                    gone += leave.Count;
                }
                return gone;
            }

            Range[] Everything()
            {
                var all = new Range[tested.Count];
                foreach (var (v, at) in tested) all[at] = Range.All(v.Wide);
                return all;
            }

            /// <summary>One block: its state from the ways into it, its instructions, and what goes along each way out.</summary>
            void Visit(Block b, List<Instr>? leave)
            {
                Range[]? now;
                if (b == fn.Blocks[0] || caught.Contains(b)) now = Everything();
                else
                {
                    // (a throw comes to a catch's block from anywhere in what it guards: nothing is known there)
                    now = null;
                    foreach (Block from in into.GetValueOrDefault(b) ?? new List<Block>())
                    {
                        if (!along.TryGetValue((from, b), out Range[]? came)) continue;
                        if (now == null) now = (Range[])came.Clone();
                        else
                            for (int k = 0; k < now.Length; k++) now[k] = now[k].Or(came[k]);
                    }
                }
                if (now == null) return;
                if (leave == null)
                {
                    if (starts[b] is Range[] was)
                    {
                        // where a bound has grown since last time, it goes to the nearest a test has given
                        foreach (var (v, at) in tested)
                        {
                            Range w = was[at], n = now[at].Or(w);
                            if (n == w) continue;
                            changed = true;
                            // (to a bound a test has given, when there's one that far: a counter under
                            // i < 100000 goes to 99999 at once; with none yet, as far as it grew, a few
                            // times, and then to the width's own)
                            if (!grown.TryGetValue(b, out int[]? times)) grown[b] = times = new int[tested.Count];
                            bool plainly = ++times[at] <= Plainly;
                            Range all = Range.All(v.Wide);
                            long lo = n.Lo, hi = n.Hi;
                            if (lo < w.Lo)
                            {
                                var under = marks[at].GetViewBetween(long.MinValue, lo);
                                lo = under.Count > 0 ? under.Max : plainly ? lo : all.Lo;
                            }
                            if (hi > w.Hi)
                            {
                                var over = marks[at].GetViewBetween(hi, long.MaxValue);
                                hi = over.Count > 0 ? over.Min : plainly ? hi : all.Hi;
                            }
                            now[at] = new Range(Math.Max(lo, all.Lo), Math.Min(hi, all.Hi));
                        }
                        for (int k = 0; k < now.Length; k++) now[k] = now[k].Or(was[k]);
                    }
                    else changed = true;
                    starts[b] = (Range[])now.Clone();
                }
                else now = (Range[])starts[b]!.Clone();

                foreach (Instr i in b.Instrs)
                {
                    if (leave != null && i is CheckI check && Of(check.Index, now) is { None: false } index
                        && index.Lo >= 0 && index.Hi < Limit(check, now))
                        leave.Add(i);
                    if (RegisterAllocator.Def(i) is not VReg d || !matters.Contains(d) || !Whole(d)) continue;
                    Range gives = Gives(i, now).And(Range.All(d.Wide));
                    if (tested.TryGetValue(d, out int at)) now[at] = gives;
                    else if (!gives.None && !d.Pinned && !unknown.Contains(d))
                    {
                        Range had = anywhere.GetValueOrDefault(d, Range.Nothing), has = had.Or(gives);
                        if (has == had) continue;
                        // (a value that keeps growing, one made from itself round a loop: the whole width)
                        if (!had.None && (grew[d] = grew.GetValueOrDefault(d) + 1) > Plainly) has = Range.All(d.Wide);
                        anywhere[d] = has;
                        changed = true;
                    }
                }
                if (leave != null) return;
                foreach (Block to in IrBuilder.Successors(b).Distinct())
                {
                    Range[] goes = (Range[])now.Clone();
                    if (b.End is BranchT { Float: false, TestMask: null } br && br.Then != br.Else && tested.TryGetValue(br.A, out int at))
                    {
                        Range other = br.B.IsImm ? Number(br.B.Imm, br.A.Wide, br.Cond is Cond.LtU or Cond.LeU or Cond.GtU or Cond.GeU) : Of(br.B.Reg!, now);
                        Range all = Range.All(br.A.Wide);
                        Range leaves = goes[at].None || other.None ? all : Leaves(br.Cond, other, to == br.Then, br.A.Wide);
                        // (a bound the test gives is where this variable's bounds go when they grow: see Visit)
                        if (!leaves.None && leaves.Lo != all.Lo) marks[at].Add(leaves.Lo);
                        if (!leaves.None && leaves.Hi != all.Hi) marks[at].Add(leaves.Hi);
                        goes[at] = goes[at].And(leaves);
                    }
                    // (a way nothing can take: as if it weren't there)
                    if (goes.Any(r => r.None))
                    {
                        along.Remove((b, to));
                        continue;
                    }
                    along[(b, to)] = goes;
                }
            }

            /// <summary>A number written in an instruction, as its width reads it (a comparison without signs reads it without).</summary>
            static Range Number(long n, bool wide, bool unsigned = false)
            {
                if (wide) return unsigned && n < 0 ? Range.Nothing : new Range(n, n);
                long read = unsigned ? (uint)n : (int)n;
                return new Range(read, read);
            }

            /// <summary>What v can be here.</summary>
            Range Of(VReg v, Range[] now)
            {
                if (!Whole(v)) return Range.Nothing;
                if (tested.TryGetValue(v, out int at)) return now[at];
                if (v.Pinned || unknown.Contains(v) || !matters.Contains(v)) return Range.All(v.Wide);
                // (not made yet, in the order the blocks are gone over: nothing, until the next time round)
                return anywhere.GetValueOrDefault(v, Range.Nothing);
            }

            Range Of(Opnd o, Range[] now, bool wide) => o.IsImm ? Number(o.Imm, wide) : Of(o.Reg!, now);

            /// <summary>
            /// The least a check's limit can be: its number, or what its value always is at least (ARM's
            /// limits step gives a big number to a value once, which its checks read; a length that's
            /// read from memory could be anything, so none of its checks go).
            /// </summary>
            long Limit(CheckI check, Range[] now) =>
                check.LimitValue is not VReg value ? check.Limit
                : Of(value, now) is { None: false, Lo: >= 0 } limit ? limit.Lo : long.MinValue;

            /// <summary>What a test of a variable against b leaves it, on the way it goes when the test holds (or doesn't): the variable is within this there.</summary>
            static Range Leaves(Cond cond, Range b, bool holds, bool wide)
            {
                Range all = Range.All(wide);
                // (without signs: only where the other side can't be negative, and then a test that
                // holds means the variable isn't negative either; one that doesn't hold says
                // nothing, since a negative variable is a big one)
                if (cond is Cond.LtU or Cond.LeU or Cond.GtU or Cond.GeU)
                {
                    if (b.Lo < 0 || b.Hi > all.Hi) return all;
                    return (cond, holds) switch
                    {
                        (Cond.LtU, true) or (Cond.GeU, false) => b.Hi == 0 ? Range.Nothing : new Range(0, b.Hi - 1),
                        (Cond.LeU, true) or (Cond.GtU, false) => new Range(0, b.Hi),
                        _ => all,
                    };
                }
                if (!holds)
                    cond = cond switch
                    {
                        Cond.LtS => Cond.GeS, Cond.LeS => Cond.GtS, Cond.GtS => Cond.LeS, Cond.GeS => Cond.LtS,
                        Cond.Eq => Cond.Ne, _ => Cond.Eq,
                    };
                return cond switch
                {
                    Cond.LtS => b.Hi == all.Lo ? Range.Nothing : new Range(all.Lo, b.Hi - 1),
                    Cond.LeS => new Range(all.Lo, b.Hi),
                    Cond.GtS => b.Lo == all.Hi ? Range.Nothing : new Range(b.Lo + 1, all.Hi),
                    Cond.GeS => new Range(b.Lo, all.Hi),
                    Cond.Eq => b,
                    _ => all,
                };
            }

            /// <summary>Everything an instruction can give its value, from what its operands can be here.</summary>
            Range Gives(Instr i, Range[] now)
            {
                VReg d = RegisterAllocator.Def(i)!;
                bool wide = d.Wide;
                Range all = Range.All(wide);
                Range Fits(Int128 lo, Int128 hi) => lo >= all.Lo && hi <= all.Hi ? new Range((long)lo, (long)hi) : all;
                switch (i)
                {
                    case ConstI c:
                        return Number(c.Value, wide);
                    case CopyI c:
                        if (c.Src.IsImm) return Number(c.Src.Imm, wide);
                        return c.Src.Reg!.Wide == wide && Whole(c.Src.Reg) ? Of(c.Src.Reg, now) : all;
                    case ExtendI e:
                    {
                        Range s = Of(e.Src, now);
                        if (s.None || e.Src.Wide || !wide) return s.None ? s : all;
                        return e.Signed || s.Lo >= 0 ? s : new Range(0, uint.MaxValue);
                    }
                    case NarrowI n:
                    {
                        Range s = Of(n.Src, now);
                        if (s.None) return s;
                        Range kept = n.Kind switch
                        {
                            MemKind.U8 => new Range(0, byte.MaxValue), MemKind.S8 => new Range(sbyte.MinValue, sbyte.MaxValue),
                            MemKind.U16 => new Range(0, ushort.MaxValue), MemKind.S16 => new Range(short.MinValue, short.MaxValue),
                            MemKind.D32 => Range.All(false),
                            _ => all,
                        };
                        // (a value that fits already is itself; one that doesn't is cut to anything the kind holds)
                        return s.Within(kept) ? s : kept.And(all);
                    }
                    case SetCcI:
                        return new Range(0, 1);
                    case LoadI { Kind: var kind }:
                        return Kept(kind, all);
                    case LoadIdxI { Kind: var kind }:
                        return Kept(kind, all);
                    case LeaI l:
                    {
                        Range a = Of(l.A, now);
                        if (a.None || l.A.Wide != wide) return a.None ? a : all;
                        return Fits((Int128)a.Lo * l.Factor + l.Add, (Int128)a.Hi * l.Factor + l.Add);
                    }
                    case UnI { Op: UnOp.Neg } u:
                    {
                        Range a = Of(u.A, now);
                        if (a.None || u.A.Wide != wide) return a.None ? a : all;
                        return Fits(-(Int128)a.Hi, -(Int128)a.Lo);
                    }
                    case BinI b:
                    {
                        if (b.A.Reg is VReg ar && ar.Wide != wide || b.B.Reg is VReg brg && brg.Wide != wide && b.Op is not (BinOp.Shl or BinOp.Shr or BinOp.Sar)) return all;
                        Range x = Of(b.A, now, wide), y = Of(b.B, now, wide);
                        if (x.None || y.None) return Range.Nothing;
                        int bits = wide ? 64 : 32;
                        switch (b.Op)
                        {
                            case BinOp.Add: return Fits((Int128)x.Lo + y.Lo, (Int128)x.Hi + y.Hi);
                            case BinOp.Sub: return Fits((Int128)x.Lo - y.Hi, (Int128)x.Hi - y.Lo);
                            case BinOp.Mul:
                            {
                                Int128[] ends = { (Int128)x.Lo * y.Lo, (Int128)x.Lo * y.Hi, (Int128)x.Hi * y.Lo, (Int128)x.Hi * y.Hi };
                                return Fits(ends.Min(), ends.Max());
                            }
                            case BinOp.And:
                                // (bits of both: no more than either, where that one can't be negative)
                                if (x.Lo >= 0 && y.Lo >= 0) return new Range(0, Math.Min(x.Hi, y.Hi));
                                if (y.Lo >= 0) return new Range(0, y.Hi);
                                if (x.Lo >= 0) return new Range(0, x.Hi);
                                return all;
                            case BinOp.Or or BinOp.Xor:
                            {
                                if (x.Lo < 0 || y.Lo < 0) return all;
                                // (no bit above the highest either has)
                                ulong top = (ulong)Math.Max(x.Hi, y.Hi);
                                int high = 64 - System.Numerics.BitOperations.LeadingZeroCount(top);
                                return high >= bits - 1 ? all : new Range(0, (1L << high) - 1);
                            }
                            case BinOp.Shl when b.B.IsImm:
                            {
                                int by = (int)(b.B.Imm & (bits - 1));
                                return Fits((Int128)x.Lo << by, (Int128)x.Hi << by);
                            }
                            case BinOp.Shr when b.B.IsImm:
                            {
                                int by = (int)(b.B.Imm & (bits - 1));
                                if (x.Lo >= 0) return new Range(x.Lo >> by, x.Hi >> by);
                                // (a negative one is a big one, read without its sign: anything the bits left can hold)
                                return by == 0 ? all : new Range(0, (long)(ulong.MaxValue >> (64 - bits + by)));
                            }
                            case BinOp.Sar when b.B.IsImm:
                            {
                                int by = (int)(b.B.Imm & (bits - 1));
                                return new Range(x.Lo >> by, x.Hi >> by);
                            }
                            case BinOp.DivS when y.Lo > 0:
                                // (toward 0, by 1 or more: no further from 0 than it was, and its least and greatest by the least divisor)
                                return new Range(Math.Min(x.Lo / y.Lo, x.Lo / y.Hi), Math.Max(x.Hi / y.Lo, x.Hi / y.Hi));
                            case BinOp.DivU when y.Lo > 0 && x.Lo >= 0:
                                return new Range(x.Lo / y.Hi, x.Hi / y.Lo);
                            case BinOp.RemS when y.Lo > 0:
                                return x.Lo >= 0 ? new Range(0, Math.Min(x.Hi, y.Hi - 1)) : new Range(-(y.Hi - 1), y.Hi - 1);
                            case BinOp.RemU when y.Lo > 0:
                                return x.Lo >= 0 ? new Range(0, Math.Min(x.Hi, y.Hi - 1)) : new Range(0, y.Hi - 1);
                            default:
                                return all;
                        }
                    }
                    default:
                        return all;
                }
            }

            /// <summary>What a read of memory gives: a byte or two bytes are what they hold, the rest the whole width.</summary>
            static Range Kept(MemKind kind, Range all) => kind switch
            {
                MemKind.U8 => new Range(0, byte.MaxValue), MemKind.S8 => new Range(sbyte.MinValue, sbyte.MaxValue),
                MemKind.U16 => new Range(0, ushort.MaxValue), MemKind.S16 => new Range(short.MinValue, short.MaxValue),
                _ => all,
            };
        }
    }
}
