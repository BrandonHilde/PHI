// What the C# binder makes of a program, as text (Compiler/phi/semantics/bounddump.phi writes the same). The
// binder's steps are called one at a time, by reflection, so the port can be compared while only some of
// them are written:
//
//   structs    what's this system's, and the enums and structs: where fields are, and what's owned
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
        else Call("BindProgram", program);
        Structs();
    }

    object Get(string field) => typeof(Binder).GetField(field, Any)!.GetValue(binder)!;
    void Set(string field, object value) => typeof(Binder).GetField(field, Any)!.SetValue(binder, value);
    void Call(string method, params object?[] args)
    {
        try { typeof(Binder).GetMethod(method, Any)!.Invoke(binder, args); }
        catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException!).Throw(); }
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
