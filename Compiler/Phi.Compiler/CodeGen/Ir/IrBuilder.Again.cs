using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.CodeGen.Ir
{
    // Arrays that move while a method has them, as the generator (X86Generator.Again.cs): after what
    // may have moved them, an array parameter's elements are looked for again where the array itself
    // keeps their address (the view's last part, 0 for one that can't move), and the struct a while
    // each is at where it is in its array now.
    public sealed partial class IrBuilder
    {
        /// <summary>The while eachs over structs in place around what's being built, and what moving moves their struct.</summary>
        readonly List<(WhileEachStmt Loop, ulong Moves)> going = new();

        /// <summary>Where a view keeps the address of the array's own, or 0.</summary>
        static int ViewSource => PhiType.AddressSize == 8 ? 16 : 12;

        void LookAgain(ulong moves, bool parameters = true)
        {
            if (moves == 0) return;
            if (parameters)
                foreach (VariableSymbol p in method.Parameters)
                    if ((p.Within & moves) != 0) InsideAgain(p);
            if (parameters)
                foreach (VariableSymbol p in method.Parameters)
                    if ((Moves.Bit(p.Type) & moves) != 0 && paramViews.TryGetValue(p, out string? home)) LookAgainAt(home);
            foreach (var (loop, its) in going.ToList())
                if ((its & moves) != 0) ElementAgain(loop);
        }

        /// <summary>A view in the frame: its elements' address and the most, and how many if the array was given one with fewer.</summary>
        void LookAgainAt(string home)
        {
            var place = PhiType.PointerTo(PhiType.U8);
            Block some = fn.NewBlock(), same = fn.NewBlock(), moved = fn.NewBlock(), fewer = fn.NewBlock(), on = fn.NewBlock();
            VReg its = fn.NewAddress();
            Emit(new AddrI { Dst = its, Label = home });
            VReg array = LoadAt(its, ViewSource, place);
            if (current.End != null) Enter(fn.NewBlock());
            current.End = new BranchT { Cond = Cond.Eq, A = array, B = Opnd.Const(0), Then = on, Else = some };
            Enter(some);
            VReg now = LoadAt(array, 0, place), had = LoadAt(its, 0, place);
            current.End = new BranchT { Cond = Cond.Ne, A = now, B = had, Then = moved, Else = same };
            Enter(same);
            VReg most = LoadAt(array, ViewMax, PhiType.U32), mostHad = LoadAt(its, ViewMax, PhiType.U32);
            current.End = new BranchT { Cond = Cond.Eq, A = most, B = mostHad, Then = on, Else = moved };
            Enter(moved);
            Emit(new StoreIdxI { Base = its, Index = Opnd.Const(0), Scale = 1, Src = now, Kind = Ptr });
            VReg room = LoadAt(array, ViewMax, PhiType.U32);
            Emit(new StoreIdxI { Base = its, Index = Opnd.Const(ViewMax), Scale = 1, Src = room, Kind = MemKind.D32 });
            VReg count = LoadAt(array, ViewCount, PhiType.U32), given = LoadAt(its, ViewCount, PhiType.U32);
            current.End = new BranchT { Cond = Cond.LtU, A = count, B = given, Then = fewer, Else = on };
            Enter(fewer);
            Emit(new StoreIdxI { Base = its, Index = Opnd.Const(ViewCount), Scale = 1, Src = count, Kind = MemKind.D32 });
            current.End = new JumpT { Target = on };
            Enter(on);
        }

        /// <summary>
        /// A while each is entered: over structs in place, its struct moves with its array, or with
        /// the while each's struct that's in.
        /// </summary>
        void GoThrough(WhileEachStmt loop)
        {
            if (loop.Fetch != null || loop.Current!.Type.IsObject) return;
            ulong moves = Moves.Through(loop.Current, out VariableSymbol? root);
            foreach (var (around, its) in going)
                if (root != null && around.Element.Symbol == root) moves |= its;
            going.Add((loop, moves));
        }

        /// <summary>
        /// The struct a while each is at, where it is now. (One past the room of what the array was
        /// given instead is nowhere: using it is an error.)
        /// </summary>
        void ElementAgain(WhileEachStmt loop)
        {
            VariableSymbol element = loop.Element.Symbol!;
            VReg place = Variable(element);
            if (loop.Current is not IndexExpr { Target: { Type.Open: true } array })
            {
                SetVariable(place, AddressOf(loop.Current!), element.Type);
                return;
            }
            VReg view = ViewOf(array);
            VReg most = LoadAt(view, ViewMax, PhiType.U32), i = Variable(loop.Index.Symbol!);
            Block there = fn.NewBlock(), nowhere = fn.NewBlock(), on = fn.NewBlock();
            if (current.End != null) Enter(fn.NewBlock());
            current.End = new BranchT { Cond = Cond.LtU, A = i, B = most, Then = there, Else = nowhere };
            Enter(there);
            VReg at = fn.NewAddress();
            Emit(new ExtendI { Dst = at, Src = i, Signed = false });
            SetVariable(place, Offset(LoadAt(view, 0, PhiType.PointerTo(PhiType.U8)), at, array.Type.Element.ElementSize, fn.NewAddress()), element.Type);
            current.End = new JumpT { Target = on };
            Enter(nowhere);
            SetVariable(place, Opnd.Const(0), element.Type);
            current.End = new JumpT { Target = on };
            Enter(on);
        }

        /// <summary>
        /// Where an array given to a method keeps its elements' address, for the method to look
        /// there again: what a parameter was given for one passed on, and 0 for one of the method's
        /// own, which nothing it calls can add to. (A struct with an array that grows is an object,
        /// which stays where it is.)
        /// </summary>
        Opnd SourceOf(Expr array, VReg view)
        {
            if (array is NameExpr { Symbol: VariableSymbol v })
            {
                if (paramViews.ContainsKey(v)) return LoadAt(view, ViewSource, PhiType.PointerTo(PhiType.U8));
                if (v.IsLocal) return Opnd.Const(0);
            }
            return view;
        }

        /// <summary>
        /// What's given to a call that a later argument may move, kept in the frame until they're all worked out:
        /// At its (first) value, an array's view of its own or one address, or what a text's slot is (Slot).
        /// </summary>
        sealed record KeptArgument(int At, string Home, bool Array, bool View, PlaceSaid? Place, PlacesSaid? Said);

        void KeepGiven(CallI call, List<KeptArgument> kept, bool view, PlaceSaid? place, PlacesSaid? said)
        {
            // (its source, how many and the most, and its elements: together or apart, as they're pushed)
            int parts = Addr ? 3 : 4, at = call.Args.Count - parts;
            for (int k = 0; k < (Addr ? 3 : 2); k++) fn.NewHome();
            string home = $"rbp - {8 * fn.Homes}";
            for (int k = 0; k < parts; k++)
                Emit(new StoreI { Place = $"{home} + {GivenOffset(k)}", Src = Small(call.Args[at + k], Addr), Kind = call.ArgKinds[at + k] });
            kept.Add(new KeptArgument(at, home, true, view, place is { Again: true } ? place : null, said));
        }

        /// <summary>Where the kth value pushed for a view is in one: the last first.</summary>
        static int GivenOffset(int k) => Addr ? 16 - 8 * k : 12 - 4 * k;

        /// <summary>Just before the call: those looked at again, and given as they are now.</summary>
        void GiveAgain(CallI call, List<KeptArgument> kept)
        {
            foreach (KeptArgument k in kept)
            {
                if (k.Place != null)
                    InsideNow(RecordAt(k.Said!, k.Place.Record), at =>
                    {
                        if (k.Place.Into) Emit(new StoreIdxI { Base = InReg(call.Args[k.At], Addr), Index = Opnd.Const(0), Scale = 1, Src = at, Kind = Ptr });
                        else Emit(new StoreI { Place = k.Home, Src = at, Kind = Ptr });
                        if (k.Array && at.IsImm) NoneLeft(k.Home);
                    });
                if (k.View) LookAgainAt(k.Home);
                if (k.Place is { Into: true }) continue;
                for (int part = 0; part < (!k.Array ? 1 : Addr ? 3 : 4); part++)
                {
                    VReg v = fn.NewAddress();
                    Emit(new LoadI { Dst = v, Place = k.Array ? $"{k.Home} + {GivenOffset(part)}" : k.Home, Kind = call.ArgKinds[k.At + part] });
                    call.Args[k.At + part] = v;
                }
            }
        }

        // ---------------------------------------------------------------- inside an element
        //
        // As the generator (X86Generator.Again.cs): a call's records of what element each thing it gives
        // is inside of are in this method's frame, three words each, and where they are goes in a
        // register to the method's second entry (CallI.Told). The method keeps that in a home of its own
        // (fn.ToldHome), and looks again after what may have moved an array.

        static int Word => PhiType.AddressSize;
        static int RecordSize => 3 * Word;

        PlacesSaid? SayPlaces(List<Expr> arguments, List<(PhiType Type, bool Into)> takes, MethodSymbol? callee, Expr? target = null)
        {
            if (Moves.Say(arguments, takes, callee, target) is not PlacesSaid said) return null;
            for (int k = 0; k < (RecordSize * said.Count + 7) / 8; k++) fn.NewHome();
            said.Records = $"rbp - {8 * fn.Homes}";
            foreach (int k in said.Unsaid) Emit(new StoreI { Place = $"{said.Records} + {RecordSize * k}", Src = Opnd.Const(0), Kind = Ptr });
            return said;
        }

        VReg RecordAt(PlacesSaid said, int record)
        {
            VReg at = fn.NewAddress();
            Emit(new AddrI { Dst = at, Label = $"{said.Records} + {RecordSize * record}" });
            return at;
        }

        VReg? ToldBy(PlacesSaid? said) => said is { Tells: true } ? RecordAt(said, 0) : null;

        /// <summary>The last argument a call was given is inside an element: its record. kept: where it's kept as well, for a later argument that may move it (an array's is GiveArray's).</summary>
        void SayPlace(CallI call, PlacesSaid? said, PlaceSaid? s, List<KeptArgument>? kept)
        {
            if (s == null) return;
            string record = $"{said!.Records} + {RecordSize * s.Record}";
            var pointer = PhiType.PointerTo(PhiType.U8);
            VReg given = InReg(call.Args[^1], Addr);
            call.Args[^1] = given;
            if (kept != null && s.Again)
            {
                string home = s.Into ? "" : fn.NewHome();
                if (!s.Into) Emit(new StoreI { Place = home, Src = given, Kind = Ptr });
                kept.Add(new KeptArgument(call.Args.Count - 1, home, false, false, s, said));
            }
            VReg where = s.Into ? LoadAt(given, 0, pointer) : given;
            void Say(int word, Opnd value) => Emit(new StoreI { Place = $"{record} + {Word * word}", Src = value, Kind = Ptr });
            void InArray(VReg source, VReg elements, PhiType array)
            {
                Say(0, source);
                VReg far = fn.NewAddress();
                Emit(new BinI { Op = BinOp.Sub, Dst = far, A = where, B = elements });
                Say(1, far);
                Say(2, Opnd.Const(array.Element.ElementSize));
            }
            Moves.PlaceOf(s.Given, out Expr? array, out VariableSymbol? p);
            if (array != null)
            {
                VReg view = ViewOf(array);
                InArray(view, LoadAt(view, 0, pointer), array.Type);
                return;
            }
            Block done = fn.NewBlock();
            if (p!.Type.Open)
            {
                Block its = fn.NewBlock(), inside = fn.NewBlock();
                VReg source = fn.NewAddress();
                Emit(new LoadI { Dst = source, Place = $"{paramViews[p]} + {ViewSource}", Kind = Ptr });
                if (current.End != null) Enter(fn.NewBlock());
                current.End = new BranchT { Cond = Cond.Eq, A = source, B = Opnd.Const(0), Then = inside, Else = its };
                Enter(its);
                // (given whole, its view says it)
                if (Moves.Whole(s.Given, p)) Say(0, Opnd.Const(0));
                else InArray(source, PlaceNow(p), p.Type);
                current.End = new JumpT { Target = done };
                Enter(inside);
            }
            if (p.Within == 0) Say(0, Opnd.Const(0));
            else
            {
                // what this method was told of the parameter, and how far into that this is
                Block some = fn.NewBlock(), none = fn.NewBlock();
                VReg told = fn.NewAddress();
                Emit(new LoadI { Dst = told, Place = fn.ToldHome!, Kind = Ptr });
                if (current.End != null) Enter(fn.NewBlock());
                current.End = new BranchT { Cond = Cond.Eq, A = told, B = Opnd.Const(0), Then = none, Else = some };
                Enter(none);
                Say(0, Opnd.Const(0));
                current.End = new JumpT { Target = done };
                Enter(some);
                int at = RecordSize * Moves.ToldAt(method, p);
                Say(0, LoadAt(told, at, pointer));
                Say(2, LoadAt(told, at + 2 * Word, pointer));
                VReg start = fn.NewAddress(), far = fn.NewAddress();
                Emit(new BinI { Op = BinOp.Sub, Dst = start, A = where, B = PlaceNow(p) });
                Emit(new BinI { Op = BinOp.Add, Dst = far, A = start, B = LoadAt(told, at + Word, pointer) });
                Say(1, far);
            }
            if (current.End != null) Enter(fn.NewBlock());
            current.End = new JumpT { Target = done };
            Enter(done);
        }

        /// <summary>Where what a parameter was given is, as the method has it: a struct or self, an array's elements, or a caller's text.</summary>
        VReg PlaceNow(VariableSymbol p)
        {
            if (paramViews.TryGetValue(p, out string? view))
            {
                VReg elements = fn.NewAddress();
                Emit(new LoadI { Dst = elements, Place = view, Kind = Ptr });
                return elements;
            }
            return callersTexts.TryGetValue(p, out VReg? slot) ? LoadAt(slot, 0, PhiType.PointerTo(PhiType.U8)) : Variable(p);
        }

        void SetPlace(VariableSymbol p, Opnd at)
        {
            if (paramViews.TryGetValue(p, out string? view)) Emit(new StoreI { Place = view, Src = at, Kind = Ptr });
            else if (callersTexts.TryGetValue(p, out VReg? slot)) Emit(new StoreIdxI { Base = slot, Index = Opnd.Const(0), Scale = 1, Src = at, Kind = Ptr });
            else SetVariable(Variable(p), at, p.Type);
        }

        /// <summary>An array in an element that isn't there any more has none.</summary>
        void NoneLeft(string view)
        {
            Emit(new StoreI { Place = $"{view} + {ViewCount}", Src = Opnd.Const(0), Kind = MemKind.D32 });
            Emit(new StoreI { Place = $"{view} + {ViewMax}", Src = Opnd.Const(0), Kind = MemKind.D32 });
        }

        /// <summary>After what may have moved it: where a parameter that's inside an element is now.</summary>
        void InsideAgain(VariableSymbol p)
        {
            Block some = fn.NewBlock(), on = fn.NewBlock();
            VReg told = fn.NewAddress();
            Emit(new LoadI { Dst = told, Place = fn.ToldHome!, Kind = Ptr });
            if (current.End != null) Enter(fn.NewBlock());
            current.End = new BranchT { Cond = Cond.Eq, A = told, B = Opnd.Const(0), Then = on, Else = some };
            Enter(some);
            int at = RecordSize * Moves.ToldAt(method, p);
            InsideNow(at == 0 ? told : Offset(told, Opnd.Const(at), 1, fn.NewAddress()), now =>
            {
                SetPlace(p, now);
                if (now.IsImm && paramViews.TryGetValue(p, out string? view)) NoneLeft(view);
            });
            current.End = new JumpT { Target = on };
            Enter(on);
        }

        /// <summary>
        /// Where what a record says is now, given to set (0 when its element is past the room of what the array was
        /// given instead: using it is an error); nothing's set when the record says nothing.
        /// </summary>
        void InsideNow(VReg record, Action<Opnd> set)
        {
            var pointer = PhiType.PointerTo(PhiType.U8);
            Block some = fn.NewBlock(), there = fn.NewBlock(), gone = fn.NewBlock(), on = fn.NewBlock();
            VReg source = LoadAt(record, 0, pointer);
            if (current.End != null) Enter(fn.NewBlock());
            current.End = new BranchT { Cond = Cond.Eq, A = source, B = Opnd.Const(0), Then = on, Else = some };
            Enter(some);
            VReg most = LoadAt(source, ViewMax, PhiType.U32), room = fn.NewAddress(), bytes = fn.NewAddress();
            Emit(new ExtendI { Dst = room, Src = most, Signed = false });
            Emit(new BinI { Op = BinOp.Mul, Dst = bytes, A = room, B = LoadAt(record, 2 * Word, pointer) });
            VReg far = LoadAt(record, Word, pointer);
            current.End = new BranchT { Cond = Cond.LtU, A = far, B = bytes, Then = there, Else = gone };
            Enter(there);
            VReg now = fn.NewAddress();
            Emit(new BinI { Op = BinOp.Add, Dst = now, A = LoadAt(source, 0, pointer), B = far });
            set(now);
            current.End = new JumpT { Target = on };
            Enter(gone);
            set(Opnd.Const(0));
            current.End = new JumpT { Target = on };
            Enter(on);
        }
    }
}
