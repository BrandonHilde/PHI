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
                foreach (VariableSymbol p in currentMethod.Parameters.Where(p => (p.Within & moves) != 0)) EmitInsideAgain(p);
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
        void EmitGivenAgain(List<(int Argument, int Pushed, PhiType Type)> views, List<Expr> arguments, int pushed, PlacesSaid? said, Expr? target = null)
        {
            if (!bits32) return;
            if (said != null)
                foreach (PlaceSaid s in said.Places.Where(s => s.Again)) EmitGivenInsideAgain(said, s, pushed - s.Pushed);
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

        // ---------------------------------------------------------------- inside an element
        //
        // What a call gives that's inside an element of an array that grows (see Moves): the call has a
        // record for each thing it could tell of (Moves.Told), in its own frame: where the array keeps
        // where its elements are (0: nothing to say), how far into them this is, and the size of one. A
        // method that needs them has a second entry, just after an instruction that says there are none
        // (ToldNothing), which every other call of it starts at: there, ecx is where the records are.

        /// <summary>and ecx, 0, in a form nothing else is written in: a call through an address knows by it a method that has the second entry.</summary>
        const string ToldNothing = "db 0x83, 0xE1, 0x00     ; (called with nothing said of where what it's given is)";
        const int ToldNothingBytes = 0x00E183;

        int RecordSize => 3 * Slot;

        /// <summary>Where this method keeps what it was told: the address of its caller's records, or 0.</summary>
        string? toldHome;
        bool usesInside;

        /// <summary>Which of a call's arguments it says the place of, or null for none (method: null for a call through an address).</summary>
        PlacesSaid? SayPlaces(List<Expr> arguments, List<(PhiType Type, bool Into)> takes, MethodSymbol? method, Expr? target = null)
        {
            if (!bits32 || Moves.Say(arguments, takes, method, target) is not PlacesSaid said) return null;
            said.Records = AllocTemp(RecordSize * said.Count);
            foreach (int k in said.Unsaid) Emit($"mov {Q} [{said.Records} + {RecordSize * k}], 0");
            return said;
        }

        /// <summary>An argument has just been pushed: where it is, when the call says so.</summary>
        void EmitPlaceSaid(PlacesSaid? said, int argument, int pushed)
        {
            if (said?.Of(argument) is not PlaceSaid s) return;
            s.Pushed = pushed;
            string record = $"{said!.Records} + {RecordSize * s.Record}", eax = R("eax"), ecx = R("ecx");
            void Given()
            {
                Emit($"mov {ecx}, {Q} [esp]");
                if (s.Into) Emit($"mov {ecx}, {Q} [ecx]");
            }
            // eax = where the array keeps where its elements are
            void InArray(PhiType array, Action elements)
            {
                Emit($"mov {Q} [{record}], {eax}   ; inside an element of what's there");
                Given();
                elements();
                Emit($"mov {Q} [{record} + {Slot}], {ecx}   ; this far into them");
                Emit($"mov {Q} [{record} + {2 * Slot}], {array.Element.ElementSize}");
            }
            Moves.PlaceOf(s.Given, out Expr? array, out VariableSymbol? p);
            if (array != null)
            {
                EmitViewAddress(array);
                InArray(array.Type, () => Emit($"sub {ecx}, {Q} [eax]"));
                return;
            }
            string done = NewLabel("said");
            if (p!.Type.Open)
            {
                string inside = NewLabel("inside");
                Emit($"mov {eax}, {Q} [{p.Label} + {ViewSource}]");
                Emit($"test {eax}, {eax}");
                Emit($"jz {inside}");
                // (given whole, its view says it)
                if (Moves.Whole(s.Given, p)) Emit($"mov {Q} [{record}], 0");
                else InArray(p.Type, () => Emit($"sub {ecx}, {Q} [{p.Label}]"));
                Emit($"jmp {done}");
                Label(inside);
            }
            if (p.Within == 0) Emit($"mov {Q} [{record}], 0");
            else
            {
                // what this method was told of the parameter, and how far into that this is
                int told = RecordSize * Moves.ToldAt(currentMethod!, p);
                string some = NewLabel("told");
                Emit($"mov {eax}, {Q} [{toldHome}]");
                Emit($"test {eax}, {eax}");
                Emit($"jnz {some}");
                Emit($"mov {Q} [{record}], {eax}");
                Emit($"jmp {done}");
                Label(some);
                Emit($"mov {ecx}, {Q} [eax + {told}]");
                Emit($"mov {Q} [{record}], {ecx}   ; what {p.Name} is inside of");
                Emit($"mov {ecx}, {Q} [eax + {told + 2 * Slot}]");
                Emit($"mov {Q} [{record} + {2 * Slot}], {ecx}");
                Emit($"mov {eax}, {Q} [eax + {told + Slot}]");
                Given();
                Emit($"add {eax}, {ecx}");
                Emit($"mov {ecx}, {Q} [{p.Label}]");
                if (p.TextRef) Emit($"mov {ecx}, {Q} [ecx]");
                Emit($"sub {eax}, {ecx}");
                Emit($"mov {Q} [{record} + {Slot}], {eax}");
            }
            Label(done);
        }

        /// <summary>The call itself: at the method's second entry when it's told something (method null: through the address in eax).</summary>
        void EmitToldCall(PlacesSaid? said, MethodSymbol? method)
        {
            if (said is { Tells: true })
            {
                if (method is { IsApart: true })
                {
                    LoadAddress("eax", method.Label);
                    method = null;
                }
                if (method == null)
                {
                    string plain = NewLabel("untold");
                    Emit($"test {R("eax")}, {R("eax")}");
                    Emit($"jz {plain}");
                    Emit("mov edx, [eax]");
                    Emit("and edx, 0xFFFFFF");
                    Emit($"cmp edx, 0x{ToldNothingBytes:X6}");
                    Emit($"jne {plain}              ; (a method that needn't be told)");
                    Emit($"add {R("eax")}, 3");
                    Label(plain);
                }
                LoadAddress("ecx", said.Records);
            }
            if (method != null) Emit($"call {(said is { Tells: true } ? method.PlacesLabel : method.Label)}");
            else Emit(bits64 ? "call rax" : bits32 ? "call eax" : "call ax");
        }

        /// <summary>Before a call: what was pushed for an argument that's inside an element, where it is now. Keeps eax.</summary>
        void EmitGivenInsideAgain(PlacesSaid said, PlaceSaid s, int at)
        {
            string still = NewLabel("still");
            LoadAddress("ecx", $"{said.Records} + {RecordSize * s.Record}");
            EmitInsideNow("it");
            Emit($"jz {still}");
            if (s.Into)
            {
                Emit($"mov {R("edx")}, {Q} [esp + {at}]");
                Emit($"mov {Q} [edx], {R("ecx")}");
            }
            else Emit($"mov {Q} [esp + {at}], {R("ecx")}");
            if (s.Type.Open) EmitNoneLeft($"esp + {at}", still);
            Label(still);
        }

        /// <summary>After what may have moved it: where a parameter that's inside an element is now. Keeps eax and edx.</summary>
        void EmitInsideAgain(VariableSymbol p)
        {
            string still = NewLabel("still");
            int told = RecordSize * Moves.ToldAt(currentMethod!, p);
            Emit($"mov {R("ecx")}, {Q} [{toldHome}]");
            Emit($"test {R("ecx")}, {R("ecx")}");
            Emit($"jz {still}");
            if (told != 0) Emit($"add {R("ecx")}, {told}");
            EmitInsideNow(p.Name);
            Emit($"jz {still}");
            if (p.TextRef)
            {
                Emit("push eax");
                Emit($"mov {R("eax")}, {Q} [{p.Label}]");
                Emit($"mov {Q} [eax], {R("ecx")}");
                Emit("pop eax");
            }
            else Emit($"mov {Q} [{p.Label}], {R("ecx")}");
            if (p.Type.Open) EmitNoneLeft(p.Label, still);
            Label(still);
        }

        /// <summary>An array in an element that isn't there any more (ecx is 0) has none.</summary>
        void EmitNoneLeft(string view, string on)
        {
            Emit($"test {R("ecx")}, {R("ecx")}");
            Emit($"jnz {on}");
            Emit($"mov dword [{view} + {ViewCount}], 0");
            Emit($"mov dword [{view} + {ViewMax}], 0");
        }

        void EmitInsideNow(string name)
        {
            usesInside = true;
            Emit($"call phi_inside_now     ; {name} may have moved");
        }

        /// <summary>
        /// phi_inside_now: ecx = a record; gives in ecx where that is now (0 when its element is past the room of
        /// what the array was given instead: using it is an error), and ZF for a record that says nothing. Changes
        /// ecx alone.
        /// </summary>
        void EmitInsideRoutine()
        {
            if (!usesInside) return;
            string eax = R("eax"), ecx = R("ecx"), edx = R("edx");
            Line("");
            Comment("where something inside an array's element is now: ecx = its record");
            Label("phi_inside_now");
            Emit("push eax");
            Emit("push edx");
            Emit($"mov {eax}, {Q} [ecx]      ; where the array keeps where its elements are");
            Emit($"test {eax}, {eax}");
            Emit("jz .done");
            Emit($"mov edx, [eax + {ViewMax}]");
            Emit($"imul {edx}, {Q} [ecx + {2 * Slot}]");
            Emit($"mov {ecx}, {Q} [ecx + {Slot}]   ; how far into them it is");
            Emit($"cmp {ecx}, {edx}");
            Emit("jb .there");
            Emit($"xor {ecx}, {ecx}");
            Emit("jmp .now");
            Label(".there");
            Emit($"add {ecx}, {Q} [eax]");
            Label(".now");
            Emit("test esp, esp");
            Label(".done");
            Emit("pop edx");
            Emit("pop eax");
            Emit("ret");
        }

        /// <summary>phi_look_again: ecx = a view; eax and edx, a call's result, are kept.</summary>
        void EmitLookAgainRoutine()
        {
            EmitInsideRoutine();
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
