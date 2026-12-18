namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// Small tidyings of the form before registers are given out. For now one: a value
    /// worked out into a temporary and copied straight into a variable (i is i + 1 is
    /// t = i + 1; i = t) is worked out into the variable, when nothing else reads the
    /// temporary. That's most of a loop's counting.
    /// </summary>
    public static class IrPeephole
    {
        /// <param name="foldOffsets">base + n's n into the load or store that reads it (32-bit code's, and ARM's, whose loads take an offset)</param>
        /// <param name="optimise">IrOptimiser's steps too (not 32-bit code's, which has three registers: a value kept to use again takes one)</param>
        /// <param name="reuseLoads">and its reads of memory used again</param>
        /// <param name="hoistMost">how many values a loop may have worked out before it</param>
        /// <param name="lowBytes">a value narrowed to a byte or two only to be stored as that is stored as it was (x64)</param>
        public static void Run(IrFunction fn, bool x32 = false, bool foldOffsets = false, bool optimise = false, bool reuseLoads = false, int hoistMost = 0, bool lowBytes = false)
        {
            IrOptimiser.Consts(fn);
            IrOptimiser.ConstDivisors(fn);
            ThreadJumps(fn);
            if (optimise) IrOptimiser.Run(fn, reuseLoads, hoistMost, arm: foldOffsets && !x32);
            Lea(fn);
            MaskedNarrows(fn);
            if (optimise && reuseLoads) StoresOnce(fn);
            RemoveDead(fn);
            ZeroWhatsReadFirst(fn);
            Fold(fn);
            TestBits(fn);
            // (after Fold: a mask worked out into a temporary and copied is the mask itself by now)
            if (lowBytes && IrOptions.On("bytes"))
            {
                NarrowStores(fn);
                RemoveDead(fn);
            }
            if (x32 || foldOffsets) FoldOffsets(fn);
        }

        /// <summary>
        /// A class's variable written again later in the block, with only arithmetic between (no
        /// call, lock, check, throw or division that could stop or let anything else run, and no
        /// read of it): the first write goes, as nothing could see it (seed is ...; seed is ...;
        /// seed is ...; is one store, not three). Only in a program with no volatile anywhere, as
        /// IrOptimiser's reads used again; another thread reading it between the writes would be
        /// a race in the program, which locked, atomic or volatile is for.
        /// </summary>
        static void StoresOnce(IrFunction fn)
        {
            foreach (Block b in fn.Blocks)
                for (int k = b.Instrs.Count - 1; k >= 0; k--)
                {
                    if (b.Instrs[k] is not StoreI first || first.Place.StartsWith("rbp") || !SimplePlace(first.Place)) continue;
                    for (int j = k + 1; j < b.Instrs.Count; j++)
                    {
                        Instr i = b.Instrs[j];
                        if (i is StoreI again && again.Place == first.Place && again.Kind == first.Kind)
                        {
                            b.Instrs.RemoveAt(k);
                            break;
                        }
                        bool quiet = i switch
                        {
                            LineMark or ConstI or CopyI or UnI or ExtendI or NarrowI or SetCcI or SelectI or AddrI or LeaI or FConstI or FNegI => true,
                            BinI bin => bin.Op is not (BinOp.DivS or BinOp.DivU or BinOp.RemS or BinOp.RemU),
                            LoadI l => l.Place != first.Place && (l.Place.StartsWith("rbp") || SimplePlace(l.Place)),
                            StoreI other => other.Place != first.Place && (other.Place.StartsWith("rbp") || SimplePlace(other.Place)),
                            _ => false,
                        };
                        if (!quiet) break;
                    }
                }
        }

        /// <summary>A class variable's label as it is (letters, digits, _ and .), not an address worked out.</summary>
        static bool SimplePlace(string place) => place.Length > 0 && place.All(c => char.IsLetterOrDigit(c) || c is '_' or '.');

        /// <summary>
        /// A value narrowed to 8 or 16 bits just after a mask that leaves it there already (x &amp;
        /// 0xFF, then made a u8: ARM's and then uxtb) is copied, not narrowed: the same bits. Only
        /// when nothing between sets the value again.
        /// </summary>
        static void MaskedNarrows(IrFunction fn)
        {
            foreach (Block b in fn.Blocks)
                for (int k = 0; k < b.Instrs.Count; k++)
                {
                    if (b.Instrs[k] is not NarrowI narrow) continue;
                    long most = narrow.Kind switch { MemKind.U8 => 0xFF, MemKind.U16 => 0xFFFF, MemKind.S8 => 0x7F, MemKind.S16 => 0x7FFF, _ => -1 };
                    if (most < 0 || narrow.Dst.Wide != narrow.Src.Wide) continue;
                    for (int j = k - 1; j >= 0; j--)
                    {
                        Instr before = b.Instrs[j];
                        if (RegisterAllocator.Def(before) != narrow.Src) continue;
                        if (before is BinI { Op: BinOp.And, B.IsImm: true } and && and.B.Imm >= 0 && and.B.Imm <= most)
                            b.Instrs[k] = new CopyI { Dst = narrow.Dst, Src = narrow.Src };
                        break;
                    }
                }
        }

        /// <summary>
        /// (x64) A value narrowed to a u8 (or masked with 0xFF) only to be stored as a byte: the
        /// store takes the low byte of what it's given, so it's given the value as it was, and
        /// the narrowing, which nothing else reads, goes (RemoveDead). The same for two bytes.
        /// Only where the narrowing is in the store's block with nothing between that sets the
        /// value again.
        /// </summary>
        static void NarrowStores(IrFunction fn)
        {
            var made = new Dictionary<VReg, int>();
            var read = new Dictionary<VReg, int>();
            foreach (Block b in fn.Blocks)
            {
                foreach (Instr i in b.Instrs)
                {
                    if (RegisterAllocator.Def(i) is VReg d) made[d] = made.GetValueOrDefault(d) + 1;
                    foreach (VReg u in RegisterAllocator.Uses(i)) read[u] = read.GetValueOrDefault(u) + 1;
                }
                foreach (VReg u in RegisterAllocator.Uses(b.End)) read[u] = read.GetValueOrDefault(u) + 1;
            }
            static int Bits(MemKind kind) => kind switch { MemKind.U8 or MemKind.S8 => 8, MemKind.U16 or MemKind.S16 => 16, _ => 0 };
            foreach (Block b in fn.Blocks)
                for (int k = 0; k < b.Instrs.Count; k++)
                {
                    (Opnd Src, MemKind Kind)? store = b.Instrs[k] switch
                    {
                        StoreIdxI sx => (sx.Src, sx.Kind),
                        StoreI st => (st.Src, st.Kind),
                        _ => null,
                    };
                    if (store is not var (src, kind) || Bits(kind) is not (int bits and > 0) || src.Reg is not VReg v) continue;
                    if (v.Pinned || v.Float || v.Vec || made.GetValueOrDefault(v) != 1 || read.GetValueOrDefault(v) != 1) continue;
                    for (int j = k - 1; j >= 0; j--)
                    {
                        Instr before = b.Instrs[j];
                        if (RegisterAllocator.Def(before) is not VReg d) continue;
                        if (d != v)
                        {
                            // (what v was made from, set again since: not the same any more)
                            if (RegisterAllocator.Uses(MadeBy(b, v, j)).Contains(d)) break;
                            continue;
                        }
                        VReg? whole = before switch
                        {
                            NarrowI n when Bits(n.Kind) >= bits => n.Src,
                            BinI { Op: BinOp.And, A.Reg: VReg a, B.IsImm: true } masked when (masked.B.Imm & ((1L << bits) - 1)) == (1L << bits) - 1 => a,
                            _ => null,
                        };
                        if (whole == null || whole.Pinned || whole.Float || whole.Vec) break;
                        b.Instrs[k] = b.Instrs[k] switch
                        {
                            StoreIdxI sx => new StoreIdxI { Base = sx.Base, Index = sx.Index, Scale = sx.Scale, Src = whole, Kind = sx.Kind, IndexSigned = sx.IndexSigned },
                            StoreI st => new StoreI { Place = st.Place, Src = whole, Kind = st.Kind },
                            _ => b.Instrs[k],
                        };
                        break;
                    }
                }
            // the instruction that makes v, at or before j in b (v is made once, in this block: the search above found none later)
            static Instr MadeBy(Block b, VReg v, int from)
            {
                for (int j = from; j >= 0; j--)
                    if (RegisterAllocator.Def(b.Instrs[j]) == v) return b.Instrs[j];
                return new LineMark();
            }
        }

        /// <summary>
        /// base + n read once, as where a load or store with a number for its index is: n goes
        /// into the instruction's offset, and the add and its value go ([self + 36 + 4], not
        /// self + 36 kept somewhere first). In 32-bit code, where three registers hold values, a
        /// value that isn't made isn't one that waits in the frame for want of one.
        /// </summary>
        static void FoldOffsets(IrFunction fn)
        {
            var uses = new Dictionary<VReg, int>();
            foreach (Block b in fn.Blocks)
            {
                foreach (Instr i in b.Instrs)
                    foreach (VReg v in RegisterAllocator.Uses(i)) uses[v] = uses.GetValueOrDefault(v) + 1;
                foreach (VReg v in RegisterAllocator.Uses(b.End)) uses[v] = uses.GetValueOrDefault(v) + 1;
            }
            foreach (Block b in fn.Blocks)
                for (int k = 0; k < b.Instrs.Count; k++)
                {
                    if (b.Instrs[k] is not BinI { Op: BinOp.Add, A.Reg: VReg bas, B.IsImm: true } add || uses.GetValueOrDefault(add.Dst) != 1
                        || add.Dst.Wide != bas.Wide || add.B.Imm < int.MinValue || add.B.Imm > int.MaxValue) continue;
                    // the one that reads it, later in the block, with base not made again before it
                    for (int j = k + 1; j < b.Instrs.Count; j++)
                    {
                        Instr i = b.Instrs[j];
                        Instr? folded = i switch
                        {
                            LoadIdxI { Index.IsImm: true } l when l.Base == add.Dst
                                => new LoadIdxI { Dst = l.Dst, Base = bas, Index = Opnd.Const(l.Index.Imm * l.Scale + add.B.Imm), Scale = 1, Kind = l.Kind },
                            StoreIdxI { Index.IsImm: true } st when st.Base == add.Dst && st.Src.Reg != add.Dst
                                => new StoreIdxI { Base = bas, Index = Opnd.Const(st.Index.Imm * st.Scale + add.B.Imm), Scale = 1, Src = st.Src, Kind = st.Kind },
                            _ => null,
                        };
                        if (folded != null)
                        {
                            long offset = ((Opnd)(folded is LoadIdxI fl ? fl.Index : ((StoreIdxI)folded).Index)).Imm;
                            if (offset >= int.MinValue && offset <= int.MaxValue)
                            {
                                b.Instrs[j] = folded;
                                b.Instrs.RemoveAt(k);
                                k--;
                            }
                            break;
                        }
                        if (RegisterAllocator.Uses(i).Contains(add.Dst) || RegisterAllocator.Def(i) == bas) break;
                    }
                }
        }

        /// <summary>
        /// x * 3, 5 or 9, and with a number added after (n * 3 + 1): one lea, which takes a
        /// cycle where a multiply takes three. The multiply's value has to be read only by the add.
        /// </summary>
        static void Lea(IrFunction fn)
        {
            var reads = new Dictionary<VReg, int>();
            foreach (Block b in fn.Blocks)
            {
                foreach (Instr i in b.Instrs) foreach (VReg v in RegisterAllocator.Uses(i)) reads[v] = reads.GetValueOrDefault(v) + 1;
                foreach (VReg v in RegisterAllocator.Uses(b.End)) reads[v] = reads.GetValueOrDefault(v) + 1;
            }
            foreach (Block b in fn.Blocks)
            {
                for (int k = 0; k < b.Instrs.Count; k++)
                {
                    if (b.Instrs[k] is not BinI { Op: BinOp.Mul, B.IsImm: true, B.Imm: 3 or 5 or 9, A.Reg: VReg a } mul || a.Float) continue;
                    if (k + 1 < b.Instrs.Count && b.Instrs[k + 1] is BinI { Op: BinOp.Add or BinOp.Sub, B.IsImm: true, A.Reg: VReg t } add
                        && t == mul.Dst && reads.GetValueOrDefault(t) == 1 && add.Dst.Wide == mul.Dst.Wide)
                    {
                        long c = add.Op == BinOp.Add ? add.B.Imm : -add.B.Imm;
                        if (c >= int.MinValue && c <= int.MaxValue)
                        {
                            b.Instrs[k] = new LeaI { Dst = add.Dst, A = a, Factor = (int)mul.B.Imm, Add = c };
                            b.Instrs.RemoveAt(k + 1);
                            continue;
                        }
                    }
                    b.Instrs[k] = new LeaI { Dst = mul.Dst, A = a, Factor = (int)mul.B.Imm, Add = 0 };
                }
            }
        }

        /// <summary>
        /// if (n &amp; 1) is 0: the and, whose value nothing else reads, and the comparison with 0
        /// are one test of the bits (test n, 1), when the mask fits an instruction.
        /// </summary>
        static void TestBits(IrFunction fn)
        {
            var reads = new Dictionary<VReg, int>();
            foreach (Block b in fn.Blocks)
            {
                foreach (Instr i in b.Instrs) foreach (VReg v in RegisterAllocator.Uses(i)) reads[v] = reads.GetValueOrDefault(v) + 1;
                foreach (VReg v in RegisterAllocator.Uses(b.End)) reads[v] = reads.GetValueOrDefault(v) + 1;
            }
            foreach (Block b in fn.Blocks)
            {
                if (b.End is not BranchT { Float: false, TestMask: null, B.IsImm: true, B.Imm: 0, Cond: Cond.Eq or Cond.Ne } br || b.Instrs.Count == 0) continue;
                if (b.Instrs[^1] is not BinI { Op: BinOp.And, B.IsImm: true, A.Reg: VReg x } and || and.Dst != br.A) continue;
                if (reads.GetValueOrDefault(and.Dst) != 1 || and.B.Imm < int.MinValue || and.B.Imm > int.MaxValue) continue;
                b.Instrs.RemoveAt(b.Instrs.Count - 1);
                br.A = x;
                br.TestMask = and.B.Imm;
            }
        }

        /// <summary>
        /// A block with nothing in it but a jump is gone: what jumped to it jumps where it does.
        /// (Loops and ifs leave a few, where one block only leads on to the next.)
        /// </summary>
        static void ThreadJumps(IrFunction fn)
        {
            Block Final(Block b)
            {
                var seen = new HashSet<Block>();
                while (b.Instrs.Count == 0 && b.End is JumpT j && seen.Add(b)) b = j.Target;
                return b;
            }
            foreach (Block b in fn.Blocks)
            {
                switch (b.End)
                {
                    case JumpT j: j.Target = Final(j.Target); break;
                    case BranchT br:
                        br.Then = Final(br.Then);
                        br.Else = Final(br.Else);
                        break;
                    case SwitchT sw:
                        for (int k = 0; k < sw.Cases.Count; k++) sw.Cases[k] = (sw.Cases[k].Value, Final(sw.Cases[k].Target));
                        sw.Default = Final(sw.Default);
                        break;
                    case TryT t:
                        // (Caught starts with CaughtI, so it's never passed over: CatchI's address for it stays right)
                        t.Body = Final(t.Body);
                        break;
                }
            }
            // the first block stays: it's where the method starts
            var reached = new HashSet<Block>();
            var work = new Stack<Block>();
            work.Push(fn.Blocks[0]);
            while (work.Count > 0)
            {
                Block b = work.Pop();
                if (!reached.Add(b)) continue;
                foreach (Block n in IrBuilder.Successors(b)) work.Push(n);
            }
            fn.Blocks.RemoveAll(b => !reached.Contains(b));
        }

        /// <summary>
        /// A block that only jumps on to the next one laid out, which nothing else comes to, is
        /// one block with it (x64, after small methods are put in: a call's block, the method's
        /// and what came after the call are three blocks in a row). What's worked out once in a
        /// block is used again within it, and a loop that's one block is what IrStrides takes: a
        /// loop that writes bytes through small methods is one block again.
        /// </summary>
        public static void JoinBlocks(IrFunction fn)
        {
            var into = new Dictionary<Block, int>();
            var caught = new HashSet<Block>();
            foreach (Block b in fn.Blocks)
            {
                foreach (Block to in IrBuilder.Successors(b)) into[to] = into.GetValueOrDefault(to) + 1;
                if (b.End is TryT t) caught.Add(t.Caught);
                foreach (Instr i in b.Instrs)
                    if (i is CatchI c) caught.Add(c.Caught);
            }
            for (int k = 0; k + 1 < fn.Blocks.Count; k++)
            {
                Block b = fn.Blocks[k], next = fn.Blocks[k + 1];
                if (b.End is not JumpT j || j.Target != next || into.GetValueOrDefault(next) != 1 || caught.Contains(next)) continue;
                b.Instrs.AddRange(next.Instrs);
                b.End = next.End;
                fn.Blocks.RemoveAt(k + 1);
                k--;   // (and the one after, if it's the same again)
            }
        }

        /// <summary>
        /// What works out a value nothing reads goes, when working it out does nothing else: not
        /// a division (which stops on 0), a call, a store, a check, or a read through a pointer.
        /// </summary>
        internal static void RemoveDead(IrFunction fn)
        {
            for (bool removed = true; removed;)
            {
                removed = false;
                Liveness live = Liveness.Of(fn);
                foreach (Block b in fn.Blocks)
                {
                    var alive = new HashSet<VReg>(live.Out[b]);
                    foreach (VReg v in RegisterAllocator.Uses(b.End)) alive.Add(v);
                    for (int k = b.Instrs.Count - 1; k >= 0; k--)
                    {
                        Instr i = b.Instrs[k];
                        VReg? def = RegisterAllocator.Def(i);
                        // (a pinned value is read through its address too: what's put in it stays)
                        if (def != null && !alive.Contains(def) && !def.Pinned && Pure(i))
                        {
                            b.Instrs.RemoveAt(k);
                            removed = true;
                            continue;
                        }
                        if (def != null) alive.Remove(def);
                        foreach (VReg v in RegisterAllocator.Uses(i)) alive.Add(v);
                    }
                }
            }
        }

        static bool Pure(Instr i) => i switch
        {
            ConstI or CopyI or UnI or ExtendI or NarrowI or SetCcI or LoadI or AddrI or LeaI or FConstI or FBinI or FNegI or ToFloatI or ToWholeI => true,
            VecI or VecMakeI or VecGetI or VecSetI or VecReduceI or RoundF32I => true,
            TextI { Op: TextOp.Literal or TextOp.OrEmpty or TextOp.Length or TextOp.Equal or TextOp.Order } => true,
            BinI b => b.Op is not (BinOp.DivS or BinOp.DivU or BinOp.RemS or BinOp.RemU),
            _ => false,
        };

        /// <summary>
        /// A variable that could be read before anything sets it starts at 0, as every variable
        /// does: it's live where the method starts, so it's given 0 there (and nothing else is).
        /// </summary>
        static void ZeroWhatsReadFirst(IrFunction fn)
        {
            Liveness live = Liveness.Of(fn);
            Block entry = fn.Blocks[0];
            foreach (VReg v in live.In[entry].OrderBy(v => v.Id))
                entry.Instrs.Insert(0, new ConstI { Dst = v, Value = 0 });
        }

        static void Fold(IrFunction fn)
        {
            var reads = new Dictionary<VReg, int>();
            void Count(VReg v) => reads[v] = reads.GetValueOrDefault(v) + 1;
            foreach (Block b in fn.Blocks)
            {
                foreach (Instr i in b.Instrs) foreach (VReg v in RegisterAllocator.Uses(i)) Count(v);
                foreach (VReg v in RegisterAllocator.Uses(b.End)) Count(v);
            }
            var defined = new Dictionary<VReg, int>();
            foreach (Block b in fn.Blocks)
                foreach (Instr i in b.Instrs)
                    if (RegisterAllocator.Def(i) is VReg d) defined[d] = defined.GetValueOrDefault(d) + 1;

            foreach (Block b in fn.Blocks)
            {
                for (int k = 0; k + 1 < b.Instrs.Count; k++)
                {
                    if (b.Instrs[k + 1] is not CopyI { Src.Reg: VReg temp } copy) continue;
                    if (reads.GetValueOrDefault(temp) != 1 || defined.GetValueOrDefault(temp) != 1 || copy.Dst.Wide != temp.Wide || copy.Dst.Float != temp.Float || copy.Dst.Vec != temp.Vec) continue;
                    Instr? into = Retarget(b.Instrs[k], temp, copy.Dst);
                    if (into == null) continue;
                    b.Instrs[k] = into;
                    b.Instrs.RemoveAt(k + 1);
                }
            }
        }

        /// <summary>i with its destination dst in place of temp, or null when it doesn't write temp.</summary>
        static Instr? Retarget(Instr i, VReg temp, VReg dst) => i switch
        {
            BinI b when b.Dst == temp => new BinI { Op = b.Op, Dst = dst, A = b.A, B = b.B },
            UnI u when u.Dst == temp => new UnI { Op = u.Op, Dst = dst, A = u.A },
            ExtendI e when e.Dst == temp => new ExtendI { Dst = dst, Src = e.Src, Signed = e.Signed },
            NarrowI n when n.Dst == temp => new NarrowI { Dst = dst, Src = n.Src, Kind = n.Kind },
            SetCcI s when s.Dst == temp => new SetCcI { Float = s.Float, Cond = s.Cond, Dst = dst, A = s.A, B = s.B },
            LoadI l when l.Dst == temp => new LoadI { Dst = dst, Place = l.Place, Kind = l.Kind },
            ConstI c when c.Dst == temp => new ConstI { Dst = dst, Value = c.Value },
            FBinI f when f.Dst == temp => new FBinI { Op = f.Op, Dst = dst, A = f.A, B = f.B },
            FNegI f when f.Dst == temp => new FNegI { Dst = dst, A = f.A },
            ToFloatI f when f.Dst == temp => new ToFloatI { Dst = dst, Src = f.Src, Signed = f.Signed },
            ToWholeI f when f.Dst == temp => new ToWholeI { Dst = dst, Src = f.Src },
            FConstI f when f.Dst == temp => new FConstI { Dst = dst, Value = f.Value },
            LeaI l when l.Dst == temp => new LeaI { Dst = dst, A = l.A, Factor = l.Factor, Add = l.Add },
            LoadIdxI l when l.Dst == temp => new LoadIdxI { Dst = dst, Base = l.Base, Index = l.Index, Scale = l.Scale, Kind = l.Kind },
            VecI v when v.Dst == temp => new VecI { Op = v.Op, Dst = dst, A = v.A, B = v.B, C = v.C, Count = v.Count, Lane = v.Lane, To = v.To },
            VecGetI g when g.Dst == temp => new VecGetI { Dst = dst, A = g.A, Index = g.Index, Lane = g.Lane },
            VecReduceI r when r.Dst == temp => new VecReduceI { Op = r.Op, Dst = dst, A = r.A, B = r.B, Lane = r.Lane },
            _ => null,
        };
    }
}
