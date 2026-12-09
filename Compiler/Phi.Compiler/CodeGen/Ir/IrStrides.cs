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

            // read where: the values kept running are those read by something else than the
            // straight line itself, only in the loop, before the step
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
            var running = made.Keys.Where(v => Kept(v) && Worth(v) && Fits(v)).OrderBy(v => made[v]).Take(MostRunning).ToList();
            if (running.Count == 0) return;

            if (fn.Blocks.Any(b => b.End is TryT t && (t.Body == loop || t.Caught == loop))) return;
            // a block of its own before the loop, that every way in from outside goes through
            Block before = fn.NewBlock();
            fn.Blocks.Remove(before);
            fn.Blocks.Insert(fn.Blocks.IndexOf(loop), before);
            before.End = new JumpT { Target = loop };
            foreach (Block b in fn.Blocks)
            {
                if (b == loop || b == before) continue;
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

            // each running value worked out there as the loop would at its start (the straight
            // line that makes it, copied), and what it goes up by each time round
            var after = new List<Instr>();
            foreach (VReg v in running)
            {
                var line = new SortedSet<int>();
                void Need(VReg r)
                {
                    if (!made.TryGetValue(r, out int at) || !line.Add(at)) return;
                    foreach (VReg u in RegisterAllocator.Uses(loop.Instrs[at])) Need(u);
                }
                Need(v);
                foreach (int k in line) before.Instrs.Add(Copy(loop.Instrs[k]));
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
                after.Add(new BinI { Op = BinOp.Add, Dst = v, A = v, B = by });
            }
            // the loop: each made no more, but added to after the step; then what made them, if
            // nothing else reads it
            var gone = new HashSet<Instr>(running.Select(v => loop.Instrs[made[v]]));
            loop.Instrs.RemoveAll(gone.Contains);
            for (bool more = true; more;)
            {
                more = false;
                var read = new HashSet<VReg>();
                // (not before's reads: its straight line makes what it reads itself)
                foreach (Block b in fn.Blocks.Where(b => b != before))
                {
                    foreach (Instr i in b.Instrs) read.UnionWith(RegisterAllocator.Uses(i));
                    read.UnionWith(RegisterAllocator.Uses(b.End));
                }
                read.UnionWith(after.SelectMany(RegisterAllocator.Uses));
                int removed = loop.Instrs.RemoveAll(i => RegisterAllocator.Def(i) is VReg d && made.ContainsKey(d) && !running.Contains(d) && !read.Contains(d));
                more = removed > 0;
            }
            int stepNow = loop.Instrs.IndexOf(step);
            loop.Instrs.InsertRange(stepNow + 1, after);
            if (loop.Instrs.OfType<LineMark>().FirstOrDefault(m => m.Node != null) is LineMark mark)
                fn.Notes.Add((mark.Node, $"keeps {running.Count} value{(running.Count == 1 ? "" : "s")} running, not worked out each time round"));
        }

        static readonly System.Reflection.MethodInfo MemberwiseCloneMethod =
            typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        static Instr Copy(Instr i) => (Instr)MemberwiseCloneMethod.Invoke(i, null)!;
    }
}
