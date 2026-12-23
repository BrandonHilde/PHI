// What the C# binder makes of a program, as text (Compiler/phi/semantics/bounddump.phi writes the same). The
// binder's steps are called one at a time, by reflection, so the port can be compared while only some of
// them are written:
//
//   structs    what's this system's, and the enums and structs: where fields are, and what's owned
//   names      also what's declared: units, classes, methods, variables with their types and storage, constants,
//              system calls and outside functions
//   all        the whole program, bound
//   ir:STEP    each method's intermediate form, after a step: built, inlined, peephole, ranges, tails, selects,
//              unrolled, extends (a macOS program's: A64Generator.Watch)
//   asm        the program's assembly (asm:debug with --debug; for x86-64-v2 when DUMP_V2 is set)
using System.Reflection;
using System.Text;
using Phi.Compiler;
using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;
using Binder = Phi.Compiler.Semantics.Binder;

sealed class Bound
{
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    readonly object binder;
    readonly StringBuilder o;

    public Bound(ProgramNode program, DiagnosticBag bag, Host host, string stage, StringBuilder o)
    {
        this.o = o;
        PhiType.AddressSize = host.Is64() ? 8 : 4;
        binder = typeof(Binder).GetConstructors(Any).Single(c => c.GetParameters().Length == 4).Invoke(new object?[] { program.File, bag, host, null });
        if (stage == "structs")
        {
            Set("syntax", program);
            var templates = (Dictionary<string, StructTemplate>)Get("templates");
            foreach (StructTemplate t in program.Templates) templates.TryAdd(t.Name, t);
            Call("KeepThisSystem", program, program.Classes.Any(c => c.Base == Binder.ProgramBase || Binder.SystemBases.ContainsKey(c.Base)));
            Call("DeclareEnums", program.Enums);
            Call("DeclareStructs", program.Structs, program.StructAliases);
            Call("FindTypeBranches", program);
        }
        else
        {
            if (stage == "names") Set("declared", (Action)(() => throw new Declared()));
            try
            {
                var bound = (BoundProgram)Call("BindProgram", program)!;
                if (bag.HasErrors) return;      // (what's said is all there is to compare)
                if (stage.StartsWith("asm"))
                {
                    if (host != Host.MacOS)
                    {
                        Phi.Compiler.CodeGen.X86Generator.X8664V2 = Environment.GetEnvironmentVariable("DUMP_V2") != null;
                        foreach (BoundUnit u in bound.Units)
                            o.Append(Phi.Compiler.CodeGen.X86Generator.Generate(bound, u, bag, stage == "asm:debug").Text);
                        if (bag.HasErrors) o.Clear();       // (they're said instead)
                        return;
                    }
                    foreach (BoundUnit u in bound.Units.Where(u => u.Kind == UnitKind.Program))
                        o.Append(Phi.Compiler.CodeGen.A64.A64Generator.Generate(bound, u, bag, stage == "asm:debug").Text);
                    return;
                }
                if (stage.StartsWith("ir:"))
                {
                    Phi.Compiler.CodeGen.A64.A64Generator.Watch = (step, m, fn, why) => { if (step == stage[3..]) FormDump.Function(o, m.Name, fn, why); };
                    foreach (BoundUnit u in bound.Units.Where(u => u.Kind == UnitKind.Program))
                        Phi.Compiler.CodeGen.A64.A64Generator.Check(bound, u, new DiagnosticBag());
                    return;
                }
                Units(bound);
            }
            catch (Declared) { Names(); }
        }
        Structs();
    }

    /// <summary>What the generator is given beside the tree.</summary>
    void Units(BoundProgram bound)
    {
        var names = new Dump { o = o, bound = true };
        o.Append($"program{Bit(bound.Volatiles, "volatiles")}\n");
        foreach (BoundUnit u in bound.Units)
        {
            o.Append($"unit {(int)u.Kind}{string.Concat(u.Classes.Select(c => " " + c.Name))}\n");
            foreach (MethodSymbol m in u.Methods)
            {
                o.Append($"method {m.Name} {m.Label} {m.ReturnType} {m.ResultCapacity}{Bit(m.IsHook, "hook")}{Bit(m.IsInterruptHandler, "isr")}{Bit(m.UsedOutsideMethods, "used")}{Bit(m.ReturnTypeAssumed, "assumed")}"
                    + $" by{string.Concat(m.UsedBy.Select(b => " " + b.Name))} returns {m.ReturnValues.Count}\n");
                foreach (VariableSymbol v in m.Parameters) Variable(v);
                foreach (VariableSymbol v in m.Locals) Variable(v);
            }
            foreach (VariableSymbol v in u.Variables) Variable(v);
            foreach (RawBlockDecl r in u.RawBlocks) o.Append($" block {r.Language} {r.Name}\n");
            foreach (BuiltinFunction b in Builtins.Functions) if (u.UsedBuiltins.Contains(b)) o.Append($" builtin {b.Name}\n");
            foreach (OutsideFunctionDecl f in u.OutsideFunctions)
                o.Append($" outside {f.Library} {f.Name}{string.Concat(f.ParameterTypes.Select(t => " " + t))} : {f.ResultType}\n");
            foreach (MethodSymbol m in u.ForeignEntries) o.Append($" entry {m.Name}{Bit(u.ForeignSystem.Contains(m), "system")}{Bit(u.ForeignC.Contains(m), "c")}\n");
            foreach (var (name, symbol) in u.ClassNames)
            {
                o.Append($" name {name}");
                names.Sy(symbol);
                o.Append('\n');
            }
        }
    }

