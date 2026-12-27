using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.CodeGen.Ir
{
    // Simple loops made vector code by the optimiser itself (Plan.md: "vec<T>: the design", the
    // user's idea: the optimiser for the loops it can see through, vec<T> for the rest). A loop
    //
    //     while int i: start; i < n; i++;
    //         p:i is q:i * 3 + r:i;
    //     ;;
    //
    // whose body only sets elements at i from elements at i, numbers that don't change in it and
    // arithmetic that gives the same on lanes as on whole numbers, is done a vec at a time first,
    // then the loop as written goes on from where that stopped (the elements left over, or all of
    // them when the vector part can't be sure). Nothing it writes may be anything it reads unless
    // they're the very same elements, and a class's arrays are checked first, so the loop as
    // written runs into their ends with the error it always gave. PHI_IR_TRACE says which loops
    // it took, and why not the others.
    public sealed partial class IrBuilder
    {
        sealed class VectorLoop
        {
            public VariableSymbol Counter = null!;
            public Expr Bound = null!;
            public PhiType Lane = PhiType.Error;
            public List<(IndexExpr Target, Expr Value)> Stores = new();

            /// <summary>Sums of whole numbers the loop keeps (total is total + ..., or -): each lane keeps its part, added in after.</summary>
            public List<(VariableSymbol Sum, BinaryOp Op, Expr Value)> Sums = new();

            /// <summary>Each array or pointer the loop reaches, by its variable: written (true) or only read.</summary>
            public Dictionary<VariableSymbol, bool> Bases = new();

            /// <summary>The bytes one of its elements takes (narrower ones than the lanes are widened).</summary>
            public Dictionary<VariableSymbol, int> Sizes = new();
        }

        /// <summary>
        /// The loop done a vec at a time when it's one of the simple ones, before the loop as
        /// written, whose counter it leaves where it got to (its Init has run).
        /// </summary>
        void Vectorize(WhileStmt loop)
        {
            string? why = PlanVector(loop, out VectorLoop? plan);
            if (plan == null)
            {
                // a loop whose body sums in a loop of its own, a lane for each of its own steps
                string? whyOuter = PlanOuter(loop, out OuterLoop? outer);
                if (outer != null)
                {
                    fn.Notes.Add((loop, $"is vector code too, {PhiType.VecBytes / outer.Lane.ElementSize} {outer.Lane}s at a time (each a sum of its own, in order)"));
                    EmitOuterLoop(outer, loop);
                    return;
                }
                fn.Notes.Add((loop, $"isn't vector code: {(whyOuter != null && loop.Body.Any(st => st is WhileStmt) ? whyOuter : why)}"));
                return;
            }
            fn.Notes.Add((loop, $"is vector code too, {PhiType.VecBytes / plan.Lane.ElementSize} {plan.Lane}s at a time"));
            EmitVectorLoop(plan, loop);
        }

        // ---------------------------------------------------------------- is it one?

        string? PlanVector(WhileStmt loop, out VectorLoop? plan)
        {
            plan = null;
            if (loop.Init is not VarDecl { Symbol: VariableSymbol i, Values.Count: <= 1 } || !Ours(i) || i.Type.Kind is not (TypeKind.I32 or TypeKind.U32))
                return "it doesn't count with an int or u32 of its own (while int i: 0; ...)";
            if (loop.Condition is not BinaryExpr { Op: BinaryOp.Less, Left: NameExpr { Symbol: VariableSymbol c } } test || c != i)
                return $"it doesn't go while {i.Name} < something";
            if (loop.Step is not AssignStmt step || !CountsUpByOne(step, i))
                return $"its step isn't {i.Name}++";
            var v = new VectorLoop { Counter = i, Bound = test.Right };
            if (!Unchanging(test.Right, loop, i) || Real(test.Right).IsWide || Real(test.Right).IsFloat || Real(test.Right).IsPointer)
                return $"what {i.Name} goes up to isn't a number that stays the same (a constant, or a variable of the method's own the loop doesn't set)";
            bool counterSigned = i.Type.IsSigned;
            if (Real(test.Right).IsSigned != counterSigned && !(ConstantFolder.Evaluate(test.Right) is long k && k >= 0))
                return "it compares a signed number with an unsigned one";
            if (loop.Body.Count == 0) return "it does nothing";
            foreach (Stmt s in loop.Body)
            {
                // total++ a:i * b:i: a whole number's sum, in lanes (any order, as it wraps, is the same)
                if (s is AssignStmt { Op: AssignOp.Set, Values: null, Target: NameExpr { Symbol: VariableSymbol sum },
                                      Value: BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract, Left: NameExpr { Symbol: VariableSymbol same } } added }
                    && sum == same && sum != i && Ours(sum))
                {
                    if (sum.Type.IsFloat)
                        return $"it adds up {sum.Type}s, whose sum in another order (a lane at a time) is another answer";
                    if (!PhiType.CanBeLane(sum.Type) || owned.ContainsKey(sum) || frameStructs.ContainsKey(sum))
                        return $"it adds up into {A(sum.Type)}";
                    if (Reached(sum)) return $"'{sum.Name}' has its address taken, so an element could be it";
                    if (v.Lane.IsError) v.Lane = sum.Type;
                    else if (v.Lane.ElementSize != sum.Type.ElementSize || v.Lane.IsFloat) return $"it works on {v.Lane}s and adds up {sum.Type}s";
                    if (Mentions(added.Right, sum) || v.Sums.Any(x => x.Sum == sum)) return $"'{sum.Name}' is used for more than its sum";
                    if (Lanes(added.Right, loop, v) is string notSum) return notSum;
                    v.Sums.Add((sum, added.Op, added.Right));
                    continue;
                }
                if (s is not AssignStmt { Op: AssignOp.Set, Values: null, Target: IndexExpr target } set)
                    return $"its body does more than set elements at {i.Name} and add up whole numbers ({A(StatementKind(s))})";
                if (Element(target, loop, i, v, written: true) is string notElement) return notElement;
                PhiType t = target.Type;
                if (v.Lane.IsError) v.Lane = t;
                else if (v.Lane != t) return $"it works on {v.Lane}s and {t}s together";
                if (Lanes(set.Value, loop, v) is string notLanes) return notLanes;
                if (t.Kind == TypeKind.F32 && F32Exactly(set.Value, loop, i) is string notExact) return notExact;
                v.Stores.Add((target, set.Value));
            }
            if (!PhiType.CanBeLane(v.Lane)) return $"its elements are {v.Lane}s";
            // a sum's variable read anywhere else in the loop would see it part made
            foreach (var (sum, _, _) in v.Sums)
                if (v.Stores.Any(st => Mentions(st.Value, sum) || Mentions(st.Target, sum)) || Mentions(loop.Condition, sum))
                    return $"'{sum.Name}' is read in the loop as well as added to";
            plan = v;
            return null;
        }

        /// <summary>An element read into wider lanes: 8- and 16-bit whole numbers into 32-bit ones, as PHI widens them (by their sign).</summary>
        static bool Widens(PhiType element, PhiType lane) =>
            lane.Kind is TypeKind.I32 or TypeKind.U32 && element.Kind is TypeKind.U8 or TypeKind.I8 or TypeKind.U16 or TypeKind.I16;

        static bool Mentions(Expr e, VariableSymbol v) => SyntaxWalker.Nodes(e).Any(n => n is NameExpr { Symbol: VariableSymbol named } && named == v);

        static string StatementKind(Stmt s) => s switch
        {
            AssignStmt => "different assignment",
            IfStmt => "if",
            WhileStmt => "loop",
            CallStmt => "call",
            LogStmt => "log",
            _ => s.GetType().Name.Replace("Stmt", "").ToLowerInvariant(),
        };

        static bool CountsUpByOne(AssignStmt step, VariableSymbol i) => step switch
        {
            { Op: AssignOp.Set, Target: NameExpr { Symbol: VariableSymbol t }, Value: BinaryExpr { Op: BinaryOp.Add, Left: NameExpr { Symbol: VariableSymbol l }, Right: var one } }
                => t == i && l == i && ConstantFolder.Evaluate(one) == 1,
            { Op: AssignOp.Add, Target: NameExpr { Symbol: VariableSymbol t }, Value: var by } => t == i && ConstantFolder.Evaluate(by) == 1,
            _ => false,
        };

        /// <summary>A variable of the method's own whose address it takes: written through a pointer, not only by its name.</summary>
        bool Reached(VariableSymbol v) => addressed.Contains(v) || floatHomes.ContainsKey(v);

        /// <summary>A variable the loop never sets (its own, or a parameter): what it has before, it has all through.</summary>
        bool Unchanging(Expr e, WhileStmt loop, VariableSymbol counter)
        {
            if (ConstantFolder.Evaluate(e) != null) return true;
            if (e is NameExpr { Symbol: ConstantSymbol or FloatConstantSymbol } or DecimalExpr) return true;
            if (e is not NameExpr { Symbol: VariableSymbol v } || v == counter || !Ours(v) || Reached(v) || owned.ContainsKey(v) || frameStructs.ContainsKey(v)) return false;
            return !SyntaxWalker.Nodes(loop).Any(n => n is AssignStmt { Target: NameExpr { Symbol: VariableSymbol set } } && set == v
                                                      || n is VarDecl { Symbol: VariableSymbol declared } && declared == v
                                                      || n is AddrExpr { Operand: NameExpr { Symbol: VariableSymbol taken } } && taken == v);
        }

        /// <summary>p:i or list:i: an element at the counter, of a pointer the loop doesn't change or a class's array; why not, or null.</summary>
        string? Element(IndexExpr e, WhileStmt loop, VariableSymbol i, VectorLoop v, bool written)
        {
            if (e.Index is not NameExpr { Symbol: VariableSymbol at } || at != i)
                return $"an element is reached at something other than {i.Name} itself";
            if (e.Target is not NameExpr { Symbol: VariableSymbol b })
                return "an element isn't of a variable";
            bool pointer = b.Type.IsPointer && Unchanging(e.Target, loop, i);
            if (!pointer && GlobalArray(b) == null)
                return $"'{b.Name}' isn't a pointer the loop leaves as it is, or a class's array";
            v.Bases[b] = v.Bases.GetValueOrDefault(b) || written;
            v.Sizes[b] = e.Type.ElementSize;
            return null;
        }

        /// <summary>
        /// Whether value works out lane by lane to what it is a number at a time (stored as the
        /// lane's type): why not, or null. A part that doesn't change in the loop is worked out
        /// once, as it is; the rest are elements (in 32-bit lanes, 8- and 16-bit ones too, widened
        /// as PHI widens them), + - * &amp; | ^ ~ and -, &lt;&lt; and &gt;&gt; by a number written
        /// in or one the loop doesn't change (taken as the CPU takes it, below the shift's width),
        /// &gt;&gt; of an element, or in 32- and 64-bit lanes of anything worked out in the lane's
        /// own type (in narrower lanes, the bits above the lane's that PHI's 32 bits keep would come
        /// in), / of floats, and `as` the lane's own type.
        /// </summary>
        string? Lanes(Expr e, WhileStmt loop, VectorLoop v)
        {
            if (Invariant(e, loop, v.Counter)) return null;
            PhiType lane = v.Lane;
            bool isFloat = lane.IsFloat;
            int bits = 8 * lane.ElementSize;
            switch (e)
            {
                case IndexExpr element:
                    if (element.Type != lane && !Widens(element.Type, lane)) return $"it reads {element.Type}s into {lane}s";
                    return Element(element, loop, v.Counter, v, written: false);
                case CastExpr cast when cast.Type == lane && !isFloat && !cast.Operand.Type.IsFloat:
                    return Lanes(cast.Operand, loop, v);
                case UnaryExpr { Op: UnaryOp.Negate } neg:
                    return Lanes(neg.Operand, loop, v);
                case UnaryExpr { Op: UnaryOp.BitNot } not when !isFloat:
                    return Lanes(not.Operand, loop, v);
                case BinaryExpr b when (b.Type.IsFloat == isFloat) && !b.Type.IsPointer:
                {
                    switch (b.Op)
                    {
                        case BinaryOp.Add or BinaryOp.Subtract:
                            break;
                        case BinaryOp.Multiply when isFloat || bits < 64:
                            break;
                        case BinaryOp.Divide when isFloat:
                            break;
                        case BinaryOp.BitAnd or BinaryOp.BitOr or BinaryOp.BitXor when !isFloat:
                            break;
                        case BinaryOp.ShiftLeft or BinaryOp.ShiftRight when !isFloat:
                        {
                            long most = bits == 64 ? 64 : 32;
                            if (ConstantFolder.Evaluate(b.Right) is long by)
                            {
                                if (by < 0 || by >= most) return "a shift's count isn't below its width";
                            }
                            else if (!Invariant(b.Right, loop, v.Counter) || b.Right.Type.IsFloat || b.Right.Type.IsWide || b.Right.Type.IsPointer)
                                return "a shift isn't by a number written in, or by a whole number the loop doesn't change";
                            if (b.Op == BinaryOp.ShiftRight && b.Left is not IndexExpr && (bits < 32 || b.Left.Type.Kind != lane.Kind))
                                return bits < 32
                                    ? $">> is of something worked out in {lane}s (its bits above a lane's would come in), not of an element"
                                    : $">> is of something worked out as {A(b.Left.Type)}, not as {A(lane)}";
                            return Lanes(b.Left, loop, v);
                        }
                        default:
                            return $"it has {b.Op} on {lane}s, which lanes don't do the same";
                    }
                    return Lanes(b.Left, loop, v) ?? Lanes(b.Right, loop, v);
                }
            }
            return $"it has {(e is NameExpr { Symbol: VariableSymbol n } && n == v.Counter ? $"{n.Name} as a number" : $"{A(e.GetType().Name.Replace("Expr", "").ToLowerInvariant())}")} in what it works out";
        }

        /// <summary>
        /// f32s are worked out in f64s, as PHI does them, and rounded where they're kept: f32
        /// lanes give the same for one operation at a time (an f64 has room for its exact
        /// answer's rounding) of f32s, but not for more, so a loop of more is left as written
        /// (in f64s, two lanes at a time, it's no faster). Why not, or null.
        /// </summary>
        string? F32Exactly(Expr value, WhileStmt loop, VariableSymbol i)
        {
            int operations = 0;
            string? why = null;
            void Count(Expr e)
            {
                if (Invariant(e, loop, i))
                {
                    // (worked out once, in f64s: it has to be an f32 already)
                    bool exact = e.Type.Kind == TypeKind.F32 && e is NameExpr
                                 || KnownFloat(e) is double d && (double)(float)d == d;
                    if (!exact) why = "a number it works with isn't an f32 (it would be one in f64s, as PHI works them out)";
                    return;
                }
                if (e is BinaryExpr) operations++;      // (- is exact, in any width)
                foreach (Node n in Children(e)) if (n is Expr child) Count(child);
            }
            Count(value);
            if (why != null) return why;
            return operations > 1 ? "its f32s are worked out in f64s, as PHI does them, which f32 lanes do the same only one operation at a time" : null;
        }

        /// <summary>A part of a value the loop doesn't change: worked out once, before it.</summary>
        bool Invariant(Expr e, WhileStmt loop, VariableSymbol counter) =>
            !e.Type.IsPointer && !e.Type.IsVec && (e.Type.IsNumeric || e.Type.IsFloat || e.Type.IsWide)
            && SyntaxWalker.Nodes(e).All(n => n switch
            {
                NumberExpr or DecimalExpr or BoolExpr => true,
                NameExpr { Symbol: ConstantSymbol or FloatConstantSymbol or LengthSymbol { Count: not null } } => true,
                NameExpr name => Unchanging(name, loop, counter),
                BinaryExpr { Op: not (BinaryOp.Divide or BinaryOp.Modulo or BinaryOp.And or BinaryOp.Or) } => true,
                UnaryExpr { Op: not UnaryOp.Not } or CastExpr => true,
                _ => false,
            });

        // ---------------------------------------------------------------- the code

        void EmitVectorLoop(VectorLoop v, WhileStmt loop)
        {
            fn.NeedScratch();
            VariableSymbol i = v.Counter;
            PhiType lane = v.Lane;
            int size = lane.ElementSize, step = PhiType.VecBytes / size;
            Block scalar = fn.NewBlock();

            // what it goes up to, and where it starts, as 64-bit numbers
            VReg counter = Variable(i);
            VReg Wide(VReg x, bool signed)
            {
                VReg w = fn.NewAddress();
                Emit(new ExtendI { Dst = w, Src = x, Signed = signed });
                return w;
            }
            VReg end = Wide(InReg(Value(v.Bound, i.Type), false), i.Type.IsSigned);

            // each sum's lanes, zeros from the start (so wherever the vec part stops, they're right)
            var partial = v.Sums.ToDictionary(x => x.Sum, _ => ZeroVec());
            VReg start = Wide(counter, i.Type.IsSigned);

            void Unless(Cond cond, VReg a, Opnd b)
            {
                // on to the next check when a cond b holds; to the loop as written when it doesn't
                Block next = fn.NewBlock();
                if (current.End != null) Enter(fn.NewBlock());
                current.End = new BranchT { Cond = cond, A = a, B = Small(b, true), Then = next, Else = scalar };
                Enter(next);
            }

            // nothing to do a vec at a time
            VReg firstEnd = fn.NewAddress();
            Emit(new BinI { Op = BinOp.Add, Dst = firstEnd, A = start, B = Opnd.Const(step) });
            Unless(Cond.LeS, firstEnd, end);

            // the bases: a pointer's value, a class array's address (that array's ends checked)
            var bases = new Dictionary<VariableSymbol, VReg>();
            foreach (var (b, _) in v.Bases)
            {
                if (b.Type.IsPointer)
                {
                    bases[b] = InReg(Value(new NameExpr { Name = b.Name, Symbol = b, Type = b.Type }), Addr);
                    continue;
                }
                VReg at = fn.NewAddress();
                Emit(new AddrI { Dst = at, Label = GlobalArray(b)! });
                bases[b] = at;
                Unless(Cond.GeS, start, Opnd.Const(0));
                Unless(Cond.LeS, end, Opnd.Const(b.Type.Length));
            }

            // what's written is nothing else that's reached, unless it's the very same elements
            VReg bytes = fn.NewAddress();
            Emit(new BinI { Op = BinOp.Sub, Dst = bytes, A = end, B = start });
            Emit(new BinI { Op = BinOp.Mul, Dst = bytes, A = bytes, B = Opnd.Const(size) });
            var written = v.Bases.Where(b => b.Value).Select(b => b.Key).ToList();
            foreach (VariableSymbol w in written)
                foreach (VariableSymbol other in v.Bases.Keys.Where(o => o != w))
                {
                    if (!w.Type.IsPointer && !other.Type.IsPointer) continue;   // (two class arrays never overlap)
                    if (written.Contains(other) && written.IndexOf(other) < written.IndexOf(w)) continue;   // (each pair once)
                    Block apart = fn.NewBlock(), check = v.Sizes[w] == v.Sizes[other] ? fn.NewBlock() : null!, second = fn.NewBlock();
                    VReg a = bases[w], o = bases[other];
                    if (current.End != null) Enter(fn.NewBlock());
                    if (v.Sizes[w] != v.Sizes[other])
                    {
                        // (elements of two sizes are at other places from the same start: each
                        // one's own first and last, and the same start isn't the same elements)
                        VReg At(VReg from, VReg index, int each)
                        {
                            VReg place = fn.NewAddress();
                            Emit(new BinI { Op = BinOp.Mul, Dst = place, A = index, B = Opnd.Const(each) });
                            Emit(new BinI { Op = BinOp.Add, Dst = place, A = place, B = from });
                            return place;
                        }
                        VReg aFrom = At(a, start, v.Sizes[w]), aTo = At(a, end, v.Sizes[w]);
                        VReg oFrom = At(o, start, v.Sizes[other]), oTo = At(o, end, v.Sizes[other]);
                        current.End = new BranchT { Cond = Cond.LeU, A = aTo, B = oFrom, Then = apart, Else = second };
                        Enter(second);
                        current.End = new BranchT { Cond = Cond.LeU, A = oTo, B = aFrom, Then = apart, Else = scalar };
                        Enter(apart);
                        continue;
                    }
                    current.End = new BranchT { Cond = Cond.Eq, A = a, B = o, Then = apart, Else = check };
                    Enter(check);
                    VReg aEnd = fn.NewAddress(), oEnd = fn.NewAddress();
                    Emit(new BinI { Op = BinOp.Add, Dst = aEnd, A = a, B = bytes });
                    current.End = new BranchT { Cond = Cond.LeU, A = aEnd, B = o, Then = apart, Else = second };
                    Enter(second);
                    Emit(new BinI { Op = BinOp.Add, Dst = oEnd, A = o, B = bytes });
                    current.End = new BranchT { Cond = Cond.LeU, A = oEnd, B = a, Then = apart, Else = scalar };
                    Enter(apart);
                }

            // what doesn't change, once: each part in every lane
            var splats = new Dictionary<Expr, VReg>();
            var counts = new Dictionary<Expr, VReg>();
            PhiType work = lane;
            foreach (var (_, value) in v.Stores) Hoist(value);
            foreach (var (_, _, value) in v.Sums) Hoist(value);
            void Hoist(Expr e)
            {
                if (e is BinaryExpr { Op: BinaryOp.ShiftLeft or BinaryOp.ShiftRight } shift && ConstantFolder.Evaluate(shift.Right) == null
                    && !Invariant(e, loop, i))
                {
                    // a count the loop doesn't change: once, below the shift's width as the CPU
                    // takes a count (a lane's shift by its width or more would leave 0)
                    VReg count = fn.NewValue(false);
                    Emit(new BinI { Op = BinOp.And, Dst = count, A = InReg(Value(shift.Right, PhiType.Int), false), B = Opnd.Const(size == 8 ? 63 : 31) });
                    counts[shift] = count;
                    Hoist(shift.Left);
                    return;
                }
                if (Invariant(e, loop, i))
                {
                    var made = new VecExpr { Type = PhiType.VecOf(work), Span = e.Span };
                    made.Lanes.Add(e);
                    splats[e] = MakeVec(made);
                    return;
                }
                foreach (Node n in Children(e)) if (n is Expr child) Hoist(child);
            }

            // the loop: while i + step <= end
            VReg last = fn.NewAddress();
            Emit(new BinI { Op = BinOp.Sub, Dst = last, A = end, B = Opnd.Const(step) });
            Block head = fn.NewBlock(), body = fn.NewBlock();
            StartBlock(head);
            VReg at64 = Wide(counter, i.Type.IsSigned);
            current.End = new BranchT { Cond = Cond.LeS, A = at64, B = last, Then = body, Else = scalar };
            Enter(body);
            foreach (var (target, value) in v.Stores)
            {
                VReg result = Lanes(value);
                Emit(new StoreIdxI { Base = bases[(VariableSymbol)((NameExpr)target.Target).Symbol!], Index = at64, Scale = size, Src = result, Kind = MemKind.V128 });
            }
            foreach (var (sum, op, value) in v.Sums)
            {
                VReg more = Lanes(value);
                VReg now = fn.NewVec();
                Emit(new VecI { Op = op == BinaryOp.Add ? VOp.Add : VOp.Sub, Dst = now, A = partial[sum], B = more, Lane = lane.Kind });
                Emit(new CopyI { Dst = partial[sum], Src = now });
            }
            Emit(new BinI { Op = BinOp.Add, Dst = counter, A = counter, B = Opnd.Const(step) });
            current.End = new JumpT { Target = head };
            Enter(scalar);
            // each sum's lanes added into it, before the loop as written goes on with the rest
            foreach (var (sum, _, _) in v.Sums)
            {
                VReg lanesTotal = New(sum.Type);
                Emit(new VecReduceI { Op = VReduce.Sum, Dst = lanesTotal, A = partial[sum], Lane = lane.Kind });
                VReg total = Variable(sum);
                Emit(new BinI { Op = BinOp.Add, Dst = total, A = total, B = lanesTotal });
                // (a u8's or i16's sum, cut to it, as each step's is: there may be no step left to do it)
                if (sum.Type.ElementSize < 4) Emit(new NarrowI { Dst = total, Src = total, Kind = KindOf(sum.Type) });
            }

            // a value's lanes
            VReg Lanes(Expr e)
            {
                if (splats.TryGetValue(e, out VReg? every)) return every;
                switch (e)
                {
                    case IndexExpr element:
                    {
                        VReg loaded = fn.NewVec();
                        VReg from = bases[(VariableSymbol)((NameExpr)element.Target).Symbol!];
                        int has = element.Type.ElementSize;
                        if (has == size)
                        {
                            Emit(new LoadIdxI { Dst = loaded, Base = from, Index = at64, Scale = size, Kind = MemKind.V128 });
                            return loaded;
                        }
                        // narrower elements, as many as the lanes: their bytes, then each widened
                        // (twice for bytes), with its sign or without as PHI widens it
                        Emit(new LoadIdxI { Dst = loaded, Base = from, Index = at64, Scale = has, Kind = has == 1 ? MemKind.V32 : MemKind.V64 });
                        TypeKind kind = element.Type.Kind;
                        bool signed = kind is TypeKind.I8 or TypeKind.I16;
                        while (has < size)
                        {
                            VReg wider = fn.NewVec();
                            Emit(new VecI { Op = VOp.Widen, Dst = wider, A = loaded, Lane = kind,
                                            To = has == 1 ? (signed ? TypeKind.I16 : TypeKind.U16) : (signed ? TypeKind.I32 : TypeKind.U32) });
                            loaded = wider;
                            kind = has == 1 ? (signed ? TypeKind.I16 : TypeKind.U16) : (signed ? TypeKind.I32 : TypeKind.U32);
                            has *= 2;
                        }
                        return loaded;
                    }
                    case CastExpr cast:
                        return Lanes(cast.Operand);
                    case UnaryExpr u:
                        return One(u.Op == UnaryOp.Negate ? VOp.Neg : VOp.Not, Lanes(u.Operand), null, default);
                    case BinaryExpr { Op: BinaryOp.ShiftLeft or BinaryOp.ShiftRight } shift:
                    {
                        Opnd by = counts.TryGetValue(shift, out VReg? count) ? count : Opnd.Const(ConstantFolder.Evaluate(shift.Right)!.Value);
                        VReg of = Lanes(shift.Left);
                        // (an i8 or i16 element in u32 lanes is an int as it's shifted: its sign comes in)
                        bool keeps = shift.Op == BinaryOp.ShiftRight && work.Kind == TypeKind.U32 && shift.Left.Type.Kind is TypeKind.I8 or TypeKind.I16;
                        VReg moved = fn.NewVec();
                        Emit(new VecI { Op = shift.Op == BinaryOp.ShiftLeft ? VOp.Shl : VOp.Shr, Dst = moved, A = of, Count = by, Lane = keeps ? TypeKind.I32 : work.Kind });
                        return moved;
                    }
                    case BinaryExpr b:
                    {
                        VReg left = Lanes(b.Left), right = Lanes(b.Right);
                        VOp op = b.Op switch
                        {
                            BinaryOp.Add => VOp.Add,
                            BinaryOp.Subtract => VOp.Sub,
                            BinaryOp.Multiply => VOp.Mul,
                            BinaryOp.Divide => VOp.Div,
                            BinaryOp.BitAnd => VOp.And,
                            BinaryOp.BitOr => VOp.Or,
                            _ => VOp.Xor,
                        };
                        return One(op, left, right, default);
                    }
                }
                throw new NotYet($"{A(e.GetType().Name)} in a loop made vector code");
            }

            VReg One(VOp op, VReg a, VReg? b, Opnd count)
            {
                VReg d = fn.NewVec();
                Emit(new VecI { Op = op, Dst = d, A = a, B = b, Count = count, Lane = work.Kind });
                return d;
            }
        }

        static IEnumerable<Node> Children(Expr e) => e switch
        {
            BinaryExpr b => new Node[] { b.Left, b.Right },
            UnaryExpr u => new Node[] { u.Operand },
            CastExpr c => new Node[] { c.Operand },
            _ => Array.Empty<Node>(),
        };
    }
}
