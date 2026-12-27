using Phi.Compiler.Libraries;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.Semantics
{
    /// <summary>
    /// Which objects are kept while a method has them. A method that's given an object, or something
    /// in one (a struct, an array, a text), has where it is; so have a while each that goes through
    /// objects, and an if or a when that found which struct one is. What it calls can let go of that
    /// object (top is empty; list.len is 0; top takes other;), and its memory was given back while
    /// the method still read it, and wrote in it.
    ///
    /// So the object is lent: its block on the heap is marked before the call (Heap.Lend), and
    /// letting go of a marked one only says that it's gone (Heap.Gone, which each struct's free
    /// routine asks first): no variable has it any more, and a ref to it knows. After the call the
    /// mark goes (Heap.Back), and an object that was let go of meanwhile is freed then. It's what a C#
    /// program sees: an object is there for as long as something has it.
    ///
    /// Only where it can happen: this works out which structs' objects each method may free, itself or by
    /// what it calls, and a call that can't free what it's given is as it always was. What keeps the
    /// object is a variable of the method's own (<see cref="VariableSymbol.KeepsObject"/>), which the
    /// end of the method, or an error on its way past, gives back as it does the method's own objects.
    /// </summary>
    public sealed class Lends
    {
        const ulong Any = ulong.MaxValue;
        const int Most = 63;                // (the last bit is every struct after the first 63)

        readonly bool forLibrary;
        readonly Func<ClassDecl, MethodSymbol?, Node, PhiType, VariableSymbol> declare;
        readonly Action<ClassDecl, MethodSymbol?, Expr, Expr> settle;
        readonly List<(ClassDecl Class, MethodSymbol? Method, List<Node> Nodes)> bodies = new();
        readonly List<StructSymbol> kinds = new();              // the structs with an object that something has hold of: a bit each
        readonly Dictionary<StructSymbol, ulong> withIt = new();
        readonly HashSet<VariableSymbol> found = new();         // a while each's, or an if's or a when's
        readonly HashSet<MethodSymbol> byAddress = new();
        readonly Dictionary<MethodSymbol, ulong> frees = new(); // what each method may free
        ulong handedOn;
        ulong theirs;                                           // what a compiled library's own code may free
        ClassDecl? inClass;
        MethodSymbol? method;

        Lends(bool forLibrary, Func<ClassDecl, MethodSymbol?, Node, PhiType, VariableSymbol> declare, Action<ClassDecl, MethodSymbol?, Expr, Expr> settle)
        {
            this.forLibrary = forLibrary;
            this.declare = declare;
            this.settle = settle;
        }

        /// <summary>
        /// Works it out for a whole program, once every method is bound, and puts in what keeps the objects.
        /// declare makes a variable of a method's own (or a class's), and settle works out before an argument
        /// what in it calls something. Gives whether anything's lent.
        /// </summary>
        public static bool WorkOut(IEnumerable<ClassDecl> classes, IEnumerable<StructSymbol> structs, bool forLibrary, bool usesLibraries,
                                   Func<ClassDecl, MethodSymbol?, Node, PhiType, VariableSymbol> declare, Action<ClassDecl, MethodSymbol?, Expr, Expr> settle)
        {
            var lends = new Lends(forLibrary, declare, settle);
            foreach (ClassDecl c in classes)
            {
                foreach (MethodDecl m in c.Methods.Where(m => m.Symbol != null))
                    lends.bodies.Add((c, m.Symbol, m.Body.SelectMany(SyntaxWalker.Nodes).Concat(m.Result != null ? SyntaxWalker.Nodes(m.Result) : Enumerable.Empty<Node>()).ToList()));
                lends.bodies.Add((c, null, c.Body.SelectMany(SyntaxWalker.Nodes).ToList()));
            }
            // (a library's code may be given any of its objects, or an interface's, by a program that lends them; and
            // it lends a program its own)
            foreach (StructSymbol s in structs)
            {
                if (forLibrary || usesLibraries && (IsCompiled(s) || s.Typed)) s.IsLent = true;
            }
            lends.FindHeld();
            if (lends.kinds.Count > 0)
            {
                foreach (StructSymbol s in structs.Where(IsCompiled)) lends.theirs |= lends.With(s);
                lends.FindFreed();
                lends.Keep();
            }
            return forLibrary || usesLibraries || structs.Any(s => s.IsLent);
        }

        // ---------------------------------------------------------------- what may be freed

        static bool IsCompiled(StructSymbol s) => s.Decl?.File.Compiled != null;

        /// <summary>The bits that freeing an object of this struct sets: its own, and those of the interfaces it has (or, for an interface, of the structs that have it).</summary>
        ulong Bits(StructSymbol s)
        {
            ulong bits = 0;
            for (int k = 0; k < kinds.Count; k++)
                if (kinds[k] == s || kinds[k].IsInterface && kinds[k].Members.Contains(s) || s.IsInterface && s.Members.Contains(kinds[k])) bits |= 1UL << Math.Min(k, Most);
            return bits;
        }

        /// <summary>Whether an object of this struct is among what may be freed.</summary>
        bool Has(ulong freed, PhiType type) => (freed & 1UL << Math.Min(kinds.IndexOf(type.Struct!), Most)) != 0;

        /// <summary>What goes when one of this struct's objects does: it, and what it owns.</summary>
        ulong With(StructSymbol of)
        {
            if (withIt.TryGetValue(of, out ulong known)) return known;
            ulong bits = 0;
            var all = new HashSet<StructSymbol>();
            var left = new Queue<StructSymbol>();
            void Add(StructSymbol s)
            {
                if (all.Add(s)) left.Enqueue(s);
                foreach (StructSymbol member in s.Members) if (all.Add(member)) left.Enqueue(member);
            }
            void Within(StructSymbol s)
            {
                foreach (FieldSymbol f in s.Fields)
                {
                    PhiType t = f.Type.IsArray || f.Type.Open ? f.Type.Element : f.Type;
                    if (t.IsPointer || t.Struct == null) continue;
                    if (t.IsObject) Add(t.Struct);
                    else if (t.Kind == TypeKind.Struct) Within(t.Struct);
                }
            }
            Add(of);
            while (left.TryDequeue(out StructSymbol? s))
            {
                bits |= Bits(s);
                Within(s);
            }
            return withIt[of] = bits;
        }

        /// <summary>The struct of what a place holds, when freeing that frees objects: an object, an array of them, a struct that owns some.</summary>
        static StructSymbol? Held(PhiType t)
        {
            if (t.IsArray || t.Open) t = t.Element;
            return !t.IsPointer && t.Struct is StructSymbol s && (t.IsObject || t.Kind == TypeKind.Struct && s.OwnsObjects) ? s : null;
        }

        /// <summary>A place in a variable of the method's own: nothing it was called by can have what's there, unless it was handed on to it.</summary>
        bool IsOwn(Expr? place)
        {
            while (true)
            {
                VariableSymbol v;
                switch (place)
                {
                    case IndexExpr ix when !ix.Target.Type.IsPointer: place = ix.Target; continue;
                    case MemberExpr { Call: null, OfRef: false } m when !m.Target.Type.IsPointer: place = m.Target; continue;
                    case NameExpr { Call: null, Symbol: VariableSymbol own }: v = own; break;
                    case NameExpr { Call: null, Symbol: FieldPathSymbol f }: v = f.Root; break;
                    case NameExpr { Call: null, Symbol: PathSymbol p }: v = p.Root; break;
                    default: return false;
                }
                return v is { IsLocal: true, IsParameter: false, Ownership: Ownership.Owned or Ownership.None } && !v.Type.IsPointer && !found.Contains(v);
            }
        }

        /// <summary>What a place lets go of when it's given another object, or emptied.</summary>
        ulong LetGo(Expr place) => Held(place.Type) is not StructSymbol s ? 0 : IsOwn(place) ? With(s) & handedOn : With(s);

        /// <summary>What a node frees itself (not by what it calls).</summary>
        ulong By(Node n) => n switch
        {
            ObjectAssignStmt o => LetGo(o.Target),
            TakesStmt t => LetGo(t.Target),
            ArrayAssignStmt a => LetGo(a.Target),
            SetLengthStmt l => LetGo(l.Array),
            AssignStmt { Op: AssignOp.Set } a => LetGo(a.Target),
            CallStmt { ResultTarget: Expr target } => LetGo(target),
            FreeStmt { Pointer.Type: { IsPointer: true, Pointee.Struct: StructSymbol s } } => With(s),
            // (its own, which go at its end or when it's declared again)
            VarDecl { Symbol: VariableSymbol { IsLocal: true, IsParameter: false } v } when !found.Contains(v) && Held(v.Type) is StructSymbol s => With(s) & handedOn,
            _ => 0,
        };

        static (object? Callee, List<Expr>? Arguments) CallOf(Node n) => n switch
        {
            CallExpr c => (c.Resolved, c.Arguments),
            CallStmt c => (c.Resolved, c.Arguments),
            NameExpr { Call: CallExpr c } => (c.Resolved, c.Arguments),
            MemberExpr { Call: CallExpr c } => (c.Resolved, c.Arguments),
            _ => (null, null),
        };

        /// <summary>The methods a call may be of. (A compiled library's can call back any the program gave it.)</summary>
        IEnumerable<MethodSymbol> Called(object? callee) => callee switch
        {
            MethodSymbol { Decl.IsCompiled: true } => byAddress,
            MethodSymbol m => new[] { m },
            PointerCall or OutsideFunctionDecl or SysCallDecl => byAddress,
            _ => Enumerable.Empty<MethodSymbol>(),
        };

        /// <summary>What some nodes free, themselves and by what they call.</summary>
        ulong In(IEnumerable<Node> nodes)
        {
            ulong all = 0;
            foreach (Node n in nodes) all |= By(n) | Of(CallOf(n).Callee);
            return all;
        }

        ulong Of(object? callee)
        {
            ulong all = callee switch
            {
                MethodSymbol { Decl.IsCompiled: true } => theirs,
                PointerCall when forLibrary => Any,
                _ => 0,
            };
            foreach (MethodSymbol m in Called(callee)) all |= frees.TryGetValue(m, out ulong its) ? its : Any;
            return all;
        }

        /// <summary>Which structs have an object that a call is given, or that a loop, an if or a when has found.</summary>
        void FindHeld()
        {
            void Hold(PhiType type)
            {
                if (!kinds.Contains(type.Struct!)) kinds.Add(type.Struct!);
            }
            foreach (var (_, _, nodes) in bodies)
                foreach (Node n in nodes)
                {
                    if (n is VarDecl { Narrows: not null, Symbol: VariableSymbol { Type.IsObject: true } v })
                    {
                        found.Add(v);
                        Hold(v.Type);
                    }
                    if (n is WhileEachStmt { Element.Symbol: VariableSymbol each } loop)
                    {
                        found.Add(each);
                        if (GoneThrough(loop) is var (type, _)) Hold(type);
                    }
                }
            foreach (var (_, m, nodes) in bodies)
            {
                if (m is { IsApart: true }) continue;
                foreach (Node n in nodes)
                    foreach (var (_, type, _) in Given(n)) Hold(type);
            }
        }

        void FindFreed()
        {
            foreach (var (_, m, nodes) in bodies)
            {
                if (m?.Decl.Owner.ForStruct?.Symbol is StructSymbol s && s.Interfaces.Any(i => i.Decl.Methods.Any(its => its.Name == m.Decl.Name))) byAddress.Add(m);
                foreach (Node n in nodes)
                    if (n is AddrExpr { Method: MethodSymbol taken }) byAddress.Add(taken);
            }
            // objects that go from where they were to another place (takes, or a parameter that takes them): one a
            // method's own variable frees can then be an older one, which something else still has
            void HandOn(Expr from)
            {
                if (!IsOwn(from) && Held(from.Type) is StructSymbol s) handedOn |= With(s);
            }
            foreach (var (_, _, nodes) in bodies)
                foreach (Node n in nodes)
                {
                    if (n is TakesStmt t) HandOn(t.Source);
                    var (callee, arguments) = CallOf(n);
                    if (callee is MethodSymbol m)
                        for (int i = 0; i < arguments!.Count && i < m.Parameters.Count; i++)
                            if (m.Parameters[i].Ownership == Ownership.Owned) HandOn(arguments[i]);
                }

            var calls = new List<(MethodSymbol Caller, List<object> Called)>();
            foreach (var (_, m, nodes) in bodies)
            {
                if (m == null) continue;
                ulong its = 0;
                // (one given an object to keep frees it)
                foreach (VariableSymbol p in m.Parameters)
                    if (p.Ownership == Ownership.Owned && Held(p.Type) is StructSymbol s) its |= With(s);
                foreach (Node n in nodes) its |= By(n);
                frees[m] = its;
                calls.Add((m, nodes.Select(n => CallOf(n).Callee).OfType<object>().Distinct().ToList()));
            }
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (caller, called) in calls)
                {
                    ulong now = frees[caller];
                    foreach (object callee in called) now |= Of(callee);
                    if (now == frees[caller]) continue;
                    frees[caller] = now;
                    more = true;
                }
            }
        }

        // ---------------------------------------------------------------- what's lent

        /// <summary>What a value that is an object is an object of, or null for any other.</summary>
        static PhiType? ObjectType(Expr e) =>
            e.Type.IsObject ? e.Type
            // (r.Live, where the object a ref refers to is)
            : e is MemberExpr { OfRef: true, Type: { IsPointer: true, Pointee.Struct: StructSymbol s } } ? PhiType.ObjectOf(s) : null;

        /// <summary>
        /// The object something given is, or is in: its type, and how it's reached, or null for
        /// what's given itself. Null for none that a call can free: one in a variable of the method's own, a
        /// parameter (whoever called the method has lent it), and what a while each, an if or a when found, which
        /// they keep.
        /// </summary>
        (PhiType Type, Expr? Object)? ObjectOf(Expr? e)
        {
            if (e is PointerViewExpr view) e = view.Pointer;
            bool isPlace = e is AddrExpr { OfObject: false };
            if (e is AddrExpr addr)
            {
                if (addr.CodeLabel != null || addr.Method != null) return null;
                e = addr.Operand;
            }
            if (e == null) return null;
            Expr given = e;
            PhiType? its = isPlace ? null : ObjectType(e);
            if (!isPlace && its == null && !(e.Type.Open || e.Type.IsArray || e.Type.IsInlineText || e.Type.IsHeapText || e.Type.IsStruct)) return null;
            while (true)
            {
                if (its != null)
                {
                    bool can = e switch
                    {
                        NameExpr { Call: null, Symbol: VariableSymbol v } => !v.IsLocal && !found.Contains(v),
                        NameExpr { Call: null } or IndexExpr or MemberExpr { Call: null } or MemberExpr { OfRef: true } => true,
                        _ => false,
                    };
                    return can ? (its, e == given ? null : e) : null;
                }
                if (e is IndexExpr or MemberExpr { Call: null, OfRef: false })
                {
                    Expr of = e is IndexExpr ix ? ix.Target : ((MemberExpr)e).Target;
                    its = ObjectType(of);
                    if (its == null && of.Type.IsPointer) return null;
                    e = of;
                    continue;
                }
                return e is NameExpr { Call: null, Symbol: PathSymbol path } ? InPath(path, e.Span) : null;
            }
        }

        /// <summary>The object the last field of a.next.value is in: a.next.</summary>
        (PhiType Type, Expr? Object)? InPath(PathSymbol path, Span span)
        {
            // (of an object, or through self: from its own fields; of a struct kept in place, from where that is)
            bool through = path.Root.Type.IsObject || path.Root.Type.IsPointer;
            if (through && path.Hops.Count == 1)
            {
                // (through a pointer: memory the program looks after itself)
                if (path.Root.IsLocal || found.Contains(path.Root) || !path.Root.Type.IsObject) return null;
                return (path.Root.Type, new NameExpr { Name = path.Root.Name, Symbol = path.Root, Type = path.Root.Type, Span = span });
            }
            StructSymbol? s = path.Root.Type.IsPointer ? path.Root.Type.Pointee.Struct : path.Root.Type.Struct;
            PhiType? type = null;
            foreach (int offset in through ? path.Hops.SkipLast(1) : path.Hops.SkipLast(1).Prepend(path.BaseOffset))
            {
                type = ObjectAt(s, offset);
                if (type == null) return null;
                s = type.Struct;
            }
            Symbol symbol = path.Hops.Count == 1
                ? new FieldPathSymbol { Name = path.Name, Root = path.Root, Offset = path.BaseOffset, Type = type! }
                : new PathSymbol { Name = path.Name, Root = path.Root, BaseOffset = path.BaseOffset, Hops = path.Hops.SkipLast(1).ToList(), Type = type! };
            return (type!, new NameExpr { Name = path.Name, Symbol = symbol, Type = type!, Span = span });
        }

        static PhiType? ObjectAt(StructSymbol? s, int offset)
        {
            foreach (FieldSymbol f in s?.Fields ?? new())
            {
                if (f.Type.IsObject && f.Offset == offset) return f.Type;
                if (f.Type.IsStruct && !f.Type.IsObject && !f.Type.IsArray && offset >= f.Offset && offset < f.Offset + f.Type.Struct!.Size)
                    return ObjectAt(f.Type.Struct, offset - f.Offset);
            }
            return null;
        }

        VariableSymbol Keeper(Node at, PhiType type)
        {
            VariableSymbol slot = declare(inClass!, method, at, type);
            slot.Type = type;
            slot.Ownership = Ownership.Owned;
            slot.KeepsObject = true;
            type.Struct!.IsLent = true;
            foreach (StructSymbol member in type.Struct.Members) member.IsLent = true;
            return slot;
        }

        void Keep()
        {
            foreach (var (c, m, nodes) in bodies)
            {
                // (one built already, or that the program builds, lends what it does there)
                if (m is { IsApart: true }) continue;
                inClass = c;
                method = m;
                foreach (Node n in nodes) LendTo(n);
                KeepFound(m?.Decl.Body ?? c.Body, new List<VariableSymbol>());
            }
        }

        /// <summary>What a call is given that's an object something else has, or is in one, where the method doesn't keep a copy: which argument, the object's type, and how it's reached.</summary>
        IEnumerable<(int Argument, PhiType Type, Expr? Object)> Given(Node n)
        {
            var (callee, arguments) = CallOf(n);
            if (callee is not (MethodSymbol or PointerCall) || arguments == null) yield break;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (callee is MethodSymbol m)
                {
                    if (i >= m.Parameters.Count || m.Parameters[i].Ownership == Ownership.Owned || !Moves.Told(m.Parameters[i].Type, m.Parameters[i].TextRef)) continue;
                }
                else if (callee is PointerCall p && (i >= p.Signature.Parameters.Count || !Moves.Told(p.Signature.Parameters[i], p.Signature.Into[i]))) continue;
                if (ObjectOf(arguments[i]) is var (type, its)) yield return (i, type, its);
            }
        }

        /// <summary>A call: what it's given that it may free (or a later argument may) is lent to it.</summary>
        void LendTo(Node n)
        {
            foreach (var (i, type, its) in Given(n))
            {
                var (callee, arguments) = CallOf(n);
                ulong freed = Of(callee) | In(arguments!.Skip(i + 1).SelectMany(SyntaxWalker.Nodes));
                if (callee is PointerCall through) freed |= In(SyntaxWalker.Nodes(through.Target));
                if (!Has(freed, type)) continue;
                // (it's read again, so an index in it that calls something is worked out before, once)
                if (its != null && arguments![i] is AddrExpr given) settle(inClass!, method, given, given.Operand);
                arguments![i].Lent = new LentObject { Slot = Keeper(arguments[i], type), Object = its };
            }
        }

        /// <summary>The object a while each is at, or the one that has the array of structs it goes through.</summary>
        (PhiType Type, Expr? Object)? GoneThrough(WhileEachStmt each)
        {
            if (each is not { Fetch: null, Current: Expr current, Element.Symbol: VariableSymbol v }) return null;
            return current.Type.IsObject
                ? (v.Type, new NameExpr { Name = v.Name, Symbol = v, Type = v.Type, Span = each.Element.Span })
                : ObjectOf(new AddrExpr { Operand = current, Span = current.Span });
        }

        /// <summary>
        /// What a while each goes through, or an if or a when found, is kept for as long as it has it. slots: those kept
        /// that a break or a continue here would leave behind.
        /// </summary>
        void KeepFound(List<Stmt> list, List<VariableSymbol> slots)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Stmt s = list[i];
                switch (s)
                {
                    case BreakStmt or ContinueStmt:
                        foreach (VariableSymbol slot in slots) list.Insert(i++, new KeepStmt { Slot = slot, Span = s.Span });
                        break;

                    case VarDecl { Narrows: not null, Symbol: VariableSymbol { Type.IsObject: true } v } d:
                    {
                        if (!Has(In(list.Skip(i + 1).SelectMany(SyntaxWalker.Nodes)), v.Type)) break;
                        VariableSymbol slot = Keeper(d, v.Type);
                        list.Insert(++i, new KeepStmt { Slot = slot, Object = new NameExpr { Name = v.Name, Symbol = v, Type = v.Type, Span = d.Span }, Span = d.Span });
                        list.Add(new KeepStmt { Slot = slot, Span = d.Span });
                        slots = slots.Append(slot).ToList();
                        break;
                    }

                    case WhileEachStmt each:
                    {
                        // (one an if list has x when ... finds is x for the rest of the if)
                        var nodes = each.Body.Concat(each.Finds ? list.Skip(i + 1) : Enumerable.Empty<Stmt>()).SelectMany(SyntaxWalker.Nodes);
                        if (GoneThrough(each) is not var (type, place) || !Has(In(nodes), type))
                        {
                            KeepFound(each.Body, new());
                            break;
                        }
                        VariableSymbol slot = Keeper(each, type);
                        KeepFound(each.Body, new());
                        each.Body.Insert(0, new KeepStmt { Slot = slot, Object = place, Span = each.Span });
                        var last = new KeepStmt { Slot = slot, Span = each.Span };
                        if (each.Finds)
                        {
                            list.Add(last);
                            slots = slots.Append(slot).ToList();
                        }
                        else list.Insert(++i, last);
                        break;
                    }

                    case WhileStmt w:
                        KeepFound(w.Body, new());
                        break;

                    case IfStmt f:
                        KeepFound(f.Then, slots);
                        if (f.Else != null) KeepFound(f.Else, slots);
                        // (an error came past the end of the call that was lent it; the err is the first there)
                        if (f.Condition is ThrowsExpr)
                            f.Then.InsertRange(f.Then.Count > 0 && f.Then[0] is VarDecl ? 1 : 0, SyntaxWalker.Nodes(f.Condition).SelectMany(n => CallOf(n).Arguments ?? new())
                                .Where(a => a.Lent != null).Select(a => new KeepStmt { Slot = a.Lent!.Slot, Span = f.Condition.Span }));
                        break;

                    case WhenStmt w:
                        foreach (WhenBranch b in w.Branches) KeepFound(b.Body, slots);
                        if (w.Else != null) KeepFound(w.Else, slots);
                        break;

                    case UnsafeStmt u:
                        KeepFound(u.Body, slots);
                        break;

                    case LockedStmt l:
                        KeepFound(l.Body, slots);
                        break;
                }
            }
        }
    }
}
