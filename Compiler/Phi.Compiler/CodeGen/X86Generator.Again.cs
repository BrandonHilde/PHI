using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.CodeGen
{
    /// <summary>
    /// Arrays that move while a method has them. An array parameter is a view the caller pushed: where the
    /// elements are, how many, the most, and (in 32- and 64-bit code) where the array itself keeps those, or 0
    /// for one that can't move while the method runs. After what may have moved it (see <see cref="Moves"/>),
    /// the method looks again at where its elements are. How many it has stays what it was when the method was
    /// called, unless the array was given another that has fewer. The struct a while each is at, which is where
    /// it is in its array, is looked for again at the same places.
    /// </summary>
    public sealed partial class X86Generator
    {
        /// <summary>The while eachs over structs in place around the code being generated, and what moving moves their struct.</summary>
        readonly List<(WhileEachStmt Loop, ulong Moves)> going = new();
        bool usesLookAgain;

        /// <summary>Where a view keeps the address of the array's own, or 0.</summary>
        int ViewSource => bits64 ? 16 : 12;

        /// <summary>After something that may have moved arrays of these kinds. Keeps a call's result.</summary>
        void EmitLookAgain(ulong moves, bool parameters = true)
        {
            if (moves == 0 || !bits32) return;
            if (parameters && currentMethod != null)
                foreach (VariableSymbol p in currentMethod.Parameters.Where(p => (Moves.Bit(p.Type) & moves) != 0))
                {
                    LoadAddress("ecx", p.Label);
                    EmitLookAgainCall(p.Name);
                }
            foreach (var (loop, its) in going)
                if ((its & moves) != 0) EmitElementAgain(loop);
        }

        void EmitLookAgainCall(string name)
        {
            usesLookAgain = true;
            Emit($"call phi_look_again     ; {name} may have moved");
        }

        /// <summary>
        /// Before a call, with everything pushed: an array given to it that a later argument may have moved
        /// (call Sum: list (Grown);).
        /// </summary>
        void EmitGivenAgain(List<(int Argument, int Pushed, PhiType Type)> views, List<Expr> arguments, int pushed, Expr? target = null)
        {
            if (!bits32) return;
            foreach (var (argument, at, type) in views)
            {
                if ((Moves.After(arguments, argument, target) & Moves.Bit(type)) == 0) continue;
                Emit($"lea {R("ecx")}, [esp + {pushed - at}]");
                EmitLookAgainCall("it");
            }
        }

        /// <summary>A while each is entered: over structs in place, its struct moves with its array, and with what that's in.</summary>
        void GoThrough(WhileEachStmt loop)
        {
            if (loop.Fetch != null || loop.Current!.Type.IsObject) return;
            ulong moves = Moves.Through(loop.Current, out VariableSymbol? root);
            foreach (var (around, its) in going)
                if (root != null && around.Element.Symbol == root) moves |= its;
            going.Add((loop, moves));
        }

        /// <summary>
        /// The struct a while each is at, where it is now. (One past the room of what the array was given
        /// instead is nowhere: using it is an error.)
        /// </summary>
        void EmitElementAgain(WhileEachStmt loop)
        {
            Emit("push eax");
            Emit("push edx");
            if (loop.Current is IndexExpr { Target.Type.Open: true } element)
            {
                string there = NewLabel("there"), on = NewLabel("on");
                int size = element.Target.Type.Element.ElementSize;
                EmitViewAddress(element.Target);
                Emit($"mov ecx, [{loop.Index.Symbol!.Label}]");
                Emit($"cmp ecx, [eax + {ViewMax}]");
                Emit($"jb {there}");
                Emit("xor eax, eax");
                Emit($"jmp {on}");
                Label(there);
                if (size != 1) Emit($"imul {R("ecx")}, {R("ecx")}, {size}");
                Emit($"add {R("ecx")}, {Q} [eax]");
                Emit($"mov {R("eax")}, {R("ecx")}");
                Label(on);
            }
            else EmitPlaceAddress(loop.Current!);
            Emit($"mov {Q} [{loop.Element.Symbol!.Label}], {R("eax")}   ; where {loop.Element.Name} is now");
            Emit("pop edx");
            Emit("pop eax");
        }

        /// <summary>phi_look_again: ecx = a view; eax and edx, a call's result, are kept.</summary>
        void EmitLookAgainRoutine()
        {
            if (!usesLookAgain) return;
            string eax = R("eax"), ecx = R("ecx"), edx = R("edx");
            Line("");
            Comment("where an array parameter's elements are now: ecx = its view");
            Label("phi_look_again");
            Emit("push eax");
            Emit("push edx");
            Emit($"mov {eax}, {Q} [ecx + {ViewSource}]   ; the array it's of");
            Emit($"test {eax}, {eax}");
            Emit("jz .done                ; (one that can't move)");
            Emit($"mov {edx}, {Q} [eax]");
            Emit($"cmp {edx}, {Q} [ecx]");
            Emit("jne .moved");
            Emit($"mov edx, [eax + {ViewMax}]");
            Emit($"cmp edx, [ecx + {ViewMax}]");
            Emit("je .done                ; where they were");
            Emit($"mov {edx}, {Q} [eax]");
            Label(".moved");
            Emit($"mov {Q} [ecx], {edx}");
            Emit($"mov edx, [eax + {ViewMax}]");
            Emit($"mov [ecx + {ViewMax}], edx");
            Emit($"mov edx, [eax + {ViewCount}]");
            Emit($"cmp edx, [ecx + {ViewCount}]");
            Emit("jae .done               ; it only grew: the method has as many as it was given");
            Emit($"mov [ecx + {ViewCount}], edx");
            Label(".done");
            Emit("pop edx");
            Emit("pop eax");
            Emit("ret");
        }

        /// <summary>
        /// Pushes where an array given to a method keeps its elements' address, how many and the most (whose
        /// address is in eax, and stays there), for the method to look there again: what a parameter was given
        /// for one passed on, and 0 for one of the method's own, which nothing it calls can add to. (A struct
        /// with an array that grows is an object, which stays where it is.)
        /// </summary>
        void PushViewSource(Expr array)
        {
            if (!bits32) return;
            if (array is NameExpr { Symbol: VariableSymbol { IsParameter: true } }) Emit($"push {Q} [eax + {ViewSource}]");
            else if (array is NameExpr { Symbol: VariableSymbol { IsLocal: true } }) Emit($"push {Q} 0");
            else Emit("push eax                ; where it says where they are");
        }

        void PushNoSource()
        {
            if (bits32) Emit($"push {Q} 0             ; (it can't move)");
        }
    }
}
