namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// A loop's test, or a when's dispatch at a loop's top, written again at the end of each
    /// block that jumps to it (PHI_OPT_OFF=tails). Two steps:
    ///
    /// Threading: a jump to a block that does nothing but jump on goes straight to where that
    /// one goes (a when's cases, each jumping to the loop's empty end, which jumps to its top).
    ///
    /// Copying: a block that jumps to a small block ending in a test or a when (and that test or
    /// when is a loop's: it goes back to a block laid out at or before it, or a jump comes back to
    /// it) gets a copy of that block's instructions and its test in place of the jump. Each copy
    /// is then guessed apart from the others: an interpreter's when, each case dispatching the
    /// next instruction itself, and an if inside a loop, each way testing the loop again, don't
    /// share one indirect jump or one test the CPU can't predict. Measured on x86 (Core Ultra 9
    /// 185H, X86OptimisationReport.md): bench/interp 1.86 times faster, collatz about 1.1.
    ///
    /// Only blocks of instructions that call nothing and stop for no error but an index out of
    /// range or a memory fault are copied (a line mark copied with them, so the error still names
    /// its line), at most
    /// MostInstructions of them, a when's only with a few cases, and no more than
    /// MostCopied instructions in all for a method.
    ///
    /// On ARM only a when's dispatch is copied (tests: false): on an M1, interp 1.84 times faster
    /// (0.872 s to 0.474), but a loop's test copied made collatz 1.15 times slower (0.269 to 0.309).
    /// </summary>
    public static class IrTails
    {
        const int MostInstructions = 8;
        const int MostCases = 64;
        const int MostCopied = 160;

        public static void Run(IrFunction fn, bool tests = true)
        {
            if (!IrOptions.On("tails") || fn.Blocks.Count < 2) return;
            Thread(fn);
            int copied = 0;
            for (bool changed = true; changed && copied < MostCopied;)
            {
                changed = false;
                var index = new Dictionary<Block, int>();
                for (int k = 0; k < fn.Blocks.Count; k++) index[fn.Blocks[k]] = k;
                // (the blocks a jump comes back to: a loop's top)
                var tops = new HashSet<Block>();
                for (int k = 0; k < fn.Blocks.Count; k++)
                    foreach (Block next in IrBuilder.Successors(fn.Blocks[k]))
                        if (index[next] <= k) tops.Add(next);
                foreach (Block b in fn.Blocks)
                {
                    if (b.End is not JumpT { Target: var to } || to == b || !Copyable(to)) continue;
                    if (!tests && to.End is not SwitchT) continue;
                    bool loops = tops.Contains(to) || IrBuilder.Successors(to).Any(n => index[n] <= index[to]);
                    if (!loops) continue;
                    int size = to.Instrs.Count(i => i is not LineMark);
                    if (copied + size > MostCopied) continue;
                    foreach (Instr i in to.Instrs) b.Instrs.Add(Copy(i));
                    b.End = Copy(to.End!);
                    copied += size;
                    changed = true;
                }
            }
            RemoveUnreachable(fn);
        }

        /// <summary>Jumps to a block with nothing in it but a jump on (or a line mark) sent where that one goes.</summary>
        static void Thread(IrFunction fn)
        {
            Block Final(Block b)
            {
                var seen = new HashSet<Block>();
                while (b.Instrs.All(i => i is LineMark) && b.End is JumpT { Target: var on } && seen.Add(b)) b = on;
                return b;
            }
            foreach (Block b in fn.Blocks)
            {
                switch (b.End)
                {
                    case JumpT j:
                        j.Target = Final(j.Target);
                        break;
                    case BranchT br:
                        br.Then = Final(br.Then);
                        br.Else = Final(br.Else);
                        break;
                    case SwitchT sw:
                        for (int k = 0; k < sw.Cases.Count; k++) sw.Cases[k] = (sw.Cases[k].Value, Final(sw.Cases[k].Target));
                        sw.Default = Final(sw.Default);
                        break;
                }
            }
        }

        static bool Copyable(Block b)
        {
            if (b.End is SwitchT sw)
            {
                if (sw.Cases.Count > MostCases) return false;
            }
            else if (b.End is not BranchT) return false;
            int n = 0;
            foreach (Instr i in b.Instrs)
            {
                bool plain = i switch
                {
                    LineMark or ConstI or CopyI or UnI or ExtendI or NarrowI or SetCcI or LoadI or LoadIdxI or LeaI or AddrI => true,
                    // (an index check: each copy stops with its own line, the class variables it
                    // holds written back first, as the one it came from)
                    CheckI => true,
                    // (a division can stop the program: not copied)
                    BinI bin => bin.Op is not (BinOp.DivS or BinOp.DivU or BinOp.RemS or BinOp.RemU),
                    _ => false,
                };
                if (!plain) return false;
                if (i is not LineMark) n++;
            }
            return n <= MostInstructions;
        }

        static readonly System.Reflection.MethodInfo MemberwiseCloneMethod =
            typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        // (of the instructions Copyable takes, only an index check has a list: what it writes back)
        static Instr Copy(Instr i)
        {
            if (i is CheckI check)
                return new CheckI { Held = check.Held.Select(h => (StoreI)Copy(h)).ToList(), Index = check.Index, Limit = check.Limit, LimitValue = check.LimitValue, At = check.At };
            return (Instr)MemberwiseCloneMethod.Invoke(i, null)!;
        }

        static Terminator Copy(Terminator t)
        {
            switch (t)
            {
                case BranchT br:
                    return new BranchT { TestMask = br.TestMask, Float = br.Float, Cond = br.Cond, A = br.A, B = br.B, Then = br.Then, Else = br.Else };
                case SwitchT sw:
                {
                    var copy = new SwitchT { Value = sw.Value, Default = sw.Default };
                    copy.Cases.AddRange(sw.Cases);
                    return copy;
                }
                default:
                    throw new InvalidOperationException($"IrTails: {Semantics.PhiType.An(t.GetType().Name)} isn't copied");
            }
        }

        static void RemoveUnreachable(IrFunction fn)
        {
            var seen = new HashSet<Block>();
            var work = new Stack<Block>();
            work.Push(fn.Blocks[0]);
            // (where a throw comes to is reached through its catch, not a jump)
            foreach (Block b in fn.Blocks)
                foreach (Instr i in b.Instrs)
                    if (i is CatchI c) work.Push(c.Caught);
            while (work.Count > 0)
            {
                Block b = work.Pop();
                if (!seen.Add(b)) continue;
                foreach (Block next in IrBuilder.Successors(b)) work.Push(next);
            }
            fn.Blocks.RemoveAll(b => !seen.Contains(b));
        }
    }
}
