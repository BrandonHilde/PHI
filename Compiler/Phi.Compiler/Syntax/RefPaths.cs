using System.Collections;
using System.Reflection;

namespace Phi.Compiler.Syntax
{
    /// <summary>
    /// A name with dots in it (child.parent.tag) is one NameExpr, which the binder reads as a
    /// place at a fixed offset from a variable or through the objects on the way. A ref on the
    /// way is neither: what's after it is in the object it refers to, which the heap is asked
    /// about first. So before a program with refs is bound, each such name is cut after the
    /// first part that's a ref, and the rest become fields of what's before (MemberExprs, as
    /// tasks:i.id is): child.parent.tag is (child.parent).tag, and the binder puts the question
    /// where the ref is used. A call's name is cut the same way: call walk.next.Bump: 5; is
    /// Bump called on what walk.next refers to.
    ///
    /// Nothing has a type yet, so a name's parts are followed by what they were declared as:
    /// the first is a variable of the method, a field of the struct the method is of, a
    /// variable of the class, or another class's; each next one a field of the struct before
    /// it. A name that can't be followed (its first part isn't a declared variable) is left
    /// whole, and so is every name that crosses no ref: cut where there's none, a few things
    /// read differently (text's .len, an array field's .max), which a run of PHI's own tests
    /// with every name cut showed.
    /// </summary>
    public static class RefPaths
    {
        sealed class Program
        {
            public Dictionary<string, StructDecl> Structs = new();
            public Dictionary<string, Variables> ClassVariables = new();
        }

        /// <summary>
        /// Variables, with the type each is declared as. A name can be declared again in another
        /// block (is WhileStmt w in one branch of a when, is WhenStmt w in the next), so each has
        /// where it's declared: a name means the last one declared before it.
        /// </summary>
        sealed class Variables
        {
            readonly Dictionary<string, List<(int At, TypeRef Type)>> all = new();

            public void Add(string name, int at, TypeRef type)
            {
                if (!all.TryGetValue(name, out var list)) all[name] = list = new();
                if (!list.Any(d => d.At == at)) list.Add((at, type));
            }

            public void Add(Variables more)
            {
                foreach (var (name, list) in more.all)
                    foreach (var (at, type) in list) Add(name, at, type);
            }

            public TypeRef? Find(string name, int from)
            {
                if (!all.TryGetValue(name, out var list)) return null;
                (int At, TypeRef Type) best = list[0];
                foreach (var d in list)
                    if (d.At <= from && (best.At > from || d.At > best.At)) best = d;
                return best.Type;
            }
        }

        /// <summary>What names mean where an expression is: the method's variables, the struct its method is of, its class.</summary>
        sealed class Place
        {
            public Program Program = null!;
            public Variables Locals = new();
            public StructDecl? Self;
            public string Class = "";
        }

        public static void Split(ProgramNode program)
        {
            var all = new Program();
            foreach (StructDecl s in program.Structs) all.Structs.TryAdd(s.Name, s);
            foreach (ClassDecl c in program.Classes)
                if (c.ForStruct == null) all.ClassVariables.TryAdd(c.Name, Declared(c.Body, all, null));
            // (and what a while each in a class's own code goes through, now each class's variables are known)
            foreach (ClassDecl c in program.Classes)
                if (c.ForStruct == null && all.ClassVariables.TryGetValue(c.Name, out var known))
                    known.Add(Declared(c.Body, all, new Place { Program = all, Class = c.Name }));

            foreach (ClassDecl c in program.Classes)
            {
                var here = new Place { Program = all, Self = c.ForStruct, Class = c.Name };
                // (a method's Owner is its class: seen already, so one method's walk doesn't go on into the others)
                var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { c };
                foreach (StructDecl s in program.Structs) seen.Add(s);
                foreach (ClassDecl other in program.Classes) seen.Add(other);
                if (c.ForStruct == null && all.ClassVariables.TryGetValue(c.Name, out var mine)) here.Locals = mine;
                foreach (Stmt s in c.Body) Cut(s, here, seen);
                foreach (MethodDecl m in c.Methods)
                {
                    var inMethod = new Place { Program = all, Self = c.ForStruct, Class = c.Name };
                    foreach (VarDecl p in m.Parameters) inMethod.Locals.Add(p.Name, p.Span.Start, p.Type);
                    inMethod.Locals.Add(Declared(m.Body, all, inMethod));
                    Cut(m, inMethod, seen);
                }
            }
        }

