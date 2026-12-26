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
    /// </summary>
    public static class Moves
    {
        public const ulong Any = ulong.MaxValue;
        const int Most = 63;                // (the last bit is every kind after the first 63)

        [ThreadStatic] static List<(PhiType Element, bool Texts)>? kinds;
        [ThreadStatic] static Dictionary<StructSymbol, ulong>? structs;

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
        static object? CalledBy(Node n) => n switch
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
        public static ulong Through(Expr? place, out VariableSymbol? root) => Among(place, out root) is PhiType array ? Bit(array) : 0;

        /// <summary>Works them all out, once every method is bound.</summary>
        public static void WorkOut(IEnumerable<ClassDecl> classes)
        {
            kinds = new();
            structs = new();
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
                    if (n is WhileEachStmt { Current: Expr current, Fetch: null } && !current.Type.IsObject && Among(current, out _) is PhiType gone) Held(gone);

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
                moves[method] = method.IsOutside || method.Decl.IsCompiled ? Any : own;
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
            foreach (var (method, its) in moves) method.Moves = its;
        }

        static bool OfItsOwn(Stmt s) => (s switch
        {
            AppendStmt a => a.Target,
            AppendArrayStmt a => a.Target,
            ArrayAssignStmt a => a.Target,
            _ => null,
        }) is NameExpr { Symbol: VariableSymbol { IsLocal: true, IsParameter: false, GrowingArray: true } };
    }
}
