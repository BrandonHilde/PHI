// What the C# binder makes of a program, as text (Compiler/phi/semantics/bounddump.phi writes the same). The
// binder's steps are called one at a time, by reflection, so the port can be compared while only some of
// them are written:
//
//   structs    what's this system's, and the enums and structs: where fields are, and what's owned
//   names      also what's declared: units, classes, methods, variables with their types and storage, constants,
//              system calls and outside functions
//   all        the whole program, bound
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
            try { Call("BindProgram", program); }
            catch (Declared) { Names(); }
        }
        Structs();
    }

    sealed class Declared : Exception { }

    object Get(string field) => typeof(Binder).GetField(field, Any)!.GetValue(binder)!;
    void Set(string field, object value) => typeof(Binder).GetField(field, Any)!.SetValue(binder, value);
    void Call(string method, params object?[] args)
    {
        try { typeof(Binder).GetMethod(method, Any)!.Invoke(binder, args); }
        catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); }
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