        /// <summary>Every variable these statements declare, with the type it's declared as (a while each's element: its array's).</summary>
        static Variables Declared(List<Stmt> body, Program all, Place? place)
        {
            var found = new Variables();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (Stmt s in body)
                Walk(s, seen, node =>
                {
                    switch (node)
                    {
                        case WhileEachStmt each when place != null && TypeOf(each.Array, PlaceWith(place, found)) is TypeRef element:
                            found.Add(each.Element.Name, each.Element.Span.Start, element);
                            break;
                        // (in a when on an interface: is WhenStmt w, which the binder makes a variable of)
                        case WhenBranch { Values: [NameExpr kind, NameExpr given] } when all.Structs.ContainsKey(kind.Name):
                            found.Add(given.Name, given.Span.Start, new TypeRef { Name = kind.Name, Span = kind.Span });
                            break;
                        case VarDecl v when v.EachOf == null && v.Type.Name != "var":
                            found.Add(v.Name, v.Span.Start, v.Type);
                            break;
                    }
                }, null);
            return found;
        }

        static Place PlaceWith(Place place, Variables more)
        {
            var with = new Place { Program = place.Program, Self = place.Self, Class = place.Class };
            with.Locals.Add(place.Locals);
            with.Locals.Add(more);
            return with;
        }

        static void Cut(Node under, Place place, HashSet<object> seen) =>
            Walk(under, seen, node =>
            {
                // call walk.next.Bump: 5;  the method of what's before its name
                switch (node)
                {
                    case CallStmt { CalleeTarget: null } call when Receiver(call.Callee, call.CalleeSpan, place) is MemberExpr on:
                        call.CalleeTarget = on;
                        break;
                    case CallExpr { CalleeTarget: null } call when Receiver(call.Callee, call.CalleeSpan, place) is MemberExpr on:
                        call.CalleeTarget = on;
                        break;
                }
            }, e => e is NameExpr { Call: null } name ? Cut(name, place) : null);

        /// <summary>The name as fields of its first parts, if a part before its last is a ref; null if none is.</summary>
        static Expr? Cut(NameExpr name, Place place)
        {
            if (!name.Name.Contains('.') || name.Name.Contains('<')) return null;
            string[] parts = name.Name.Split('.');
            int at = FirstRef(parts, parts.Length - 1, place, name.Span.Start);
            return at < 0 ? null : Fields(parts, at, name.Span, name.InParens);
        }

        /// <summary>For a call named a.b.Method with a ref among what's before the method's name and not the last of it: (a.b).Method, to call it on.</summary>
        static MemberExpr? Receiver(string callee, Span span, Place place)
        {
            if (!callee.Contains('.') || callee.Contains('<')) return null;
            string[] parts = callee.Split('.');
            // (a ref that's the last part before the method is one the binder sees whole)
            int at = FirstRef(parts, parts.Length - 2, place, span.Start);
            return at < 0 ? null : (MemberExpr)Fields(parts, at, span, inParens: false);
        }

        /// <summary>The first of parts[0..before] that's a ref, or -1.</summary>
        static int FirstRef(string[] parts, int before, Place place, int from)
        {
            for (int count = 1; count <= before; count++)
            {
                TypeRef? type = TypeOf(parts, count, place, from);
                // (Holder.said.count: Holder alone is a class, and its variable is the first two parts. Until
                // 2026-12-22 such a name was left whole, and .count was the ref's own, not its object's)
                if (type == null && count == 1) continue;
                if (type == null) return -1;
                if (Parser.IsRefName(type.Name)) return count - 1;
            }
            return -1;
        }