    void Variable(VariableSymbol v)
    {
        o.Append($" {v.Name} {v.Label} {v.Type} {v.Capacity} {(int)v.Ownership}{Bit(v.IsParameter, "parameter")}{Bit(v.IsLocal, "local")}{Bit(v.Grows, "grows")}{Bit(v.TextRef, "text")}"
            + $"{Bit(v.Written, "written")}{Bit(v.GrowingElements, "elements")}{Bit(v.GrowingArray, "array")}{Bit(v.NeedsInitCode, "init")}");
        if (v.StaticValues != null)
        {
            o.Append(" static");
            foreach (object value in v.StaticValues)
                o.Append(value switch
                {
                    string s => " '" + string.Concat(s.Select(c => c >= ' ' && c < 127 ? c.ToString() : "%" + ((int)c).ToString("x2"))) + "'",
                    double d => " d" + BitConverter.DoubleToInt64Bits(d),
                    _ => " " + value,
                });
        }
        o.Append('\n');
    }

    sealed class Declared : Exception { }

    object Get(string field) => typeof(Binder).GetField(field, Any)!.GetValue(binder)!;
    void Set(string field, object value) => typeof(Binder).GetField(field, Any)!.SetValue(binder, value);
    object? Call(string method, params object?[] args)
    {
        try { return typeof(Binder).GetMethod(method, Any)!.Invoke(binder, args); }
        catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); return null; }
    }

    static object Of(object from, string name) =>
        from.GetType().GetProperty(name, Any)?.GetValue(from) ?? from.GetType().GetField(name, Any)?.GetValue(from)!;

    static string Bit(bool on, string name) => on ? " " + name : "";

    void Names()
    {
        foreach (System.Collections.DictionaryEntry e in (System.Collections.IDictionary)Get("classScopes"))
        {
            o.Append($"class {((ClassDecl)e.Key).Name} {(int)(UnitKind)Of(e.Value!, "Unit")}\n");
            NamesOf(e.Value!);
        }
        foreach (System.Collections.DictionaryEntry e in (System.Collections.IDictionary)Get("methodScopes"))
        {
            MethodSymbol m = ((MethodDecl)e.Key).Symbol!;
            o.Append($"method {m.Name} {m.Label} {m.ReturnType}{Bit(m.IsHook, "hook")}{Bit(m.IsInterruptHandler, "isr")} takes{string.Concat(m.Parameters.Select(p => " " + p.Name))}\n");
            NamesOf(e.Value!);
            foreach (VariableSymbol v in m.Locals) o.Append($" local {v.Label}\n");
            var ends = (Dictionary<MethodDecl, Dictionary<string, VariableSymbol>>)Get("endNames");
            foreach (var (name, v) in ends[m.Decl].OrderBy(p => p.Key, StringComparer.Ordinal)) o.Append($" at end {name} {v.Label}\n");
        }
        foreach (SysCallDecl s in ((Dictionary<string, SysCallDecl>)Get("sysCalls")).Values)
            o.Append($"sys {s.Name} {s.Number}{string.Concat(s.ParameterTypes.Select(t => " " + t))} : {s.ResultType}\n");
        foreach (OutsideFunctionDecl f in ((Dictionary<string, OutsideFunctionDecl>)Get("outsideFunctions")).Values)
            o.Append($"outside {f.Library}.{f.Name} {f.LibraryPath}{string.Concat(f.ParameterTypes.Select(t => " " + t))} : {f.ResultType}\n");
    }

    void NamesOf(object scope)
    {
        foreach (var (key, symbol) in (Dictionary<string, Symbol>)Of(scope, "Names"))
            o.Append($" {key} " + symbol switch
            {
                VariableSymbol v => $"{v.Type} {v.Label} {v.Capacity} {(int)v.Ownership}{Bit(v.IsParameter, "parameter")}{Bit(v.IsLocal, "local")}{Bit(v.Grows, "grows")}"
                    + $"{Bit(v.TextRef, "text")}{Bit(v.GrowingElements, "elements")}{Bit(v.GrowingArray, "array")}{Bit(v.NeedsInitCode, "init")}"
                    + (v.Decl.EachOfText != null ? " each " + v.Decl.EachOfText : ""),
                ConstantSymbol c => $"const {c.Type} {c.Value}",
                FloatConstantSymbol f => $"const {f.Type} {BitConverter.DoubleToInt64Bits(f.Value)}",
                _ => symbol.GetType().Name,
            } + "\n");
    }

    void Structs()
    {
        foreach (EnumSymbol e in ((Dictionary<string, EnumSymbol>)Get("enums")).Values)
            o.Append($"enum {e.Name}{string.Concat(e.Members.Select(m => $" {m.Name} {m.Value}"))}\n");
        foreach (StructSymbol s in ((Dictionary<string, StructSymbol>)Get("structs")).Values)
        {
            o.Append($"struct {s.Name} {s.Size} {s.Alignment} {s.TableStart}{(s.IsInterface ? " interface" : "")}{string.Concat(s.Interfaces.Select(i => " " + i.Name))}\n");
            foreach (StructSymbol m in s.Members) o.Append($" had by {m.Name}\n");
            foreach (FieldSymbol f in s.Fields) o.Append($" {f.Name} {f.Type} {f.Offset}\n");
            foreach (OwnedSlot slot in s.OwnedSlots) o.Append($" owns {slot.Offset} {slot.Of.Name}{(slot.Array != null ? " " + slot.Array : "")}\n");
        }
    }
}
