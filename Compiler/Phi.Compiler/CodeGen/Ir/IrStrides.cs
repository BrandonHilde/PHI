namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// A value a loop works out from its counter in a straight line (k * n + j, with n and j the
    /// same all the way round) kept as a running total: worked out once before the loop, and
    /// then the same amount (n times the counter's step) added each time round, where it was
    /// multiplied and added again (PHI_OPT_OFF=strides). Exact: a whole number's sums and
    /// products wrap at its width, and wrapped, (k + s) * n + j is k * n + j plus s * n, however
    /// big they get. Measured on x86 (Core Ultra 9 185H, X86OptimisationReport.md): bench/matrix
    /// 1.15 times faster, its inner loop's index no longer a multiply and adds.
    ///
    /// For a loop of one block (it goes round to itself; IrTails makes most loops that) with one
    /// counter (i is i + a number, written once, the block's last step before its test but for
    /// numbers the test reads), and a value made from the counter by +, -, * and a shift, with
    /// values the loop doesn't change (and lea): made once in the block before the step, read
    /// only there and nowhere outside the loop, and read by something else than the arithmetic
    /// that makes another. What made it goes too, when nothing else reads that.
    ///
    /// Where such a value is only an element's index (made 64 bits, for loads and stores at one
    /// base) and the loop's test is i &lt; n with n not changed (PHI_OPT_OFF=pointers): a copy of
    /// the loop reaching the element through a pointer stepped each time round, taken when checks
    /// made as the loop starts show the index can't wrap on the way (Guard); else the loop as it
    /// was. bench/matrix 1.43 times faster than with neither (0.0722 s to 0.0504).
    ///
    /// Values that are one of these plus a number (pos + 1 to pos + 11, beside pos) aren't kept
    /// running beside it (one add from it either way, and a register each all the way round),
    /// and their elements are at its pointer, that number further ([p + 1] to [p + 11]): a
    /// message's twelve bytes written at one pointer, stepped by 12. The checks as the loop
    /// starts leave room for the furthest of them, which wraps as an index of its own would.
    /// The pointers' way has values of its own for what one time round makes and reads, so the
    /// two ways of the loop don't share registers. bench/relay's pack: 0.25 s to 0.063.
    /// </summary>
    public static class IrStrides
    {
        const int MostRunning = 4;

        public static void Run(IrFunction fn)
        {
            if (!IrOptions.On("strides")) return;
            foreach (Block loop in fn.Blocks.ToList())
                TryLoop(fn, loop);
        }

        /// <summary>How much a value changes when the counter goes up by one: a number, or a value the loop doesn't change times a number.</summary>
        readonly record struct Rate(VReg? By, long Times)
        {
            public bool Zero => Times == 0;
        }

        static void TryLoop(IrFunction fn, Block loop)
        {
            if (loop.End is not BranchT { Float: false, TestMask: null } test || test.Then != loop && test.Else != loop) return;
            // what the loop writes, and where
            var defs = new Dictionary<VReg, List<int>>();
            for (int k = 0; k < loop.Instrs.Count; k++)
                if (RegisterAllocator.Def(loop.Instrs[k]) is VReg d)
                {
                    if (!defs.TryGetValue(d, out var at)) defs[d] = at = new List<int>();
                    at.Add(k);
                }
            if (loop.Instrs.Any(i => i is not (LineMark or ConstI or CopyI or BinI or UnI or ExtendI or NarrowI or SetCcI or LoadI or LoadIdxI or StoreI or StoreIdxI or LeaI or AddrI or CheckI or FConstI or FBinI or FNegI or ToFloatI or VecI or VecMakeI or VecGetI or VecSetI))) return;

            // the counter: written once, i is i + s, the last thing before the test (but for a
            // number the test reads, which may be made after it)
            int stepAt = loop.Instrs.FindLastIndex(i => i is not (LineMark or ConstI));
            if (stepAt < 0 || loop.Instrs[stepAt] is not BinI { Op: BinOp.Add, A.Reg: VReg counter, B.IsImm: true } step
                || step.Dst != counter || counter.Float || counter.Vec || counter.Pinned || defs[counter].Count != 1) return;
            long s = step.B.Imm;
            if (s == 0) return;
            bool Invariant(Opnd o) => o.IsImm || !defs.ContainsKey(o.Reg!) && !o.Reg!.Pinned;

            // where each value is read
            var readers = new Dictionary<VReg, List<(Block, int)>>();
            foreach (Block b in fn.Blocks)
            {
                for (int k = 0; k < b.Instrs.Count; k++)
                    foreach (VReg v in RegisterAllocator.Uses(b.Instrs[k]))
                    {
                        if (!readers.TryGetValue(v, out var at)) readers[v] = at = new List<(Block, int)>();
                        at.Add((b, k));
                    }
                foreach (VReg v in RegisterAllocator.Uses(b.End))
                {
                    if (!readers.TryGetValue(v, out var at)) readers[v] = at = new List<(Block, int)>();
                    at.Add((b, int.MaxValue));
                }
            }
            // each value made once before the step, from the counter in a straight line: its rate
            var rate = new Dictionary<VReg, Rate> { [counter] = new Rate(null, 1) };
            Rate? Of(Opnd o)
            {
                if (o.Reg is VReg r && rate.TryGetValue(r, out Rate known)) return known;
                return Invariant(o) ? new Rate(null, 0) : null;
            }
            static Rate? Sum(Rate a, Rate b, int sign)
            {
                if (a.Zero) return sign > 0 ? b : b with { Times = -b.Times };
                if (b.Zero) return a;
                if (a.By != b.By) return null;
                long t = a.Times + sign * b.Times;
                return new Rate(t == 0 ? null : a.By, t);
            }
            var made = new Dictionary<VReg, int>();
            for (int k = 0; k < stepAt; k++)
            {
                Instr i = loop.Instrs[k];
                if (RegisterAllocator.Def(i) is not VReg d || d == counter || defs[d].Count != 1 || d.Float || d.Vec || d.Pinned || d.Wide != counter.Wide) continue;
                // (one the loop reads before it makes it is last time round's there, and the first time what
                // it had before: working it out ahead of the loop would lose that)
                if (readers.TryGetValue(d, out var early) && early.Any(r => r.Item1 == loop && r.Item2 <= k)) continue;
                Rate? r = i switch
                {
                    BinI { Op: BinOp.Add } add when Of(add.A) is Rate a && Of(add.B) is Rate b => Sum(a, b, 1),
                    BinI { Op: BinOp.Sub } sub when Of(sub.A) is Rate a && Of(sub.B) is Rate b => Sum(a, b, -1),
                    BinI { Op: BinOp.Mul } mul when Of(mul.A) is Rate a && Of(mul.B) is Rate b => Times(a, b, mul.A, mul.B),
                    BinI { Op: BinOp.Shl, B.IsImm: true } shl when Of(shl.A) is Rate a && shl.B.Imm is >= 0 and < 20
                        => a with { Times = a.Times << (int)shl.B.Imm },
                    LeaI lea when Of(lea.A) is Rate a => a with { Times = a.Times * lea.Factor },
                    CopyI { Src: var src } when Of(src) is Rate a => a,
                    _ => null,
                };
                if (r is Rate got && !got.Zero && Math.Abs(got.Times) < 1 << 20)
                {
                    rate[d] = got;
                    made[d] = k;
                }
            }
            static Rate? Times(Rate a, Rate b, Opnd x, Opnd y)
            {
                if (!a.Zero && !b.Zero) return null;
                // (the counter's side times a number, or times a value the loop doesn't change)
                (Rate side, Opnd other) = a.Zero ? (b, x) : (a, y);
                if (other.IsImm) return other.Imm is > -(1 << 20) and < 1 << 20 ? side with { Times = side.Times * other.Imm } : null;
                return side.By == null ? new Rate(other.Reg, side.Times) : null;
            }

            // a value that's another of these plus a number: which one (the first of its line), and
            // how much more; itself and 0 when it isn't
            var based = new Dictionary<VReg, (VReg Root, long Plus)>();
            foreach (var (d, k) in made.OrderBy(m => m.Value))
            {
                (VReg From, long Plus)? from = loop.Instrs[k] switch
                {
                    BinI { Op: BinOp.Add, A.Reg: VReg x, B.IsImm: true } add => (x, add.B.Imm),
                    BinI { Op: BinOp.Add, A.IsImm: true, B.Reg: VReg y } add => (y, add.A.Imm),
                    BinI { Op: BinOp.Sub, A.Reg: VReg x, B.IsImm: true } sub => (x, -sub.B.Imm),
                    CopyI { Src.Reg: VReg c } => (c, 0),
                    _ => null,
                };
                // (the other made before it in the block: this time round's)
                based[d] = from is var (other, plus) && Math.Abs(plus) <= MostApart && based.TryGetValue(other, out var of)
                    ? (of.Root, of.Plus + plus) : (d, 0);
            }

            // (the values kept running are those read by something else than the straight line itself,
            // only in the loop, before the step)
            bool Kept(VReg v) => made.ContainsKey(v) && readers.TryGetValue(v, out var at)
                && at.All(r => r.Item1 == loop && r.Item2 > made[v] && r.Item2 < stepAt)
                && at.Any(r => RegisterAllocator.Def(loop.Instrs[r.Item2]) is not VReg d || !made.ContainsKey(d));
            // (worth it only for a value that took more than one step to make, or a multiply)
            bool Worth(VReg v) => loop.Instrs[made[v]] is BinI { Op: BinOp.Mul } || loop.Instrs[made[v]] switch
            {
                BinI bin => new[] { bin.A, bin.B }.Any(o => o.Reg is VReg r && r != counter && made.ContainsKey(r)),
                LeaI lea => lea.A != counter && made.ContainsKey(lea.A),
                _ => false,
            };
            // (what's added each time round a number an instruction holds: below 2^31 either way)
            bool Fits(VReg v) => Math.Abs((double)rate[v].Times * s) < int.MaxValue;
            // (not one that's another running one plus a number: pos + 1 is one add from pos either
            // way, and kept running it holds a register all the way round)
            var worth = made.Keys.Where(v => Kept(v) && Worth(v) && Fits(v)).ToHashSet();
            var running = worth.Where(v => based[v].Root == v || !worth.Contains(based[v].Root)).OrderBy(v => made[v]).Take(MostRunning).ToList();
            var pointers = Pointers(fn, loop, test, counter, s, stepAt, defs, made, rate, based, Kept, Invariant, readers);
            if (running.Count == 0 && pointers.Count == 0) return;

            if (fn.Blocks.Any(b => b.End is TryT t && (t.Body == loop || t.Caught == loop))) return;
            // what's read outside the loop (before anything is added): what made a value read
            // there stays
            var readOutside = new HashSet<VReg>();
            foreach (Block b in fn.Blocks.Where(b => b != loop))
            {
                foreach (Instr i in b.Instrs) readOutside.UnionWith(RegisterAllocator.Uses(i));
                readOutside.UnionWith(RegisterAllocator.Uses(b.End));
            }
            // a copy of the loop as it is, for the pointers' way (its instructions where the loop's are)
            Block? fast = null;
            if (pointers.Count > 0)
            {
                fast = fn.NewBlock();
                foreach (Instr i in loop.Instrs) fast.Instrs.Add(Clone(i));
                fast.End = new BranchT { Float = false, Cond = test.Cond, A = test.A, B = test.B, Then = test.Then == loop ? fast : test.Then, Else = test.Else == loop ? fast : test.Else };
            }

            // a block of its own before the loop, that every way in from outside goes through
            Block before = fn.NewBlock();
            foreach (Block b in fn.Blocks)
            {
                if (b == loop || b == before || b == fast) continue;
                switch (b.End)
                {
                    case JumpT j when j.Target == loop: j.Target = before; break;
                    case BranchT br:
                        if (br.Then == loop) br.Then = before;
                        if (br.Else == loop) br.Else = before;
                        break;
                    case SwitchT sw:
                        for (int k = 0; k < sw.Cases.Count; k++) if (sw.Cases[k].Target == loop) sw.Cases[k] = (sw.Cases[k].Value, before);
                        if (sw.Default == loop) sw.Default = before;
                        break;
                }
            }

            // each value worked out there as the loop would at its start (the straight line that
            // makes it, copied), and what a running one goes up by each time round
            var line = new SortedSet<int>();
            void Need(VReg r)
            {
                if (!made.TryGetValue(r, out int at) || !line.Add(at)) return;
                foreach (VReg u in RegisterAllocator.Uses(loop.Instrs[at])) Need(u);
            }
            foreach (VReg v in running) Need(v);
            foreach (Pointer pt in pointers) Need(pt.Value);
            foreach (int k in line) before.Instrs.Add(Copy(loop.Instrs[k]));
            if (fast != null)
            {
                // the pointers' way has values of its own for what a time round makes and only
                // that time round reads (a byte shifted out to be stored): the allocator gives a
                // value one stretch of the layout, and one made in both ways of the loop would
                // have a stretch from the first to the second, through everything between. Not a
                // value worked out before the loop too, one the next time round or anything
                // outside reads, or one made anywhere else.
                var elsewhere = new HashSet<VReg>();
                foreach (Block b in fn.Blocks.Where(b => b != loop && b != fast))
                    foreach (Instr i in b.Instrs)
                        if (RegisterAllocator.Def(i) is VReg d) elsewhere.Add(d);
                var ahead0 = line.Select(k => RegisterAllocator.Def(loop.Instrs[k])!).ToHashSet();
                var own = new Dictionary<VReg, VReg>();
                foreach (var (d, at) in defs)
                {
                    if (d == counter || d.Pinned || readOutside.Contains(d) || elsewhere.Contains(d) || ahead0.Contains(d)) continue;
                    int first = at.Min();
                    if (readers.TryGetValue(d, out var reads) && reads.Any(r => r.Item1 == loop && r.Item2 <= first)) continue;
                    own[d] = d.Vec ? fn.NewVec(d.Name) : d.Float ? fn.NewFloat(d.Name) : fn.NewValue(d.Wide, d.Name);
                }
                foreach (Instr i in fast.Instrs) Renamed(i, own);
                Renamed(fast.End!, own);
            }
            var after = new List<(VReg Value, Instr Add)>();
            foreach (VReg v in running)
            {
                Rate r = rate[v];
                Opnd by;
                long times = r.Times * s;
                if (r.By == null) by = Opnd.Const(times);
                else if (times == 1) by = r.By;
                else
                {
                    VReg each = fn.NewValue(v.Wide, $"{v.Name}step");
                    before.Instrs.Add(new BinI { Op = BinOp.Mul, Dst = each, A = r.By, B = Opnd.Const(times) });
                    by = each;
                }
                after.Add((v, new BinI { Op = BinOp.Add, Dst = v, A = v, B = by }));
            }

            // (the pointers' way is rewritten from the loop as it was, so this comes after it)

            var ahead = new List<Block> { before };
            Block? enter = null;
            if (fast != null)
            {
                // the checks, made once as the loop starts: past them, the pointers' way
                ahead.AddRange(Guard(fn, before, loop, fast, test, counter, s, pointers, rate, out List<Opnd> steps, out List<VReg> starts, out enter));
                // there each element is read or written at its pointer, which goes up after the
                // step; a value only the pointer needed is made no more
                var replace = new Dictionary<int, Instr>();
                var drop = new List<int>(running.Select(v => made[v]));
                var fastAfter = new List<(VReg? Value, Instr Add)>();
                for (int n = 0; n < pointers.Count; n++)
                {
                    Pointer pt = pointers[n];
                    foreach (var (at, plus) in pt.Mems)
                        replace[at] = fast.Instrs[at] switch
                        {
                            LoadIdxI l => new LoadIdxI { Dst = l.Dst, Base = starts[n], Index = Opnd.Const(plus), Scale = l.Scale, Kind = l.Kind },
                            StoreIdxI st => new StoreIdxI { Base = starts[n], Index = Opnd.Const(plus), Scale = st.Scale, Src = st.Src, Kind = st.Kind },
                            _ => throw new InvalidOperationException("IrStrides: a pointer's element is a load or a store"),
                        };
                    drop.AddRange(pt.Exts);
                    fastAfter.Add((null, new BinI { Op = BinOp.Add, Dst = starts[n], A = starts[n], B = steps[n] }));
                }
                // (a running value the pointers' way still reads keeps its step: Rewrite leaves out the others')
                Rewrite(fast, fast.Instrs[stepAt], drop, replace, after.Select(a => ((VReg?)a.Value, Clone(a.Add))).Concat(fastAfter).ToList());
            }
            else before.End = new JumpT { Target = loop };
            // the loop as it was, the running values made no more but added to after the step
            Rewrite(loop, step, running.Select(v => made[v]), new Dictionary<int, Instr>(), after.Select(a => ((VReg?)a.Value, a.Add)).ToList());
            // laid out: before and its checks, the loop as it was, then the pointers' way (the
            // allocator gives a value one stretch of the layout: this way the loop as it was, whose
            // running values the pointers' way doesn't read, has them only before it)
            foreach (Block b in ahead) fn.Blocks.Remove(b);
            fn.Blocks.InsertRange(fn.Blocks.IndexOf(loop), ahead);
            if (fast != null)
            {
                fn.Blocks.Remove(fast);
                fn.Blocks.Remove(enter!);
                fn.Blocks.InsertRange(fn.Blocks.IndexOf(loop) + 1, new[] { enter!, fast });
            }

            // (at the loop's own line: its test is marked with the while, the last mark in the block)
            if (loop.Instrs.OfType<LineMark>().LastOrDefault(m => m.Node != null) is LineMark mark)
                fn.Notes.Add((mark.Node, $"keeps {running.Count} value{(running.Count == 1 ? "" : "s")} running, not worked out each time round"
                    + (pointers.Count > 0 ? $", and steps {pointers.Count} pointer{(pointers.Count == 1 ? "" : "s")} where the index can't wrap" : "")));

            // what made a value goes too, where nothing else reads it (in this block, or outside the
            // loop): its instruction, a running value's add after the step (Value: the value it
            // adds to; null for a pointer's, which is read where it's stepped from), and an
            // array's address made in the loop that only elements now at a pointer read
            void Rewrite(Block b, Instr stepInstr, IEnumerable<int> dropAt, Dictionary<int, Instr> replaceAt, List<(VReg? Value, Instr Add)> afterStep)
            {
                var dropped = new HashSet<int>(dropAt);
                var kept = new List<(int At, Instr I)>();
                for (int k = 0; k < b.Instrs.Count; k++)
                {
                    if (dropped.Contains(k)) continue;
                    kept.Add((k, replaceAt.TryGetValue(k, out Instr? with) ? with : b.Instrs[k]));
                }
                for (bool more = true; more;)
                {
                    var read = new HashSet<VReg>(readOutside);
                    foreach (var (_, i) in kept) read.UnionWith(RegisterAllocator.Uses(i));
                    read.UnionWith(RegisterAllocator.Uses(b.End));
                    // (a running value's add reads the value itself, which is no reason to keep it; what it adds, it reads)
                    foreach (var (value, add) in afterStep)
                        read.UnionWith(RegisterAllocator.Uses(add).Where(u => u != value));
                    int removed = kept.RemoveAll(x => RegisterAllocator.Def(x.I) is VReg d && d != counter && !read.Contains(d)
                        && (made.Values.Contains(x.At) || x.I is AddrI && !d.Pinned && (!defs.TryGetValue(d, out var where) || where.Count == 1)));
                    removed += afterStep.RemoveAll(a => a.Value != null && !read.Contains(a.Value));
                    more = removed > 0;
                }
                b.Instrs.Clear();
                foreach (var (_, i) in kept)
                {
                    b.Instrs.Add(i);
                    if (i == stepInstr) b.Instrs.AddRange(afterStep.Select(a => a.Add));
                }
            }
        }
        /// <summary>
        /// A value read through a 32-bit index made 64 bits (Ext), and that only as the index of
        /// loads and stores at one Base with one Scale: an element's address that can be a pointer
        /// stepped each time round. With it, the values that are it plus a number (pos + 1 to
        /// pos + 11 beside pos) whose indexes are read the same way at the same base: their
        /// elements are at the same pointer, that number further (Mems: each load or store, and
        /// how many elements from the pointer; Exts: each one's index made 64 bits, which goes;
        /// Least and Most: the furthest below and above, 0 when there's none). BaseLabel: the base
        /// is an array's address made in the loop itself (the same every time round), by name.
        /// </summary>
        sealed record Pointer(VReg Value, ExtendI Ext, VReg Base, string? BaseLabel, int Scale, List<(int At, long Plus)> Mems, List<int> Exts, long Least, long Most);

        // (a step of a pointer's index below 2^29 either way, so that how far it can go fits in 64 bits with room)
        const long MostStep = 1 << 29;

        /// <summary>How far from one another two values on one pointer may be (and from the value they're both made from).</summary>
        const long MostApart = 1 << 16;

        /// <summary>The values whose elements can be reached through a pointer, when the loop's test says how far its counter goes (i &lt; n, n not changed, i going up).</summary>
        static List<Pointer> Pointers(IrFunction fn, Block loop, BranchT test, VReg counter, long s, int stepAt,
            Dictionary<VReg, List<int>> defs, Dictionary<VReg, int> made, Dictionary<VReg, Rate> rate, Dictionary<VReg, (VReg Root, long Plus)> based,
            Func<VReg, bool> kept, Func<Opnd, bool> invariant, Dictionary<VReg, List<(Block, int)>> readers)
        {
            var found = new List<Pointer>();
            if (!IrOptions.On("pointers") || counter.Wide || s <= 0 || test.A != counter || test.Then != loop || test.Cond is not (Cond.LtS or Cond.LtU)) return found;
            if (test.B.Reg is VReg limit && (limit.Wide || !invariant(test.B))) return found;
            if (test.B.IsImm && Limit(test.Cond, test.B.Imm) + s > Most(test.Cond)) return found;
            // an array's address made in the loop, once, is the same every time round: its name
            string? Named(VReg b) => defs.TryGetValue(b, out var at) && at.Count == 1 && !b.Pinned && loop.Instrs[at[0]] is AddrI a ? a.Label : null;
            foreach (VReg v in made.Keys.OrderBy(v => made[v]))
            {
                if (v.Wide || !kept(v)) continue;
                Rate r = rate[v];
                long times = r.Times * s;
                if (Math.Abs((double)times) > MostStep) continue;
                var reads = readers[v];
                int extAt = reads.Select(x => x.Item2).FirstOrDefault(k => loop.Instrs[k] is ExtendI { } e && e.Src == v, -1);
                if (extAt < 0) continue;
                var ext = (ExtendI)loop.Instrs[extAt];
                if (defs[ext.Dst].Count != 1 || !readers.TryGetValue(ext.Dst, out var uses)) continue;
                VReg? at = null;
                int scale = 0;
                bool fits = true;
                var mems = new List<int>();
                foreach (var (b, k) in uses)
                {
                    if (b != loop || k >= stepAt) { fits = false; break; }
                    (VReg Base, Opnd Index, int Scale, bool? Signed, bool SrcIs)? mem = loop.Instrs[k] switch
                    {
                        LoadIdxI l => (l.Base, l.Index, l.Scale, l.IndexSigned, false),
                        StoreIdxI st => (st.Base, st.Index, st.Scale, st.IndexSigned, st.Src.Reg == ext.Dst),
                        _ => null,
                    };
                    if (mem is not var (memBase, index, memScale, signed, srcIs) || index.Reg != ext.Dst || signed != null || srcIs
                        || !invariant(memBase) && Named(memBase) == null || at != null && (memBase != at || memScale != scale)) { fits = false; break; }
                    at = memBase;
                    scale = memScale;
                    mems.Add(k);
                }
                if (!fits || at == null || !at.Wide) continue;
                if (r.By == null && Math.Abs((double)times * scale) >= int.MaxValue) continue;
                // one more on a pointer there already: made from the same value, at the same base
                var (root, plus) = based[v];
                string? label = Named(at);
                int with = found.FindIndex(p => based[p.Value].Root == root && p.Scale == scale && p.Ext.Signed == ext.Signed
                                                && (p.Base == at || label != null && p.BaseLabel == label));
                if (with >= 0)
                {
                    Pointer first = found[with];
                    long apart = plus - based[first.Value].Plus;
                    if (Math.Abs(apart) > MostApart) continue;
                    first.Mems.AddRange(mems.Select(m => (m, apart)));
                    first.Exts.Add(extAt);
                    found[with] = first with { Least = Math.Min(first.Least, apart), Most = Math.Max(first.Most, apart) };
                    continue;
                }
                if (found.Count == MostRunning) continue;
                found.Add(new Pointer(v, ext, at, label, scale, mems.Select(m => (m, 0L)).ToList(), new List<int> { extAt }, 0, 0));
            }
            return found;
        }

        /// <summary>The counter's limit as a 64-bit number: as an int, or as a u32.</summary>
        static long Limit(Cond c, long imm) => c == Cond.LtS ? (int)imm : (uint)imm;

        /// <summary>The greatest the counter can be: an int's, or a u32's.</summary>
        static long Most(Cond c) => c == Cond.LtS ? int.MaxValue : uint.MaxValue;

        /// <summary>
        /// The checks, after before's straight lines (each value as it is when the loop starts):
        /// the counter can't wrap going up to its limit (the limit plus the step is still a
        /// number of its kind), each pointer's step is below 2^29 either way, and its index, made
        /// 64 bits, is still one of its kind (an int, or a u32) as far as the counter can go:
        /// then the index made 64 bits is the one it started at plus the step times how many
        /// times round, which a pointer stepped each time is. Any one failing: the loop as it
        /// was. Gives the blocks it made, and each pointer's start and step.
        /// </summary>
        static List<Block> Guard(IrFunction fn, Block before, Block loop, Block fast, BranchT test, VReg counter, long s,
            List<Pointer> pointers, Dictionary<VReg, Rate> rate, out List<Opnd> steps, out List<VReg> starts, out Block entered)
        {
            bool signed = test.Cond == Cond.LtS;
            var blocks = new List<Block>();
            Block enter = fn.NewBlock();
            enter.End = new JumpT { Target = fast };
            var checks = new List<(Cond Cond, VReg A, Opnd B)>();
            VReg Wide(VReg v, bool withSign)
            {
                VReg w = fn.NewValue(true);
                before.Instrs.Add(new ExtendI { Dst = w, Src = v, Signed = withSign });
                return w;
            }
            VReg Op(BinOp op, Opnd a, Opnd b)
            {
                VReg w = fn.NewValue(true);
                before.Instrs.Add(new BinI { Op = op, Dst = w, A = a, B = b });
                return w;
            }
            VReg Number(long n)
            {
                VReg w = fn.NewValue(true);
                before.Instrs.Add(new ConstI { Dst = w, Value = n });
                return w;
            }
            // (a compare takes a number of 32 bits, made 64 with its sign: a bigger one in a register)
            Opnd Bound(long n) => n is >= int.MinValue and <= int.MaxValue ? Opnd.Const(n) : Number(n);
            // how many times round it can go at most: the limit less where the counter starts
            VReg first = Wide(counter, signed);
            VReg limit = test.B.Reg is VReg l ? Wide(l, signed) : Number(Limit(test.Cond, test.B.Imm));
            if (test.B.Reg != null) checks.Add((Cond.LeS, limit, Bound(Most(test.Cond) - s)));
            VReg rounds = Op(BinOp.Sub, limit, first);
            steps = new List<Opnd>();
            starts = new List<VReg>();
            foreach (Pointer pt in pointers)
            {
                Rate r = rate[pt.Value];
                long times = r.Times * s;
                Opnd step;
                if (r.By == null) step = Opnd.Const(times);
                else
                {
                    VReg each = Op(BinOp.Mul, Wide(r.By, true), Opnd.Const(times));
                    checks.Add((Cond.GeS, each, Opnd.Const(-MostStep)));
                    checks.Add((Cond.LeS, each, Opnd.Const(MostStep)));
                    step = each;
                }
                VReg start = Wide(pt.Value, pt.Ext.Signed);
                VReg end = Op(BinOp.Add, start, Op(BinOp.Mul, step, rounds));
                // (with the furthest of the values on this pointer below and above: each of them
                // is this one plus a number, and wraps as an index of its own would, so each has
                // to stay one of its kind too, at the start and as far as the counter can go)
                long least = (pt.Ext.Signed ? int.MinValue : 0) - pt.Least, most = (pt.Ext.Signed ? int.MaxValue : uint.MaxValue) - pt.Most;
                checks.Add((Cond.GeS, end, Bound(least)));
                checks.Add((Cond.LeS, end, Bound(most)));
                if (pt.Least < 0) checks.Add((Cond.GeS, start, Bound(least)));
                if (pt.Most > 0) checks.Add((Cond.LeS, start, Bound(most)));
                // the pointer, and how far it goes each time round: made in a block of their own
                // just before the pointers' way (so the allocator has them only from there)
                VReg pointer = fn.NewAddress($"{pt.Value.Name}at");
                VReg offset = fn.NewValue(true);
                VReg from = pt.Base;
                if (pt.BaseLabel != null)
                {
                    // (the loop's own instruction makes it each time round: here, once, for the pointer)
                    from = fn.NewAddress();
                    enter.Instrs.Add(new AddrI { Dst = from, Label = pt.BaseLabel });
                }
                enter.Instrs.Add(new BinI { Op = BinOp.Mul, Dst = offset, A = start, B = Opnd.Const(pt.Scale) });
                enter.Instrs.Add(new BinI { Op = BinOp.Add, Dst = pointer, A = from, B = offset });
                starts.Add(pointer);
                if (step.IsImm) steps.Add(Opnd.Const(step.Imm * pt.Scale));
                else
                {
                    VReg each = fn.NewValue(true);
                    enter.Instrs.Add(new BinI { Op = BinOp.Mul, Dst = each, A = step, B = Opnd.Const(pt.Scale) });
                    steps.Add(each);
                }
            }
            // each check a block's test: passing, the next; failing, the loop as it was
            Block at = before;
            for (int k = 0; k < checks.Count; k++)
            {
                Block next = k == checks.Count - 1 ? enter : fn.NewBlock();
                at.End = new BranchT { Cond = checks[k].Cond, A = checks[k].A, B = checks[k].B, Then = next, Else = loop };
                if (next != enter) blocks.Add(next);
                at = next;
            }
            entered = enter;
            return blocks;
        }

        /// <summary>
        /// A copy of an instruction, with lists of its own (what it holds to write back, its
        /// operands), as IrUnroll's.
        /// </summary>
        static Instr Clone(Instr i)
        {
            var copy = (Instr)MemberwiseCloneMethod.Invoke(i, null)!;
            for (Type? t = copy.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (System.Reflection.FieldInfo f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    switch (f.GetValue(copy))
                    {
                        case List<StoreI> held: f.SetValue(copy, held.Select(h => (StoreI)Clone(h)).ToList()); break;
                        case List<Opnd> operands: f.SetValue(copy, new List<Opnd>(operands)); break;
                        case List<VReg> values: f.SetValue(copy, new List<VReg>(values)); break;
                        case List<byte> bytes: f.SetValue(copy, new List<byte>(bytes)); break;
                        case System.Collections.IList other when other.GetType().IsGenericType:
                            throw new InvalidOperationException($"IrStrides: {copy.GetType().Name} has a list of {other.GetType().GetGenericArguments()[0].Name}, which a copy doesn't know how to have of its own");
                    }
            return copy;
        }

        static readonly System.Reflection.MethodInfo MemberwiseCloneMethod =
            typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        static Instr Copy(Instr i) => (Instr)MemberwiseCloneMethod.Invoke(i, null)!;

        /// <summary>Each value an instruction (or a block's end) names that has another in own, replaced by it: what it makes, what it reads, its lists, and what it holds to write back.</summary>
        static void Renamed(object node, Dictionary<VReg, VReg> own)
        {
            if (own.Count == 0) return;
            foreach (System.Reflection.PropertyInfo p in node.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                switch (p.GetValue(node))
                {
                    case VReg v when p.CanWrite:
                        if (own.TryGetValue(v, out VReg? mine)) p.SetValue(node, mine);
                        break;
                    case Opnd o when p.CanWrite:
                        if (o.Reg != null && own.TryGetValue(o.Reg, out VReg? other)) p.SetValue(node, Opnd.Of(other));
                        break;
                    case List<Opnd> operands:
                        for (int k = 0; k < operands.Count; k++)
                            if (operands[k].Reg is VReg r && own.TryGetValue(r, out VReg? its)) operands[k] = Opnd.Of(its);
                        break;
                    case List<VReg> values:
                        for (int k = 0; k < values.Count; k++)
                            if (own.TryGetValue(values[k], out VReg? its)) values[k] = its;
                        break;
                    case List<StoreI> held:
                        foreach (StoreI h in held) Renamed(h, own);
                        break;
                }
            }
        }
    }
}