        /// <summary>What the first count parts of a name are declared as, or null when they can't be followed.</summary>
        static TypeRef? TypeOf(string[] parts, int count, Place place, int from)
        {
            int next;
            TypeRef? type;
            if (place.Locals.Find(parts[0], from) is TypeRef local) (type, next) = (local, 1);
            else if (place.Self?.Fields.FirstOrDefault(f => f.Name == parts[0]) is FieldDecl own) (type, next) = (own.Type, 1);
            else if (place.Program.ClassVariables.TryGetValue(place.Class, out var mine) && mine.Find(parts[0], from) is TypeRef ours) (type, next) = (ours, 1);
            else if (parts.Length > 1 && place.Program.ClassVariables.TryGetValue(parts[0], out var theirs) && theirs.Find(parts[1], from) is TypeRef other) (type, next) = (other, 2);
            else return null;
            if (count < next) return null;

            for (; next < count && type != null; next++) type = FieldOf(type, parts[next], place);
            return type;
        }

        /// <summary>What a field of the struct this is, or of the one it points at or refers to, is declared as.</summary>
        static TypeRef? FieldOf(TypeRef type, string name, Place place)
        {
            string of = type.Name is "ptr" && type.Pointee != null ? type.Pointee.Name
                      : Parser.IsRefName(type.Name) ? type.Name[(Parser.RefStruct.Length + 1)..^1] : type.Name;
            return place.Program.Structs.TryGetValue(of, out StructDecl? s) ? s.Fields.FirstOrDefault(f => f.Name == name)?.Type : null;
        }

        /// <summary>
        /// What a place is declared as, or null when it can't be followed: a name, a field of an
        /// element (units:u.items, whose while each's element was left unknown until 2026-12-23,
        /// so a ref's fields weren't found by its name), or an element, which is declared as its
        /// array is.
        /// </summary>
        static TypeRef? TypeOf(Expr e, Place place) => e switch
        {
            NameExpr n => TypeOf(n.Name.Split('.'), n.Name.Split('.').Length, place, n.Span.Start),
            IndexExpr i => TypeOf(i.Target, place),
            MemberExpr m => TypeOf(m.Target, place) is TypeRef of ? FieldOf(of, m.Member, place) : null,
            _ => null,
        };

        /// <summary>parts[0..at] as a name, and each part after as a field of what's before it.</summary>
        static Expr Fields(string[] parts, int at, Span span, bool inParens)
        {
            Expr made = new NameExpr { Name = string.Join(".", parts[..(at + 1)]), Span = span };
            for (int i = at + 1; i < parts.Length; i++)
                made = new MemberExpr { Target = made, Member = parts[i], MemberSpan = span, Span = span, InParens = inParens && i == parts.Length - 1 };
            return made;
        }

        // ---------------------------------------------------------------- every node, by its properties

        static readonly Dictionary<Type, PropertyInfo[]> properties = new();

        static PropertyInfo[] PropertiesOf(Type type)
        {
            lock (properties)
            {
                if (!properties.TryGetValue(type, out PropertyInfo[]? found))
                    properties[type] = found = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.GetIndexParameters().Length == 0 && p.CanRead
                                    && (typeof(Node).IsAssignableFrom(p.PropertyType) || typeof(IList).IsAssignableFrom(p.PropertyType)))
                        .ToArray();
                return found;
            }
        }

        /// <summary>
        /// Every node under this one, each once: visit sees it, and replace (when given) says what
        /// an expression among its children becomes, or null to leave it.
        /// </summary>
        static void Walk(Node node, HashSet<object> seen, Action<Node> visit, Func<Expr, Expr?>? replace)
        {
            if (!seen.Add(node)) return;
            visit(node);
            foreach (PropertyInfo p in PropertiesOf(node.GetType()))
            {
                object? value = p.GetValue(node);
                if (value is Node child)
                {
                    // (ask's target can only be a variable's name, so it's left whole for the binder to say so)
                    if (replace != null && child is Expr e && p.SetMethod != null && replace(e) is Expr now && p.PropertyType.IsInstanceOfType(now))
                    {
                        p.SetValue(node, now);
                        child = now;
                    }
                    Walk(child, seen, visit, replace);
                }
                else if (value is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] is not Node item) continue;
                        if (replace != null && item is Expr e && replace(e) is Expr now && !list.IsReadOnly)
                        {
                            list[i] = now;
                            item = now;
                        }
                        Walk(item, seen, visit, replace);
                    }
                }
            }
        }
    }
}
