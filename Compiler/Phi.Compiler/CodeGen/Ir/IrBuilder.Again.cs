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

        /// <summary>The arrays given to a call that a later argument may move, each kept in the frame until they're all worked out.</summary>
        void KeepGiven(CallI call, List<(int At, string Home)> kept)
        {
            // (its source, how many and the most, and its elements: together or apart, as they're pushed)
            int parts = Addr ? 3 : 4, at = call.Args.Count - parts;
            for (int k = 0; k < (Addr ? 3 : 2); k++) fn.NewHome();
            string home = $"rbp - {8 * fn.Homes}";
            for (int k = 0; k < parts; k++)
                Emit(new StoreI { Place = $"{home} + {GivenOffset(k)}", Src = Small(call.Args[at + k], Addr), Kind = call.ArgKinds[at + k] });
            kept.Add((at, home));
        }

        /// <summary>Where the kth value pushed for a view is in one: the last first.</summary>
        static int GivenOffset(int k) => Addr ? 16 - 8 * k : 12 - 4 * k;

        /// <summary>Just before the call: those looked at again, and given as they are now.</summary>
        void GiveAgain(CallI call, List<(int At, string Home)> kept)
        {
            foreach (var (at, home) in kept)
            {
                LookAgainAt(home);
                for (int k = 0; k < (Addr ? 3 : 4); k++)
                {
                    VReg v = fn.NewAddress();
                    Emit(new LoadI { Dst = v, Place = $"{home} + {GivenOffset(k)}", Kind = call.ArgKinds[at + k] });
                    call.Args[at + k] = v;
                }
            }
        }
    }
}
