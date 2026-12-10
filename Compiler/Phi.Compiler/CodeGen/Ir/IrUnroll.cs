namespace Phi.Compiler.CodeGen.Ir
{
    /// <summary>
    /// (ARM) A short inner loop done four times a time round (the optimisation plan's step 3):
    /// while i &lt; n, a body of one block of a few instructions, then i is i + c, and the test
    /// again. Every way into the body goes first to a test of its own, made in 64 bits so nothing
    /// wraps: when i + 3c &lt; n, there are four more times round for certain, and a block of the
    /// body and its step four times over runs, then the loop's own test; when not, the body as it
    /// was, once. Each time round is the same instructions in the same order as before, with the
    /// same checks: an index out of range stops where it did, with what came before it done. Only
    /// a body that calls nothing, locks nothing and can't throw or stop any way but its index
    /// checks, and sets neither i nor n; n a number or a value. (PHI_OPT_OFF=unroll leaves loops
    /// as they are.)
    /// </summary>
    public static class IrUnroll
    {
        const int Times = 4;
        const int MostInstructions = 12;

        public static void Run(IrFunction fn)
        {
            if (!IrOptions.On("unroll")) return;
            foreach (Block test in fn.Blocks.ToList())
                TryUnroll(fn, test);
        }

        static void TryUnroll(IrFunction fn, Block test)
        {
            if (test.End is not BranchT { Float: false, TestMask: null } loop || loop.Cond is not (Cond.LtS or Cond.LtU)) return;
            Block body = loop.Then;
            if (body == test || body.End is not JumpT { Target: var back } || back != test) return;
            // the test's block: the step alone (i is i + c), then the test of i
            var stepping = test.Instrs.Where(i => i is not LineMark).ToList();
            if (stepping.Count != 1 || stepping[0] is not BinI { Op: BinOp.Add, A.Reg: VReg counted, B.IsImm: true } step
                || step.Dst != counted || step.B.Imm <= 0 || step.B.Imm > 1024) return;
            if (loop.A != counted || counted.Wide || counted.Float || counted.Vec || counted.Pinned) return;
            VReg? limit = loop.B.Reg;
            if (limit == null && !loop.B.IsImm) return;
            if (limit != null && (limit.Wide != counted.Wide || limit.Pinned)) return;
            // the body: a few instructions, nothing that calls, locks, throws or stops the program
            // but an index check, setting neither i nor n
            var work = body.Instrs.Where(i => i is not LineMark).ToList();
            if (work.Count == 0 || work.Count > MostInstructions) return;
            foreach (Instr i in body.Instrs)
            {
                if (RegisterAllocator.IsCall(i)) return;
                if (i is not (LineMark or ConstI or CopyI or UnI or ExtendI or NarrowI or SetCcI or SelectI or AddrI or LeaI or LoadI or StoreI
                        or LoadIdxI or StoreIdxI or CheckI or FConstI or FBinI or FNegI or ToFloatI or ToWholeI
                        or VecI or VecMakeI or VecGetI or VecSetI or VecReduceI)
                    && !(i is BinI b && b.Op is not (BinOp.DivS or BinOp.DivU or BinOp.RemS or BinOp.RemU))) return;
                VReg? set = RegisterAllocator.Def(i);
                if (set != null && (set == counted || set == limit)) return;
            }

            // the values the body makes for itself (made before any read in it, read nowhere else):
            // each time round of the four has its own, so none is alive across the others
            var outside = new HashSet<VReg>();
            foreach (Block b in fn.Blocks)
            {
                if (b == body) continue;
                foreach (Instr i in b.Instrs) outside.UnionWith(RegisterAllocator.Uses(i));
                outside.UnionWith(RegisterAllocator.Uses(b.End));
            }
            var own = new HashSet<VReg>();
            var read = new HashSet<VReg>();
            foreach (Instr i in body.Instrs)
            {
                read.UnionWith(RegisterAllocator.Uses(i));
                if (RegisterAllocator.Def(i) is VReg made && !read.Contains(made) && !outside.Contains(made) && !made.Pinned) own.Add(made);
            }
            own.RemoveWhere(v => body.Instrs.Count(i => RegisterAllocator.Def(i) == v) != 1);

            // every way into the body now goes to the check first
            Block check = fn.NewBlock(), four = fn.NewBlock();
            foreach (Block from in fn.Blocks)
            {
                if (from == check || from == four) continue;
                switch (from.End)
                {
                    case JumpT j when j.Target == body: j.Target = check; break;
                    case BranchT br:
                        if (br.Then == body) br.Then = check;
                        if (br.Else == body) br.Else = check;
                        break;
                }
            }

            // the check: i + 3c < n, in 64 bits (each as its own kind of number), or the body once
            bool signed = loop.Cond == Cond.LtS;
            VReg wideCounter = fn.NewValue(true);
            check.Instrs.Add(new ExtendI { Dst = wideCounter, Src = counted, Signed = signed });
            VReg last = fn.NewValue(true);
            check.Instrs.Add(new BinI { Op = BinOp.Add, Dst = last, A = wideCounter, B = Opnd.Const(step.B.Imm * (Times - 1)) });
            Opnd wideLimit;
            if (limit != null)
            {
                VReg made = fn.NewValue(true);
                check.Instrs.Add(new ExtendI { Dst = made, Src = limit, Signed = signed });
                wideLimit = made;
            }
            else wideLimit = Opnd.Const(signed ? (long)(int)loop.B.Imm : (long)(uint)loop.B.Imm);
            check.End = new BranchT { Cond = Cond.LtS, A = last, B = wideLimit, Then = four, Else = body };

            // four times round: the body and its step, four times over; then the loop's own test
            for (int k = 0; k < Times; k++)
            {
                var renamed = new Dictionary<VReg, VReg>();
                foreach (Instr i in body.Instrs)
                {
                    Instr copy = Clone(i);
                    Rename(copy, renamed);
                    if (RegisterAllocator.Def(i) is VReg made && own.Contains(made))
                    {
                        VReg fresh = made.Vec ? fn.NewVec() : made.Float ? fn.NewFloat() : fn.NewValue(made.Wide);
                        copy.GetType().GetProperty("Dst")!.SetValue(copy, fresh);
                        renamed[made] = fresh;
                    }
                    four.Instrs.Add(copy);
                }
                four.Instrs.Add(Clone(step));
            }
            four.End = new BranchT { Cond = loop.Cond, A = counted, B = loop.B, Then = check, Else = loop.Else };
            // (the loop's own line: its test is marked with the while, the last mark in the test's block)
            Syntax.Node? at = body.Instrs.Concat(test.Instrs).OfType<LineMark>().LastOrDefault(m => m.Node != null)?.Node;
            fn.Notes.Add((at, "is done four times a time round"));
        }

        /// <summary>What a copy reads, renamed (its Dst, what it makes, is left: in these, Dst is never read).</summary>
        static void Rename(object node, Dictionary<VReg, VReg> renamed)
        {
            if (renamed.Count == 0) return;
            foreach (System.Reflection.PropertyInfo p in node.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (p.Name == "Dst" || p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                switch (p.GetValue(node))
                {
                    case VReg v when p.CanWrite && renamed.TryGetValue(v, out VReg? now): p.SetValue(node, now); break;
                    case Opnd { Reg: VReg r } when p.CanWrite && renamed.TryGetValue(r, out VReg? other): p.SetValue(node, Opnd.Of(other)); break;
                    case List<Opnd> operands:
                        for (int k = 0; k < operands.Count; k++)
                            if (operands[k].Reg is VReg o && renamed.TryGetValue(o, out VReg? to)) operands[k] = Opnd.Of(to);
                        break;
                    case List<VReg> values:
                        for (int k = 0; k < values.Count; k++)
                            if (renamed.TryGetValue(values[k], out VReg? to)) values[k] = to;
                        break;
                    case List<StoreI> held:
                        foreach (StoreI h in held) Rename(h, renamed);
                        break;
                }
            }
        }

        static readonly System.Reflection.MethodInfo MemberwiseCloneMethod =
            typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        /// <summary>
        /// A copy of an instruction, with lists of its own (what it holds to write back, its
        /// operands): through its fields, so a list with no setter (VecMakeI's Lanes) is copied
        /// too, not shared with the body it came from (renaming one copy's would rename them all).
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
                        case System.Collections.IList other when other.GetType().IsGenericType:
                            throw new InvalidOperationException($"IrUnroll: {copy.GetType().Name} has a list of {other.GetType().GetGenericArguments()[0].Name}, which a copy doesn't know how to have of its own");
                    }
            return copy;
        }
    }
}
