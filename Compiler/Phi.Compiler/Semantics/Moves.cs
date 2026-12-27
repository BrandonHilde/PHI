using Phi.Compiler.Libraries;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.Semantics
{
    /// <summary>
    /// Which arrays may move while a method runs. An array that grows is moved to a bigger place
    /// when it's full, and one that's given another (tree.kids is other;) has the copy's elements
    /// from then on. A method that was given the array as a parameter, or is going through its
    /// structs with while each, has where the elements were: after anything that may have moved
    /// them, it looks again (X86Generator's EmitLookAgain, IrBuilder's LookAgain).
    ///
    /// Only the kinds of array that some parameter or while each has matter, so each of those has a
    /// bit, and a method's Moves has the bits of what it, and all it calls, may move. What isn't
    /// the program's own code here (a compiled library's, assembly, the system, a method called
    /// through its address) may move any. An array of a method's own can't be moved by what the
    /// method calls, which can't name it.
    ///
    /// What a method is given can be inside an element of an array that grows, too: a struct in it
    /// (call spots:0.Split;), a struct's array with a size, a str field. It moves with the element, so
    /// a method that has one while its array may move (<see cref="VariableSymbol.Within"/>) is told
    /// where it is: the array, and how far into its elements. Then it can look again as well. A caller
    /// with nothing to tell, and one that doesn't know (the system), calls the method as any other. What
    /// calls a library's method isn't seen when the library is built, so it may give something inside any;
    /// and so may a compiled library that calls a method of the program's through its address, or one that the
    /// program compiles for it (the standard library's, or one made from a method that takes types): the
    /// library says which those are.
    /// </summary>
    public static class Moves
    {
        public const ulong Any = ulong.MaxValue;
        const int Most = 63;                // (the last bit is every kind after the first 63)

        [ThreadStatic] static List<(PhiType Element, bool Texts)>? kinds;
        [ThreadStatic] static Dictionary<StructSymbol, ulong>? structs;
        [ThreadStatic] static Dictionary<VariableSymbol, WhileEachStmt>? loops;

        /// <summary>The bit of an array's kind: what its elements are; 0 when nothing holds on to one.</summary>
        public static ulong Bit(PhiType array)
        {
            if (!array.Open) return 0;
            int at = kinds!.FindIndex(k => k.Element == array.Element && k.Texts == array.TextTable);
            return at < 0 ? 0 : 1UL << Math.Min(at, Most);
        }

        static void Held(PhiType array)
        {
            if (array.Open && Bit(array) == 0) kinds!.Add((array.Element, array.TextTable));
        }

        /// <summary>What a call of it may move.</summary>
        public static ulong Of(object? callee) => callee switch
        {
            null or VecMethod or BuiltinFunction { FloatInstruction: not null } => 0,
            MethodSymbol m => m.Moves,
            _ => Any,
        };

        /// <summary>What the calls and statements in some code may move.</summary>
        public static ulong In(IEnumerable<Node> nodes)
        {
            ulong moves = 0;
            foreach (Node n in nodes) moves |= Of(CalledBy(n)) | (n is Stmt s ? By(s) : 0);
            return moves;
        }

        /// <summary>What the arguments after one, and then what a method's address is worked out by, may move.</summary>
        public static ulong After(List<Expr> arguments, int argument, Expr? target = null) =>
            In(arguments.Skip(argument + 1).SelectMany(SyntaxWalker.Nodes)) | (target != null ? In(SyntaxWalker.Nodes(target)) : 0);

        /// <summary>What a node calls: a call by its name, or by nothing but it in parentheses, (Next) and (list.Count).</summary>
        public static object? CalledBy(Node n) => n switch
        {
            CallExpr c => c.Resolved,
            CallStmt c => c.Resolved,
            NameExpr { Call: CallExpr c } => c.Resolved,
            MemberExpr { Call: CallExpr c } => c.Resolved,
            _ => null,
        };

        /// <summary>What a statement may move itself (not by what it calls).</summary>
        public static ulong By(Stmt s) => s switch
        {
            AppendStmt a => Growing(a.Target),
            AppendArrayStmt a => Growing(a.Target),
            ArrayAssignStmt a => Growing(a.Target) | (a.Target.Type.Element.IsObject ? Inside(a.Target.Type.Element.Struct) : 0),
            ObjectAssignStmt { Kind: not ObjectAssignKind.Clear } o => Inside(o.Struct),
            _ => 0,
        };

        static ulong Growing(Expr array) => Binder.IsGrowingArray(array) ? Bit(array.Type) : 0;

        /// <summary>The arrays inside a struct's objects, which are given copies when an object is given another.</summary>
        static ulong Inside(StructSymbol? of)
        {
            if (of == null) return Any;
            if (structs!.TryGetValue(of, out ulong done)) return done;
            ulong moves = 0;
            var seen = new HashSet<StructSymbol> { of };
            var left = new Queue<StructSymbol>(seen);
            while (left.TryDequeue(out StructSymbol? s))
            {
                if (s.IsInterface) moves = Any;
                foreach (FieldSymbol f in s.Fields)
                {
                    moves |= Bit(f.Type);
                    PhiType t = f.Type.IsArray || f.Type.Open ? f.Type.Element : f.Type;
                    if (!t.IsPointer && t.Struct is StructSymbol inner && (t.IsObject || t.Kind == TypeKind.Struct) && seen.Add(inner)) left.Enqueue(inner);
                }
            }
            return structs[of] = moves;
        }

        /// <summary>
        /// The array that grows whose elements a place is among, which moves with them (the c of
        /// while each c in rows:i.cells: cells), or null when it's in none: then root is the
        /// variable it's in, if it is in one, which can be another while each's struct (row.fixed).
        /// </summary>
        static PhiType? Among(Expr? place, out VariableSymbol? root)
        {
            root = null;
            while (place is IndexExpr or MemberExpr)
            {
                Expr of = place is IndexExpr ix ? ix.Target : ((MemberExpr)place).Target;
                if (place is IndexExpr && of.Type.Open) return of.Type;
                if (of.Type.IsPointer) return null;
                place = of;
            }
            root = (place as NameExpr)?.Symbol switch
            {
                VariableSymbol v => v,
                FieldPathSymbol f => f.Root,
                PathSymbol p => p.Root,
                _ => null,
            };
            return null;
        }

        /// <summary>What moving moves a while each's struct, and the variable it's in when that's what moves it (see Among).</summary>
        public static ulong Through(Expr? place, out VariableSymbol? root)
        {
            ulong moves = Among(place, out root) is PhiType array ? Bit(array) : 0;
            // (in what a parameter is, or in an array one: with what that's inside of too)
            PlaceOf(place, out _, out VariableSymbol? parameter);
            return moves | (parameter?.Within ?? 0);
        }

        // ---------------------------------------------------------------- inside an element

        /// <summary>
        /// Whose element what's given for a parameter is inside of: an array that grows, or whatever one
        /// of the method's own parameters is (when it's that, or inside it). Neither when it's nowhere
        /// that moves: a variable, an object (which stays where it is), an array of the method's own.
        /// </summary>
        public static void PlaceOf(Expr? e, out Expr? array, out VariableSymbol? parameter)
        {
            array = null;
            parameter = null;
            if (e is PointerViewExpr view) e = view.Pointer;
            bool isPlace = e is AddrExpr { OfObject: false };
            if (e is AddrExpr addr)
            {
                // (addr p, of the variable itself, isn't what p holds)
                if (addr.CodeLabel != null || isPlace && addr.Operand is NameExpr { Symbol: VariableSymbol }) return;
                e = addr.Operand;
            }
            // (an array that grows, given whole, says where it is itself)
            else if (e == null || e.Type.Open && e is not NameExpr { Symbol: VariableSymbol { IsParameter: true } }) return;
            // what's given is where this is; or, for a number, a pointer or an object, what it holds: that's a place in an
            // element only when it's a parameter or a while each's struct, and never what an element or a field holds
            if (!isPlace && !(e.Type.IsArray || e.Type.IsInlineText || e.Type.IsStruct && !e.Type.IsObject)
                && e is not NameExpr { Call: null, Symbol: VariableSymbol }) return;
            while (true)
            {
                if (e is IndexExpr or MemberExpr { Call: null, OfRef: false })
                {
                    Expr of = e is IndexExpr ix ? ix.Target : ((MemberExpr)e).Target;
                    if (e is IndexExpr && of.Type.Open)
                    {
                        // (an object, and a text that grows, are on the heap: the array has where they are)
                        if (of.Type.TextTable || of.Type.Element.IsObject) return;
                        if (of is NameExpr { Symbol: VariableSymbol { IsParameter: true } given }) parameter = given;
                        else if (of is not NameExpr { Symbol: VariableSymbol { IsLocal: true } }) array = of;
                        return;
                    }
                    if (of is not NameExpr && (of.Type.IsPointer || of.Type.IsObject)) return;
                    e = of;
                    continue;
                }
                if (e is not NameExpr { Call: null } name) return;
                if (name.Symbol is not VariableSymbol && (e.Type.IsPointer || e.Type.IsObject || e.Type.Open)) return;
                VariableSymbol? v = name.Symbol switch
                {
                    VariableSymbol own => own,
                    SelfFieldSymbol f => f.Self,
                    PathSymbol { BaseOffset: 0, Hops.Count: 1 } p => p.Root,
                    _ => null,
                };
                if (v == null) return;
                if (loops!.TryGetValue(v, out WhileEachStmt? loop))
                {
                    // a while each's struct, where it is in its array
                    if (loop.Fetch != null || loop.Current == null || loop.Current.Type.IsObject) return;
                    e = loop.Current;
                    continue;
                }
                if (v.HoldsPlace) parameter = v;
                return;
            }
        }

        /// <summary>The kinds of array that move what's given when they do.</summary>
        public static ulong Within(Expr? e)
        {
            PlaceOf(e, out Expr? array, out VariableSymbol? parameter);
            if (array != null) return Bit(array.Type);
            if (parameter == null) return 0;
            // (an array parameter given whole says where its array is; an element of it is inside that)
            return parameter.Within | (Whole(e, parameter) ? 0 : Bit(parameter.Type));
        }

        /// <summary>Whether what's given is all of an array parameter, and not an element of it or something in one.</summary>
        public static bool Whole(Expr? e, VariableSymbol parameter) => e is NameExpr { Symbol: VariableSymbol v } && v == parameter;

        /// <summary>
        /// Whether a parameter of this type is told about: by its type alone, so that a call through an
        /// address, which doesn't know the method, tells what any method called there expects.
        /// </summary>
        public static bool Told(PhiType type, bool into) => into || type.Open || type.IsObject || type.IsPointer && !type.IsArray;

        /// <summary>Which of the things told is this parameter's.</summary>
        public static int ToldAt(MethodSymbol m, VariableSymbol p) => m.Parameters.TakeWhile(other => other != p).Count(other => Told(other.Type, other.TextRef));

        /// <summary>
        /// What a call has to say of where its arguments are, or null for nothing: which are inside an element of an
        /// array that may move while the method runs, or in a later argument. method is null for a call through an
        /// address, which says it of any it can.
        /// </summary>
        public static PlacesSaid? Say(List<Expr> arguments, List<(PhiType Type, bool Into)> takes, MethodSymbol? method, Expr? target)
        {
            PlacesSaid? said = null;
            int told = takes.Count(t => Told(t.Type, t.Into)), count = told, next = 0;
            for (int i = 0; i < takes.Count; i++)
            {
                bool can = Told(takes[i].Type, takes[i].Into);
                int record = can ? next++ : -1;
                // (a text that's in the element, copied by the method when it starts, is only looked at again before the call)
                if (i >= arguments.Count || !can && !(takes[i].Type.IsString && arguments[i].Type.IsInlineText)) continue;
                ulong within = Within(arguments[i]);
                if (within == 0) continue;
                bool tells = can && (method == null || method.IsApart || (within & method.Parameters[i].Within) != 0);
                bool again = (within & After(arguments, i, target)) != 0;
                if (!tells && !again) continue;
                said ??= new PlacesSaid();
                said.Tells |= tells;
                said.Places.Add(new PlaceSaid { Argument = i, Record = can ? record : count++, Given = arguments[i], Type = takes[i].Type, Into = takes[i].Into, Again = again });
            }
            if (said == null) return null;
            said.Count = count;
            if (said.Tells) said.Unsaid.AddRange(Enumerable.Range(0, told).Where(k => said.Places.All(s => s.Record != k)));
            return said;
        }

        static (object? Callee, List<Expr>? Arguments) CallOf(Node n) => n switch
        {
            CallExpr c => (c.Resolved, c.Arguments),
            CallStmt c => (c.Resolved, c.Arguments),
            NameExpr { Call: CallExpr c } => (c.Resolved, c.Arguments),
            MemberExpr { Call: CallExpr c } => (c.Resolved, c.Arguments),
            _ => (null, null),
        };

        /// <summary>Works out what each parameter may be inside of, from what every call gives.</summary>
        static void WorkOutPlaces(List<(MethodSymbol? Method, List<Node> Nodes)> bodies, HashSet<MethodSymbol> byAddress)
        {
            var given = new List<(VariableSymbol Parameter, Expr Value)>();
            var through = new List<(int At, Expr Value)>();
            foreach (var (_, nodes) in bodies)
                foreach (Node n in nodes)
                {
                    var (callee, arguments) = CallOf(n);
                    if (arguments == null || callee is not (MethodSymbol or PointerCall)) continue;
                    for (int i = 0; i < arguments.Count; i++)
                    {
                        PlaceOf(arguments[i], out Expr? array, out VariableSymbol? parameter);
                        if (array == null && parameter == null) continue;
                        if (array != null) Held(array.Type);
                        if (callee is PointerCall) through.Add((i, arguments[i]));
                        else if (callee is MethodSymbol m && i < m.Parameters.Count && m.Parameters[i].HoldsPlace) given.Add((m.Parameters[i], arguments[i]));
                    }
                }

            for (bool more = true; more;)
            {
                more = false;
                void Add(VariableSymbol p, Expr value)
                {
                    ulong now = p.Within | Within(value);
                    if (now == p.Within) return;
                    p.Within = now;
                    more = true;
                }
                foreach (var (p, value) in given) Add(p, value);
                foreach (var (at, value) in through)
                    foreach (MethodSymbol m in byAddress)
                        if (at < m.Parameters.Count && m.Parameters[at].HoldsPlace) Add(m.Parameters[at], value);
            }
        }

        /// <summary>The methods something has the address of: a method value, or an interface's.</summary>
        static HashSet<MethodSymbol> ByAddress(List<(MethodSymbol? Method, List<Node> Nodes)> bodies)
        {
            var found = new HashSet<MethodSymbol>();
            foreach (var (method, nodes) in bodies)
            {
                if (method?.Decl.Owner.ForStruct?.Symbol is StructSymbol s && s.Interfaces.Any(i => i.Decl.Methods.Any(m => m.Name == method.Decl.Name))) found.Add(method);
                foreach (Node n in nodes)
                    if (n is AddrExpr { Foreign: false, Method: MethodSymbol m }) found.Add(m);
            }
            return found;
        }

        /// <summary>Works them all out, once every method is bound.</summary>
        public static void WorkOut(IEnumerable<ClassDecl> classes, bool forLibrary = false, IReadOnlyCollection<CompiledTarget>? libraries = null)
        {
            kinds = new();
            structs = new();
            loops = new();
            var methods = classes.SelectMany(c => c.Methods).Where(m => m.Symbol != null).ToList();
            foreach (MethodDecl m in methods)
                foreach (VariableSymbol p in m.Symbol!.Parameters) Held(p.Type);

            var bodies = new List<(MethodSymbol? Method, List<Node> Nodes)>();
            foreach (ClassDecl c in classes)
            {
                foreach (MethodDecl m in c.Methods.Where(m => m.Symbol != null))
                    bodies.Add((m.Symbol, m.Body.SelectMany(SyntaxWalker.Nodes).Concat(m.Result != null ? SyntaxWalker.Nodes(m.Result) : Enumerable.Empty<Node>()).ToList()));
                bodies.Add((null, c.Body.SelectMany(SyntaxWalker.Nodes).ToList()));
            }
            foreach (var (_, nodes) in bodies)
                foreach (Node n in nodes)
                {
                    if (n is not WhileEachStmt { Current: Expr current, Fetch: null } each || current.Type.IsObject) continue;
                    if (Among(current, out _) is PhiType gone) Held(gone);
                    if (each.Element.Symbol != null) loops[each.Element.Symbol] = each;
                }
            foreach (var (method, nodes) in bodies)
                if (method != null) FindPlaces(method, nodes);
            var byAddress = ByAddress(bodies);
            var givenByLibraries = (libraries ?? Array.Empty<CompiledTarget>()).SelectMany(l => l.GivenPlaces).ToHashSet();
            if (forLibrary || libraries?.Count > 0)
                foreach (var (method, nodes) in bodies)
                {
                    if (method == null || method.IsApart) continue;
                    foreach (Node n in nodes)
                        if (n is Stmt s && Grown(s) is PhiType grown) Held(grown);
                    if (!forLibrary && !byAddress.Contains(method) && !givenByLibraries.Contains(method.Label)) continue;
                    foreach (VariableSymbol p in method.Parameters.Where(p => p.HoldsPlace)) p.Within = Any;
                }
            WorkOutPlaces(bodies, byAddress);

            // (none of a method's own arrays: nothing it was called by has one)
            var moves = new Dictionary<MethodSymbol, ulong>();
            var calls = new List<(MethodSymbol Caller, List<MethodSymbol> Called)>();
            foreach (var (method, nodes) in bodies)
            {
                if (method == null) continue;
                ulong own = 0;
                var called = new HashSet<MethodSymbol>();
                foreach (Node n in nodes)
                {
                    if (n is Stmt s && !OfItsOwn(s)) own |= By(s);
                    object? callee = CalledBy(n);
                    if (callee is MethodSymbol m) called.Add(m);
                    else own |= Of(callee);
                }
                moves[method] = method.IsApart ? Any : own;
                calls.Add((method, called.ToList()));
            }
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (caller, called) in calls)
                {
                    ulong now = moves[caller];
                    foreach (MethodSymbol m in called) now |= moves.TryGetValue(m, out ulong its) ? its : Any;
                    if (now == moves[caller]) continue;
                    moves[caller] = now;
                    more = true;
                }
            }
            foreach (var (method, its) in moves)
            {
                method.Moves = its;
                foreach (VariableSymbol p in method.Parameters)
                {
                    p.Within &= its;
                    if (p.Within != 0) method.TakesPlaces = true;
                }
            }
            if (forLibrary) FindGiven(bodies);
        }

        /// <summary>What a library gives something inside an element to, of what the program compiles (see CompiledTarget.GivenPlaces).</summary>
        static void FindGiven(List<(MethodSymbol? Method, List<Node> Nodes)> bodies)
        {
            foreach (var (method, nodes) in bodies)
            {
                if (method is { IsApart: true }) continue;
                foreach (Node n in nodes)
                {
                    if (n is AddrExpr { Foreign: false, Method: MethodSymbol taken } && taken.IsOutside && !taken.Decl.IsCompiled) taken.GivenPlaces = true;
                    var (callee, arguments) = CallOf(n);
                    if (callee is MethodSymbol { IsOutside: true } m && !m.Decl.IsCompiled && arguments!.Any(a => Within(a) != 0)) m.GivenPlaces = true;
                }
            }
        }

        /// <summary>
        /// The parameters that are where something of the caller's is. (Not a self the method gives another
        /// address, which is then what it says it is.)
        /// </summary>
        static void FindPlaces(MethodSymbol m, List<Node> nodes)
        {
            // (one built already looks again as it was built to)
            if (m.IsApart) return;
            foreach (VariableSymbol p in m.Parameters)
                p.HoldsPlace = p.TextRef || p.Type.Open || p.Type.IsObject && p.Ownership == Ownership.Borrowed && p.Type.Struct is { IsInterface: false };
            if (m.Decl.Owner.ForStruct == null || m.Parameters.Count == 0 || !m.Parameters[0].Type.IsPointer) return;
            VariableSymbol self = m.Parameters[0];
            self.HoldsPlace = !nodes.Any(n => n is AssignStmt { Target: NameExpr { Symbol: VariableSymbol set } } && set == self
                || n is CallStmt { ResultTarget: NameExpr { Symbol: VariableSymbol given } } && given == self
                || n is AddrExpr { OfObject: false, Operand: NameExpr { Symbol: VariableSymbol taken } } && taken == self);
        }

        /// <summary>The array a statement adds to or gives another, when it isn't the method's own.</summary>
        static PhiType? Grown(Stmt s) => OfItsOwn(s) ? null : s switch
        {
            AppendStmt a => a.Target.Type,
            AppendArrayStmt a => a.Target.Type,
            ArrayAssignStmt a => a.Target.Type,
            _ => null,
        };

        static bool OfItsOwn(Stmt s) => (s switch
        {
            AppendStmt a => a.Target,
            AppendArrayStmt a => a.Target,
            ArrayAssignStmt a => a.Target,
            _ => null,
        }) is NameExpr { Symbol: VariableSymbol { IsLocal: true, IsParameter: false, GrowingArray: true } };
    }

    /// <summary>One argument that's inside an element of an array that grows, and the record a call has for it.</summary>
    public sealed class PlaceSaid
    {
        public int Argument { get; init; }
        public int Record { get; init; }
        public Expr Given { get; init; } = null!;
        public PhiType Type { get; init; } = null!;

        /// <summary>It's given as where its text and room are (str s;).</summary>
        public bool Into { get; init; }

        /// <summary>A later argument may move it: what's given is looked at again just before the call.</summary>
        public bool Again { get; init; }

        /// <summary>The generator's: what was pushed up to it.</summary>
        public int Pushed { get; set; }
    }

    /// <summary>What a call says of where its arguments are (see <see cref="Moves.Say"/>): a record for each thing it can tell of, in its own frame.</summary>
    public sealed class PlacesSaid
    {
        /// <summary>Where the records are, and how many.</summary>
        public string Records { get; set; } = "";
        public int Count { get; set; }

        /// <summary>The method is told (else they're only for the call itself, to look again before it).</summary>
        public bool Tells { get; set; }

        /// <summary>The records that say nothing.</summary>
        public List<int> Unsaid { get; } = new();
        public List<PlaceSaid> Places { get; } = new();

        public PlaceSaid? Of(int argument) => Places.FirstOrDefault(s => s.Argument == argument);
    }
}
