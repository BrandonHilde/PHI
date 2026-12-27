using Phi.Compiler.Semantics;

namespace Phi.Compiler.Syntax
{
    public abstract class Node
    {
        public Span Span { get; init; }
    }

    // ---------------------------------------------------------------- declarations

    public sealed class ProgramNode : Node
    {
        public SourceFile File { get; init; } = null!;
        public List<ClassDecl> Classes { get; } = new();
        public List<RawBlockDecl> RawBlocks { get; } = new();
        public List<SysCallDecl> SysCalls { get; } = new();
        public List<LibraryUseDecl> Libraries { get; } = new();
        public List<OutsideFunctionDecl> OutsideFunctions { get; } = new();
        public List<StructDecl> Structs { get; } = new();

        /// <summary>struct.Texture2D is Texture;  another name for a struct (a C library's typedef of one).</summary>
        public List<StructAlias> StructAliases { get; } = new();
        public List<EnumDecl> Enums { get; } = new();
        public List<UseDecl> Uses { get; } = new();

        /// <summary>Structs that take types (struct.Stack&lt;Item&gt;): each is made into a struct for every set of types it's used with.</summary>
        public List<StructTemplate> Templates { get; } = new();

        /// <summary>Every place such a struct is named with its types (Stack&lt;int&gt;).</summary>
        public List<TemplateUse> TemplateUses { get; } = new();

        /// <summary>A class's methods that take types ([Largest&lt;Item&gt;: Item items[];]): each is made into a method for every set of types it's called with.</summary>
        public List<MethodTemplate> MethodTemplates { get; } = new();

        /// <summary>Every call of such a method, with its types (Lists.Largest&lt;int&gt;: scores).</summary>
        public List<MethodTemplateUse> MethodTemplateUses { get; } = new();

        /// <summary>The compiled libraries the program includes, each once.</summary>
        public List<Libraries.CompiledTarget> CompiledLibraries { get; } = new();

        /// <summary>
        /// Something in it wasn't read, being nested too deeply (Parser.Deeper), or Templates.Expand stopped at its most (a template that uses or calls itself with a bigger
        /// type each time): what it made by then can be a struct in a struct ~2000 deep, which the
        /// binder's layout goes down one call at a time, so nothing should try to bind it.
        /// </summary>
        public bool TemplatesGaveUp { get; set; }
    }

    /// <summary>use drivers.vga_text;   (loads drivers/vga_text.phi)</summary>
    public sealed class UseDecl : Node
    {
        public string Path { get; init; } = "";
    }

    /// <summary>phi.Name:Base { members }</summary>
    public sealed class ClassDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public string Base { get; init; } = "";
        public Span BaseSpan { get; init; }
        public List<MethodDecl> Methods { get; } = new();

        /// <summary>Where its closing brace ends, for finding the class around a place in the file.</summary>
        public int End { get; set; }

        /// <summary>Statements at class level run in order when the class starts.</summary>
        public List<Stmt> Body { get; } = new();

        /// <summary>
        /// Set for the class that holds a struct's methods: it has the struct's name, and each
        /// method takes the struct it's called on as a hidden first parameter, self.
        /// </summary>
        public StructDecl? ForStruct { get; init; }
    }

    /// <summary>asm.Name { raw } or arm.Name { raw }</summary>
    public sealed class RawBlockDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Language { get; init; } = "asm";
        public string Name { get; init; } = "";
        public string Text { get; init; } = "";
        public Span TextSpan { get; init; }
    }

    /// <summary>
    /// sys.Name: number  type name  type name ...;  a system call, declared once with its
    /// number and what it takes, and used by name (call fd is sys.Socket: 2 1 0;). Only in a
    /// module for a system that has system calls (phi.Name:Linux, :Linux32, :Linux64, :PhiOS).
    /// What it gives is an int, or what ': type' at the end says (sys.Mmap: 9 ...: ptr&lt;u8&gt;;).
    /// </summary>
    public sealed class SysCallDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public long Number { get; init; }
        public List<SysCallParameter> Parameters { get; } = new();
        public TypeRef? Result { get; set; }

        /// <summary>What it gives, as the binder resolved it (an int when it doesn't say).</summary>
        public PhiType? ResultType { get; set; }

        /// <summary>What each value is, as the binder resolved them.</summary>
        public List<PhiType> ParameterTypes { get; set; } = new();
    }

    public sealed record SysCallParameter(TypeRef Type, string Name, Span Span);

    /// <summary>
    /// use 'kernel32.dll' as Kernel32;  a library outside PHI, known by a name that reads as a
    /// class's. One that several systems have is named by its file on each, and each system
    /// builds with its own: use 'SDL3.dll' 'libSDL3.dylib' as SDL; (a .dll is Windows', a
    /// .dylib or a framework macOS's).
    /// </summary>
    public sealed class LibraryUseDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        /// <summary>The file for the system being built ("" when none of Paths is its).</summary>
        public string Path { get; set; } = "";
        /// <summary>Each file named, as written.</summary>
        public List<string> Paths { get; init; } = new();
        public string Name { get; init; } = "";
        /// <summary>
        /// The PHI library named beside the files (use 'x.dll' 'libx.dylib' 'libx.so' x_phi as X;):
        /// what the name is on a system with no file of the C library, or no C at all (PHI OS).
        /// Its path as a use names a module, or null.
        /// </summary>
        public string? PhiLibrary { get; init; }
        public Span PhiLibrarySpan { get; init; }
        /// <summary>The PHI library's file, once loaded (only on a system it stands in for).</summary>
        public SourceFile? PhiFile { get; set; }
        /// <summary>The use that loaded the PHI library, made for it (only on a system it stands in for).</summary>
        public UseDecl? PhiUse { get; set; }

        /// <summary>The system a library's file is on, by how it's named: "Windows", "MacOS", "Linux", or null.</summary>
        public static string? SystemOf(string path)
        {
            string lower = path.ToLowerInvariant();
            if (lower.EndsWith(".dll")) return "Windows";
            if (lower.EndsWith(".dylib") || lower.Contains(".framework/")) return "MacOS";
            if (lower.EndsWith(".so") || lower.Contains(".so.")) return "Linux";
            return null;
        }
    }

    /// <summary>
    /// Kernel32.CreateThread: type name ...: result;  a function of an outside library (named by
    /// use '...' as Kernel32 in the same file), declared once with what it takes and, after
    /// ':', what it gives (an int when it doesn't say), and used by name as a class's method
    /// is (call h is Kernel32.CreateThread: ...;). Only in a :Windows module, for now.
    /// </summary>
    public sealed class OutsideFunctionDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Library { get; init; } = "";
        public string Name { get; init; } = "";
        public List<SysCallParameter> Parameters { get; } = new();
        public TypeRef? Result { get; set; }

        /// <summary>Its name in its library, when that isn't Name (LibC.Write = 'write': ...).</summary>
        public string? Symbol { get; set; }

        /// <summary>
        /// The first parameter of C's variadic part (after ... in the declaration: printf's values),
        /// or null: an ARM program passes those on the stack, as Apple's convention has them.
        /// </summary>
        public int? VariadicFrom { get; set; }

        /// <summary>The function's name in its library.</summary>
        public string CName => Symbol ?? Name;

        /// <summary>
        /// A struct C takes or gives by value goes as the system's convention has it, which the
        /// binder works out (Binder.LowerOutside): ParameterTypes is then what's really passed
        /// (a struct's pieces, or its address; first of all, where a struct that's given back
        /// is to go, when the convention hands that over), and these say the rest.
        /// </summary>
        /// <remarks>For each parameter as declared: null for a plain value; else the pieces of the struct that go in its place (at Offset, as Type), none meaning its address.</remarks>
        public List<List<(int Offset, Semantics.PhiType Type)>?> Pieces { get; set; } = new();
        /// <summary>The struct it gives back by value, or null.</summary>
        public Semantics.PhiType? StructResult { get; set; }
        /// <summary>The first value passed is where the struct given back goes (Windows: a hidden first parameter; ARM: see ArmStructKind).</summary>
        public bool ResultAddressFirst { get; set; }
        /// <summary>On ARM, how the struct comes back: 1 in x0 (and x1), ArmStructSize bytes; 2 ArmStructSize f32s in s0 on; 3 f64s in d0 on; 4 written where x8 says.</summary>
        public int ArmStructKind { get; set; }
        public int ArmStructSize { get; set; }
        /// <summary>
        /// 64-bit Linux's own (System V): for each value passed, 0 as its type has it, 1 a
        /// whole 8 bytes that goes in a float register (two f32s of a struct), 2 on the stack
        /// whatever registers are free (a struct of more than 16 bytes, by value).
        /// </summary>
        public List<int> PieceWhere { get; set; } = new();
        /// <summary>
        /// For each value passed: the bytes of a struct whose address goes in its place (ARM,
        /// 64-bit Windows: one too big for registers), else 0. C's function is given a copy
        /// of those bytes, which the call makes: the struct it's by value of is the caller's.
        /// </summary>
        public List<int> Copied { get; set; } = new();
        /// <summary>A struct given back in registers there: each part's place in it, its bytes, and whether it's in a float register (xmm0, xmm1) or a whole one (rax, rdx).</summary>
        public List<(int Offset, int Size, bool Sse)> SysVResult { get; set; } = new();

        /// <summary>What each value is, as the binder resolved them.</summary>
        public List<Semantics.PhiType> ParameterTypes { get; set; } = new();

        /// <summary>As the binder resolved them: the library's file, and what the function gives.</summary>
        public string LibraryPath { get; set; } = "";
        public PhiType? ResultType { get; set; }
    }

    /// <summary>
    /// struct.Name { type field; type field[N]; }, or struct.Name has Shape { ... }; and
    /// interface.Name { [Method: params;] }, the methods a struct that has it must have.
    /// </summary>
    public sealed class StructDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public List<FieldDecl> Fields { get; } = new();
        public StructSymbol? Symbol { get; set; }

        /// <summary>The interfaces it has (struct.Circle has Shape), by name.</summary>
        public List<(string Name, Span Span)> Has { get; } = new();

        /// <summary>struct.Name foreign { }: laid out as C lays a struct out, for outside functions.</summary>
        public bool IsForeign { get; set; }

        /// <summary>
        /// Made by the binder for an array of more than one size (int table[3][2]): a row of it,
        /// int[2], whose one field is its cells. table is three of them, and table:r:c is
        /// table:r's cells:c, so each index is checked as any struct array's and field's is.
        /// </summary>
        public bool IsRow { get; init; }

        /// <summary>An interface: no fields, only the headers of the methods it asks for.</summary>
        public bool IsInterface { get; init; }
        public List<MethodDecl> Methods { get; } = new();
    }

    /// <summary>struct.Name is Other;  Name is the struct Other, under another name.</summary>
    public sealed class StructAlias : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public string Target { get; init; } = "";
    }

    /// <summary>enum.Name { A  B  C: 10 }: names for numbers, as a type of their own.</summary>
    public sealed class EnumDecl : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public List<EnumMember> Members { get; } = new();
        public EnumSymbol? Symbol { get; set; }
    }

    /// <summary>One name of an enum, with the value written for it (or null: one more than the last).</summary>
    public sealed class EnumMember : Node
    {
        public string Name { get; init; } = "";
        public Expr? Value { get; init; }
    }

    public sealed class FieldDecl : Node
    {
        public TypeRef Type { get; init; } = null!;
        public bool Volatile { get; init; }
        public string Name { get; init; } = "";
        public Expr? Count { get; init; }

        /// <summary>int grid[3][2] in a struct: the sizes after the first.</summary>
        public List<Expr> MoreSizes { get; } = new();

        /// <summary>name[atmost N]: filled as it goes, with a count of its own.</summary>
        public bool Filled { get; init; }

        /// <summary>name[]: no size written (an error for a field).</summary>
        public bool Unsized { get; init; }

        /// <summary>new Node next;  a separate object the struct owns (starts empty).</summary>
        public bool IsNew { get; init; }

        /// <summary>str name: [24];  how many characters a str field holds.</summary>
        public Expr? TextSize { get; init; }

        /// <summary>The whole declaration as it's written, for a library's interface.</summary>
        public Span Text { get; init; }
    }

    /// <summary>[Name: params] body [end: result]   or   [isr Name] body [end]</summary>
    public sealed class MethodDecl : Node
    {
        public string Name { get; init; } = "";
        public bool IsInterruptHandler { get; init; }
        public List<VarDecl> Parameters { get; } = new();
        public List<Stmt> Body { get; } = new();
        public Expr? Result { get; set; }

        /// <summary>[end: value throws below 0]: which of its answers say it failed, if it says.</summary>
        public FailTest? Fails { get; set; }

        /// <summary>What it returns, where its header says so: [Make: : ptr&lt;Node&gt;], an interface's [Area: : int].</summary>
        public TypeRef? DeclaredResult { get; set; }

        /// <summary>From a compiled library: it has no code here, only this header.</summary>
        public bool IsCompiled { get; set; }

        /// <summary>It returns a value: by [end: value], or as a compiled library's header says.</summary>
        public bool HasResult => Result != null || IsCompiled && DeclaredResult != null;

        /// <summary>From a compiled library: the room a caller gives a str result.</summary>
        public int DeclaredRoom { get; set; }

        /// <summary>From a compiled library: the str parameters it writes into.</summary>
        public List<string> Writes { get; } = new();

        public ClassDecl Owner { get; set; } = null!;
        public MethodSymbol? Symbol { get; set; }

        /// <summary>
        /// Made from a method that takes types, for one call's types: the copy of the file it
        /// was read from, which its errors say the call for (see DiagnosticBag.CopyOf).
        /// </summary>
        public SourceFile? OwnFile { get; set; }

        /// <summary>
        /// Made for a call on some object (stack.Convert&lt;f64&gt;), in each struct with such a
        /// method, as the object's struct isn't known where the call is read: what's wrong with
        /// its types (one that hasn't the interface it must), said only if the method is used.
        /// </summary>
        public List<(SourceFile File, Span Span, string Message)> HeldErrors { get; } = new();

        /// <summary>The file its text is in: its class's, or its own copy of it.</summary>
        public SourceFile File => OwnFile ?? Owner.File;

        /// <summary>Where its [end] ends, for finding the method around a place in the file.</summary>
        public int End { get; set; }
    }

    /// <summary>A type as written: int, u16, str, Task, ptr&lt;u8&gt;</summary>
    /// <summary>
    /// struct.Stack&lt;Item&gt; { ... }: a struct written once for any type. Item stands for the type
    /// each use gives (Stack&lt;int&gt;), and the struct's text is read again with it in Item's place.
    /// </summary>
    public sealed class StructTemplate : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }
        public List<(string Name, Span Span)> Parameters { get; } = new();

        /// <summary>For each of its types, the interface it must have (&lt;Item has Ordered&gt;), or null.</summary>
        public List<(string Name, Span Span)?> MustHave { get; } = new();

        /// <summary>Where its `struct` is among the file's tokens.</summary>
        public int StartToken { get; init; }

        /// <summary>All of it in the file, from `struct` to its closing brace: a compiled library's interface has it whole.</summary>
        public Span Text { get; set; }
    }

    /// <summary>
    /// [Largest&lt;Item&gt;: Item items[];] ... [end: best] in a class: a method written once for any
    /// type. It becomes a method of its class for each set of types it's called with, its text
    /// read again with the type in Item's place, under the call's whole name (Largest&lt;int&gt;).
    /// </summary>
    public sealed class MethodTemplate : Node
    {
        public SourceFile File { get; init; } = null!;
        public ClassDecl Owner { get; init; } = null!;
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }
        public List<(string Name, Span Span)> Parameters { get; } = new();
        public List<(string Name, Span Span)?> MustHave { get; } = new();

        /// <summary>Where its `[` is among the file's tokens.</summary>
        public int StartToken { get; init; }

        /// <summary>All of it in the file, from its `[` to its [end]'s `]`: a compiled library's interface has it whole.</summary>
        public Span? Text { get; set; }

        /// <summary>In a struct made from one that takes types: the type each of the struct's own names stands for there.</summary>
        public Dictionary<string, TypeRef>? Given { get; init; }
    }

    /// <summary>A call of a method that takes types, with the types it gives: Lists.Largest&lt;int&gt;.</summary>
    public sealed class MethodTemplateUse : Node
    {
        public SourceFile File { get; init; } = null!;

        /// <summary>The class it names before the method (Lists), or null for a method of the class the call is in.</summary>
        public string? Class { get; init; }

        /// <summary>The class (or struct) the call is written in.</summary>
        public string InClass { get; init; } = "";

        /// <summary>
        /// From a compiled library, which had this method made and left its code to the program:
        /// the class or struct whose method it is, by name (and Class is that too).
        /// </summary>
        public bool Exact { get; init; }
        public string Template { get; init; } = "";
        public List<TypeRef> Arguments { get; init; } = new();

        /// <summary>The method's whole name, which is the method made for these types: Largest&lt;int&gt;.</summary>
        public string FullName { get; init; } = "";
    }

    /// <summary>Stack&lt;int&gt; where a type goes: the struct's name, the types given, and the whole as a type's name.</summary>
    public sealed class TemplateUse : Node
    {
        public SourceFile File { get; init; } = null!;
        public string Template { get; init; } = "";
        public List<TypeRef> Arguments { get; init; } = new();
        public string FullName { get; init; } = "";
    }

    public sealed class TypeRef : Node
    {
        public string Name { get; init; } = "";
        public TypeRef? Pointee { get; init; }

        /// <summary>Written as one of a struct's own types (Item), and this is what a use gave it.</summary>
        public bool FromParameter { get; init; }

        /// <summary>method&lt;int int: int&gt;: what it takes, and what it returns (null for nothing).</summary>
        public List<TypeRef> Parameters { get; } = new();

        /// <summary>For each parameter: written str into (the caller's own text).</summary>
        public List<bool> ParameterInto { get; } = new();
        public TypeRef? Result { get; init; }

        public override string ToString() =>
            Name == "method" ? $"method<{string.Join(" ", Parameters)}{(Result != null ? ": " + Result : "")}>"
            : Pointee == null ? Name : $"{Name}<{Pointee}>";

        /// <summary>As one of the types in a use's name, Box&lt;i32&gt;: a type with two names has one there (int, u8), so it's one struct.</summary>
        public string InUse =>
            Name == "method" ? $"method<{string.Join(" ", Parameters.Select((p, i) => p.InUse + (ParameterInto[i] ? " into" : "")))}{(Result != null ? ": " + Result.InUse : "")}>"
            : Pointee != null ? $"{Name}<{Pointee.InUse}>"
            : Name switch { "i32" => "int", "byt" => "u8", _ => Name };
    }

    /// <summary>
    /// type name: value;          a scalar
    /// type name: v1 v2 v3;       an array
    /// type name: [N];            (or type name[N];) an empty buffer of N elements
    /// type name;                 zero
    /// new T name: v1 v2;         an object PHI allocates (fields filled in order) and frees
    /// new T name at address;     a T over memory that already exists
    /// </summary>
    public sealed class VarDecl : Stmt
    {
        public TypeRef Type { get; init; } = null!;

        /// <summary>volatile T name: memory that changes by itself (a device's), read and written every time.</summary>
        public bool Volatile { get; set; }
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }
        public List<Expr> Values { get; } = new();
        public Expr? BufferSize { get; init; }

        /// <summary>int table[3][2]: the sizes after the first, [2] here. Each element of the first is a row of them.</summary>
        public List<Expr> MoreSizes { get; } = new();

        /// <summary>type name[atmost N]: an array filled as it goes, which starts empty.</summary>
        public bool Filled { get; init; }

        /// <summary>type name[]: no size written (a parameter: an array of any length).</summary>
        public bool Unsized { get; init; }

        /// <summary>str name: [40]; the size came after ':', so it's the text's, not an array's.</summary>
        public bool SizeAfterColon { get; init; }

        /// <summary>str lines[8]: [40]; how many characters each element of a str array holds.</summary>
        public Expr? TextSize { get; init; }

        /// <summary>The element of `while each name in list`: its type is list's elements'.</summary>
        public Expr? EachOf { get; set; }

        /// <summary>The element of `if list has x when ...`, not of a while each: for what's said when list isn't an array.</summary>
        public bool EachFinds { get; init; }

        /// <summary>while each c in text as int: what each character of a str is given as (str, int, u8 or chr), if it says.</summary>
        public TypeRef? EachAs { get; init; }

        /// <summary>Set by the binder, for the x of while each x in text (a str): str, int, u8 or chr.</summary>
        public string? EachOfText { get; set; }

        /// <summary>Declared with new: an object.</summary>
        public bool IsNew { get; init; }

        /// <summary>new T name at address: where the object already is.</summary>
        public Expr? AtAddress { get; set; }

        /// <summary>
        /// Made for if thing is Player p (and a when's is Player p): p is the object the
        /// interface value holds, borrowed, as a Player. This is that value.
        /// </summary>
        public Expr? Narrows { get; set; }

        /// <summary>Set by the binder for new T name: v1 v2;  one assignment per field.</summary>
        public List<Stmt> FieldValues { get; } = new();

        /// <summary>Set by the binder for new T name: other;  the object is filled from one value.</summary>
        public ObjectAssignStmt? Source { get; set; }

        /// <summary>
        /// Set by the binder for Sound own: other; (a struct from another): own is other; which
        /// goes after the declaration, in the statements it's in.
        /// </summary>
        public Stmt? Then { get; set; }

        public VariableSymbol? Symbol { get; set; }

        /// <summary>A class variable or parameter's whole declaration as it's written, for a library's interface.</summary>
        public Span? Text { get; set; }
    }

    /// <summary>const type name: value;</summary>
    public sealed class ConstDecl : Stmt
    {
        public TypeRef Type { get; init; } = null!;
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }
        public Expr Value { get; init; } = null!;

        /// <summary>Its value, once the binder has worked it out.</summary>
        public long? KnownValue { get; set; }

        /// <summary>That value is a u64's, kept in a long's bits (so one of 2^63 or more is below 0 here).</summary>
        public bool KnownUnsigned { get; set; }

        /// <summary>The same for a constant with a point (const f64 HALF: 0.5;).</summary>
        public double? KnownFloat { get; set; }
    }

    // ---------------------------------------------------------------- statements

    public abstract class Stmt : Node { }

    public enum LogTarget { ScreenAndSerial, SerialOnly }

    /// <summary>log a b c;   debug a b c;</summary>
    public sealed class LogStmt : Stmt
    {
        public LogTarget Target { get; init; }
        public List<Expr> Values { get; } = new();
    }

    /// <summary>ask name;</summary>
    public sealed class AskStmt : Stmt
    {
        public NameExpr Target { get; init; } = null!;
    }

    /// <summary>exit code;   (ends QEMU through isa-debug-exit)</summary>
    public sealed class ExitStmt : Stmt
    {
        public Expr? Code { get; init; }
    }

    /// <summary>
    /// throw 'no such file: ' path;  an error with that text, which stops the program unless
    /// an if call ... throws err around the call it's in catches it
    /// </summary>
    public sealed class ThrowStmt : Stmt
    {
        /// <summary>ErrorKind.ANSWER (lib/phi/lang/error.phi): a call's answer said it failed.</summary>
        public const int AnswerKind = 11;

        public List<Expr> Values { get; } = new();

        /// <summary>The ErrorKind the error has: THROWN (0), but for the throw a guard makes of a failing answer.</summary>
        public int Kind { get; init; }

        /// <summary>The values as one text (the binder makes it).</summary>
        public Expr? Text { get; set; }
    }

    /// <summary>out port value;  outw port value;  outd port value;</summary>
    public sealed class OutStmt : Stmt
    {
        public int Size { get; init; } = 1;
        public Expr Port { get; set; } = null!;
        public Expr Value { get; set; } = null!;
    }

    /// <summary>free pointer;   (gives memory from new back to the heap)</summary>
    public sealed class FreeStmt : Stmt
    {
        public Expr Pointer { get; set; } = null!;
        public MethodSymbol? Releaser { get; set; }

        /// <summary>
        /// A ptr to a struct that owns objects (they're freed with it), or to one that has an
        /// interface or an interface itself (its block starts before it).
        /// </summary>
        public StructSymbol? Owner { get; set; }
    }

    /// <summary>unsafe ... ;;   (no bounds checks inside)</summary>
    public sealed class UnsafeStmt : Stmt
    {
        public List<Stmt> Body { get; } = new();
    }

    /// <summary>locked guard ... ;;   (the body runs holding a lock, which goes back on every way out)</summary>
    public sealed class LockedStmt : Stmt
    {
        public Expr Lock { get; set; } = null!;
        public List<Stmt> Body { get; } = new();
    }

    public enum AtomicOp { Add, Subtract, Swap, CompareSwap }

    /// <summary>atomic x++ n; atomic x-- n; atomic x is v; atomic x is v when old;   (one indivisible step on memory)</summary>
    public sealed class AtomicStmt : Stmt
    {
        public Expr Target { get; set; } = null!;
        public AtomicOp Op { get; init; }
        public Expr Value { get; set; } = null!;
        public Expr? Expected { get; set; }
    }

    /// <summary>atomic x is v when old, as a value: true if x was old (and is v now), in one step</summary>
    public sealed class AtomicExpr : Expr
    {
        public Expr Target { get; set; } = null!;
        public Expr Value { get; set; } = null!;
        public Expr Expected { get; set; } = null!;
    }

    /// <summary>call [target is] Name[: args];</summary>
    public sealed class CallStmt : Stmt
    {
        public Expr? ResultTarget { get; set; }
        public string Callee { get; init; } = "";
        public Span CalleeSpan { get; init; }

        /// <summary>A method variable reached through an index or field: call handlers:i: key;</summary>
        public Expr? CalleeTarget { get; set; }
        public List<Expr> Arguments { get; } = new();

        public object? Resolved { get; set; } // MethodSymbol, BuiltinFunction or RawBlockDecl
    }

    /// <summary>break;  (leave the innermost while loop)</summary>
    public sealed class BreakStmt : Stmt { }

    /// <summary>continue;  (go on with the next round of the innermost while loop)</summary>
    public sealed class ContinueStmt : Stmt { }

    /// <summary>return;  or  return value;  (leave the method early)</summary>
    public sealed class ReturnStmt : Stmt
    {
        public Expr? Value { get; set; }
    }

    public sealed class IfStmt : Stmt
    {
        public Expr Condition { get; init; } = null!;
        public List<Stmt> Then { get; } = new();

        /// <summary>An elif becomes a nested IfStmt as the only statement of Else.</summary>
        public List<Stmt>? Else { get; set; }
    }

    /// <summary>
    /// while cond ... ;;
    /// while type i: start; cond; step; ... ;;
    /// </summary>
    public sealed class WhileStmt : Stmt
    {
        public VarDecl? Init { get; init; }
        public Expr Condition { get; init; } = null!;
        public Stmt? Step { get; set; }
        public List<Stmt> Body { get; } = new();
    }

    /// <summary>
    /// while each x in list / ... / ;;  runs the body for each element in order. x is a copy of
    /// the element, or for objects and structs the element itself (borrowed).
    /// </summary>
    public sealed class WhileEachStmt : Stmt
    {
        public VarDecl Element { get; init; } = null!;
        public VarDecl Index { get; init; } = null!;
        public Expr Array { get; set; } = null!;
        public List<Stmt> Body { get; } = new();

        /// <summary>
        /// Made for `if list has x when ...`: it looks for the first such x and stops there, and
        /// x is in sight after it too, in the block around it, which is where the if's own
        /// statements are.
        /// </summary>
        public bool Finds { get; init; }

        /// <summary>Set by the binder: the element at the index (list:i).</summary>
        public Expr? Current { get; set; }

        /// <summary>Set by the binder: copies Current into the element, for anything but objects.</summary>
        public Stmt? Fetch { get; set; }
    }

    /// <summary>dest takes source;  dest gets source's object without copying, and source is left empty.</summary>
    public sealed class TakesStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public Expr Source { get; init; } = null!;

        /// <summary>Set by the binder.</summary>
        public StructSymbol? Struct { get; set; }

        /// <summary>
        /// Set by the binder when the target is inside the source if their indexes come to the
        /// same element (nodes:a.left takes nodes:b): the part of the target that's the source's
        /// place then, and it's an error when it runs if it is.
        /// </summary>
        public Expr? Inside { get; set; }
    }

    public enum ObjectAssignKind
    {
        /// <summary>a is b: b's values are copied into a's memory.</summary>
        Copy,

        /// <summary>a is (Make: 1): the call's new object is handed to a.</summary>
        Move,

        /// <summary>a.next is empty: the object is freed.</summary>
        Clear,
    }

    /// <summary>Made by the binder from `x is value` when x is an object or a struct.</summary>
    public sealed class ObjectAssignStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public Expr Value { get; init; } = null!;
        public ObjectAssignKind Kind { get; init; }
        public StructSymbol Struct { get; init; } = null!;

        /// <summary>The target holds an object PHI owns (a new variable or field), so it can be allocated or freed.</summary>
        public bool TargetOwned { get; init; }
    }

    public enum AssignOp { Set, Add, Subtract, Multiply, Divide, Modulo, Power }

    /// <summary>x is 5;  x = 5;  x++ 2;  x-- y;  x** 3;  x// 2;  x%% 2;  x++;  x--;</summary>
    public sealed class AssignStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public AssignOp Op { get; init; }
        public Expr Value { get; set; } = null!;

        /// <summary>
        /// The right side read as a list, as log reads it, when that isn't just Value: in
        /// `line is 'Ln ' n;` two values, and in `s is '!' -3;` also two. Only a str takes more
        /// than one; a number keeps Value (where `n -1` subtracts).
        /// </summary>
        public List<Expr>? Values { get; set; }

        /// <summary>Value is the whole right side (nothing came after it).</summary>
        public bool ValueIsWhole { get; init; } = true;

        /// <summary>x++; or x--; with no value written.</summary>
        public bool Bare { get; init; }
    }

    /// <summary>
    /// Made by the binder from `s is a b c;` or `s++ a b;` when s is a str: each value is
    /// written into s as text (numbers in decimal), one after another, cut to fit.
    /// </summary>
    public sealed class StringBuildStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public List<Expr> Parts { get; } = new();

        /// <summary>Add to the end of what s holds (s++ ...), instead of starting it again.</summary>
        public bool Append { get; init; }

        /// <summary>
        /// Set by the binder: strs among the values that can be the target itself, by indexes that
        /// come to the same element (texts:i++ texts:j) or by another name for it (two parameters
        /// given one str, one object's field through two refs). When one is, as it runs (their text
        /// is in the same place), the values are built into a text of their own first and that is
        /// stored, so each is read as it was.
        /// (When the binder can tell that one is, Parts is already that one text: a TextExpr.)
        /// </summary>
        public List<Expr> AsideWhen { get; } = new();
    }

    /// <summary>
    /// when x  /  is a b  ...  ;;  /  else  ...  ;;  / ;;
    /// The first branch with a value equal to x runs (x is worked out once); else when none does.
    /// </summary>
    public sealed class WhenStmt : Stmt
    {
        public Expr Subject { get; set; } = null!;
        public List<WhenBranch> Branches { get; } = new();
        public List<Stmt>? Else { get; set; }
    }

    public sealed class WhenBranch : Node
    {
        public List<Expr> Values { get; } = new();
        public List<Stmt> Body { get; } = new();

        /// <summary>
        /// A when on an interface value: is Player p picks the branch when it holds a Player.
        /// Set by the binder (the parser can't tell is Player p from is LEFT RIGHT).
        /// </summary>
        public string? TypeName { get; set; }
        public Span TypeSpan { get; set; }
        public StructSymbol? Struct { get; set; }
    }

    /// <summary>
    /// ('Hello ' name): one text, built from the values in the parentheses the way s is a b;
    /// builds a str (numbers written out). It goes anywhere a value goes, as one value.
    /// </summary>
    public sealed class TextExpr : Expr
    {
        public List<Expr> Parts { get; } = new();
    }

    /// <summary>
    /// if call Load: path throws err: true when the call throws an error (a throw, or one PHI
    /// finds, like an index out of range), which then stops there instead of the program.
    /// It's an if's whole condition, and err is the error inside the if (a VarDecl the parser
    /// puts first in Then).
    /// </summary>
    public sealed class ThrowsExpr : Expr
    {
        public CallStmt Call { get; init; } = null!;
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }

        /// <summary>
        /// A variable of the statement's own for the call's answer, when the method called says
        /// which answers mean it failed ([end: value throws below 0]): the parser declares it,
        /// and the binder gives it the answer's type and makes it the call's target.
        /// </summary>
        public VarDecl? Answer { get; init; }

        /// <summary>
        /// What runs after the call, still inside the guard, for such a method (the binder
        /// makes it): the answer goes where the call said, and one that means it failed is
        /// thrown, which this guard catches as it does any error.
        /// </summary>
        public List<Stmt> After { get; } = new();

        /// <summary>What runs before the call, inside the guard: see <see cref="Expr.First"/>.</summary>
        public List<Stmt> Before { get; } = new();
    }

    /// <summary>
    /// [end: value throws below 0]: the answers of a method that say it failed. An answer is
    /// compared with one value known when it's built: below 0, atmost 0, is not Saved.OK, or
    /// just the value (false, 0, -1), which is `is` that value. A guard (if call ... throws
    /// err) catches such an answer as it catches a throw; a call that isn't guarded gets the
    /// answer as it always did.
    /// </summary>
    public sealed class FailTest : Node
    {
        public BinaryOp Op { get; init; }
        public Expr Value { get; init; } = null!;

        /// <summary>As it's written after throws: below 0, false, is not Saved.OK.</summary>
        public string Words { get; init; } = "";

        /// <summary>The value, once the binder has worked it out.</summary>
        public long? Constant { get; set; }
        public bool Bound { get; set; }
    }

    /// <summary>What a has test compares: see <see cref="HasExpr"/>.</summary>
    public enum HasKind { Numbers, Texts, Objects, Structs, Text, Character }

    /// <summary>
    /// list has x: true when an array holds that value (compared as is compares them);
    /// text has 'abc': true when the text is in it (or a chr, that character).
    /// </summary>
    /// <summary>
    /// list has x when x.score is 0: is there an element the condition holds for? Only as the
    /// whole condition of an if, which the parser makes a search of (Parser.FindFirst): x is
    /// the first such element inside the if, and the else is for when there's none.
    /// </summary>
    public sealed class HasWhenExpr : Expr
    {
        public Expr Collection { get; init; } = null!;
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }
        public Expr Condition { get; init; } = null!;
    }

    public sealed class HasExpr : Expr
    {
        public Expr Collection { get; init; } = null!;
        public Expr Value { get; set; } = null!;
        public HasKind Kind { get; set; }
    }

    /// <summary>
    /// value is Player p: true when the interface value holds a Player. As an if's whole
    /// condition, p is that Player inside the if (a VarDecl the parser puts first in Then).
    /// </summary>
    public sealed class IsTypeExpr : Expr
    {
        public Expr Value { get; set; } = null!;
        public string TypeName { get; init; } = "";
        public Span TypeSpan { get; init; }
        public string Name { get; init; } = "";
        public Span NameSpan { get; init; }

        /// <summary>The if declares the name (it's the whole condition).</summary>
        public bool Declares { get; set; }
        public StructSymbol? Struct { get; set; }
    }

    /// <summary>
    /// Made by the binder from `list++ a b;` when list is [atmost N]: each value is added at the
    /// end. With no values (`list++;`) one element of zeros is added, to fill in by its fields.
    /// </summary>
    public sealed class AppendStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public List<Expr> Values { get; } = new();
    }

    /// <summary>
    /// Made by the binder for `list++ other;` when the elements are copied as their bytes
    /// (numbers, pointers, method values, structs): Count of Source's elements, from its start,
    /// added to Target's end in one copy, after making room once (an atmost Target: an index
    /// error unless they fit). Count is the variable the binder kept Source's count in before
    /// anything was added, so list++ list; copies what it had.
    /// </summary>
    public sealed class AppendArrayStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public Expr Source { get; init; } = null!;
        public Expr Count { get; init; } = null!;
    }

    /// <summary>
    /// Made by the binder from `b is a;` when both are arrays: every element is copied (objects
    /// and strs too), and an atmost target takes the source's count.
    /// </summary>
    public sealed class ArrayAssignStmt : Stmt
    {
        public Expr Target { get; init; } = null!;
        public Expr Source { get; init; } = null!;

        /// <summary>
        /// Set by the binder when one may be inside the other, or be the other (tree.kids:0.kids is
        /// tree.kids): the whole copy is made before the target changes.
        /// </summary>
        public bool Overlaps { get; init; }
    }

    /// <summary>
    /// Made by the binder from `list.len is n;` when list is [atmost N]: keeps the first n
    /// elements. It only shrinks, so elements dropped earlier can't come back.
    /// </summary>
    public sealed class SetLengthStmt : Stmt
    {
        public Expr Array { get; init; } = null!;
        public Expr Value { get; init; } = null!;
    }

    /// <summary>
    /// Made by the binder (Semantics.Lends): the slot lets go of the object it kept, which is freed now if it was let go of
    /// meanwhile, and keeps another, when there's one.
    /// </summary>
    public sealed class KeepStmt : Stmt
    {
        public Semantics.VariableSymbol Slot { get; init; } = null!;
        public Expr? Object { get; init; }
    }

    /// <summary>An object lent to a call: what keeps it, and how it's reached (null: it's what's given itself).</summary>
    public sealed class LentObject
    {
        public Semantics.VariableSymbol Slot { get; init; } = null!;
        public Expr? Object { get; init; }
    }

    // ---------------------------------------------------------------- expressions

    public abstract class Expr : Node
    {
        /// <summary>Filled in by the binder.</summary>
        public PhiType Type { get; set; } = PhiType.Error;

        /// <summary>
        /// What's worked out before it, once: set by the binder where an index that calls something is
        /// in a place that's read more than once (rows:(Next).items in rows:(Next).items has 3). The
        /// index is then a variable of the binder's own, and this sets it (Binder.Settle).
        /// </summary>
        public List<Stmt>? First { get; set; }

        /// <summary>Set for what a call is given that's an object the call may free, or is in one: it's kept until the call is done (see Semantics.Lends).</summary>
        public LentObject? Lent { get; set; }
    }

    public sealed class NumberExpr : Expr
    {
        public long Value { get; init; }

        /// <summary>Past what a long holds (like 0xFFFFFFFFFFFFFFFF): a u64, kept in Value's bits.</summary>
        public bool Unsigned64 { get; init; }
    }

    public sealed class DecimalExpr : Expr
    {
        public double Value { get; init; }
    }

    /// <summary>
    /// A string literal. <see cref="Value"/> is its bytes, one per char (0 to 255): text past
    /// ASCII is there as the bytes of its UTF-8, which is what a str holds.
    /// </summary>
    public sealed class StringExpr : Expr
    {
        public string Value { get; init; } = "";

        /// <summary>
        /// The literal as one character's number, where a number goes: a single byte's value
        /// ('a' is 97, '\xED' is 237), or the number of one character past ASCII ('é' is 233,
        /// though it's two bytes of text). Null when it's no characters, or more than one.
        /// </summary>
        public int? Character
        {
            get
            {
                if (Value.Length == 1) return Value[0];
                if (Value.Length is < 2 or > 4) return null;
                int first = Value[0];
                int size = first >= 0xF0 ? 4 : first >= 0xE0 ? 3 : first >= 0xC0 ? 2 : 0;
                if (size != Value.Length) return null;
                int code = first & (0xFF >> (size + 1));
                for (int i = 1; i < size; i++)
                {
                    if ((Value[i] & 0xC0) != 0x80) return null;
                    code = code << 6 | Value[i] & 0x3F;
                }
                // (written the long way round, a surrogate, or past the last character: not one)
                int least = size == 2 ? 0x80 : size == 3 ? 0x800 : 0x10000;
                return code < least || code > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF ? null : code;
            }
        }

        /// <summary>The text as it was written, for a message: its bytes read as UTF-8.</summary>
        public string Shown
        {
            get
            {
                byte[] bytes = Value.Select(c => (byte)c).ToArray();
                try { return new System.Text.UTF8Encoding(false, true).GetString(bytes); }
                catch (ArgumentException) { return Value; }   // bytes written with \xNN that aren't text
            }
        }
    }

    public sealed class BoolExpr : Expr
    {
        public bool Value { get; init; }
    }

    /// <summary>empty: no object, for `x.next is empty` and `x.next is not empty`.</summary>
    public sealed class EmptyExpr : Expr { }

    /// <summary>A name, possibly dotted: x, Colors.Black, days.len, task.id</summary>
    public sealed class NameExpr : Expr
    {
        public string Name { get; init; } = "";

        public Symbol? Symbol { get; set; }

        /// <summary>Written in parentheses, so it may be a call with no arguments: (OS.GetTicks).</summary>
        public bool InParens { get; set; }

        /// <summary>Set by the binder when the name in parentheses is a method rather than a variable.</summary>
        public CallExpr? Call { get; set; }
    }

    /// <summary>(Name: args)  a call used as a value</summary>
    public sealed class CallExpr : Expr
    {
        public string Callee { get; init; } = "";
        public Span CalleeSpan { get; init; }

        /// <summary>A method variable reached through an index or field: (handlers:i: key)</summary>
        public Expr? CalleeTarget { get; set; }
        public List<Expr> Arguments { get; } = new();

        public object? Resolved { get; set; } // MethodSymbol, BuiltinFunction or RawBlockDecl
    }

    /// <summary>array:index  (also pointer:index and str:index)</summary>
    public sealed class IndexExpr : Expr
    {
        public Expr Target { get; set; } = null!;
        public Expr Index { get; set; } = null!;

        /// <summary>Set by the binder when the index must be checked against this many elements.</summary>
        public int? CheckLimit { get; set; }

        /// <summary>
        /// Set by the binder when every value the index can have is in range (0 up to CheckLimit),
        /// as C#'s JIT leaves a check out only where it proves it can't fail: a counter of a loop
        /// that stops below the limit, a mask or a shift that fits. The check isn't made.
        /// </summary>
        public bool Proved { get; set; }

        /// <summary>Written in parentheses, (table:i): for a method that takes nothing that reads as a call, which an element isn't.</summary>
        public bool InParens { get; set; }
    }

    /// <summary>tasks:i.id   (a field of an indexed struct)</summary>
    public sealed class MemberExpr : Expr
    {
        public Expr Target { get; set; } = null!;
        public string Member { get; init; } = "";
        public Span MemberSpan { get; init; }

        public FieldSymbol? Field { get; set; }

        /// <summary>Written in parentheses, so it may be a struct method with no arguments: (boxes:i.Area).</summary>
        public bool InParens { get; set; }

        /// <summary>
        /// Made by the binder on a ref (lang/ref.phi's Ref&lt;Item&gt;): (parent.Live), where the
        /// object it refers to is, or call parent.To: ...; A field written after a ref in the
        /// source isn't one of these: it's a field of the object, reached through (ref.Live).
        /// </summary>
        public bool OfRef { get; init; }

        /// <summary>Set by the binder when the member is the struct's method rather than a field.</summary>
        public CallExpr? Call { get; set; }

        /// <summary>Set by the binder for .len or .max of an array field: the element count.</summary>
        public int? Count { get; set; }

        /// <summary>Set by the binder for .len of an [atmost N] field: read its count when run.</summary>
        public bool FilledLength { get; set; }

        /// <summary>Set by the binder for .len of a str field: its text is measured when run.</summary>
        public bool TextLength { get; set; }
    }

    /// <summary>addr x  (the address of a variable, element or method)</summary>
    public sealed class AddrExpr : Expr
    {
        public Expr Operand { get; init; } = null!;

        /// <summary>When the operand names a method or asm block.</summary>
        public string? CodeLabel { get; set; }

        /// <summary>The binder's own, for a struct where a parameter borrows one: not written, so not judged as if it were.</summary>
        public bool Borrows { get; init; }

        /// <summary>addr foreign Name: where outside code calls the method, the way it calls things.</summary>
        public bool Foreign { get; init; }

        /// <summary>The method, when the operand names one.</summary>
        public MethodSymbol? Method { get; set; }

        /// <summary>The operand is an object, whose address is the value it holds.</summary>
        public bool OfObject { get; set; }
    }

    /// <summary>
    /// Made by the binder for shape.Area, where shape is an interface: the address of the method
    /// of whichever struct the object is, from the type table kept just before it.
    /// </summary>
    public sealed class InterfaceMethodExpr : Expr
    {
        public Expr Receiver { get; init; } = null!;

        /// <summary>The interface, whose methods have their place in every type table.</summary>
        public StructSymbol Interface { get; init; } = null!;

        /// <summary>Which of its methods.</summary>
        public int Index { get; init; }
    }

    /// <summary>value as Type: the same bits, seen as another type (cut to fit a smaller number)</summary>
    public sealed class CastExpr : Expr
    {
        public Expr Operand { get; set; } = null!;
        public TypeRef TargetType { get; init; } = null!;

        /// <summary>The binder's own, into a type that holds every value the operand has: a number that's known still is.</summary>
        public bool SameValue { get; init; }
    }

    /// <summary>
    /// p as u8[count]: count elements starting at a pointer, as an array, for a method that takes
    /// one (u8 bytes[]), whose indexes are then checked against count as any array's are.
    /// </summary>
    public sealed class PointerViewExpr : Expr
    {
        public Expr Pointer { get; set; } = null!;
        public TypeRef ElementType { get; init; } = null!;
        public Expr Count { get; set; } = null!;
        /// <summary>It went to an array parameter, the one place it can go.</summary>
        public bool Passed { get; set; }
    }

    /// <summary>
    /// A vec made by the binder from what it's given: no lanes (zeros), one (that value in
    /// every lane) or one for each lane, in order. Each is a lane's type already.
    /// </summary>
    public sealed class VecExpr : Expr
    {
        public List<Expr> Lanes { get; } = new();
    }

    /// <summary>
    /// A number going to a variable, field, parameter or result of the other kind, made by the
    /// binder: a negative number to a u32, or a u32 of 2 billion or more to an int, is an error
    /// when it runs. (`as` makes a CastExpr, which keeps the bits and checks nothing.)
    /// </summary>
    public sealed class CheckedNumberExpr : Expr
    {
        public Expr Operand { get; set; } = null!;

        /// <summary>Where the number goes ("parameter 'h' of Edge"), for the error when it can't.</summary>
        public string What { get; set; } = "";
    }

    /// <summary>sizeof Type   or   sizeof variable   (bytes, known when the program is built)</summary>
    public sealed class SizeofExpr : Expr
    {
        /// <summary>Set for a type keyword or ptr&lt;T&gt;; otherwise the binder reads Operand.</summary>
        public TypeRef? TypeName { get; init; }
        public Expr? Operand { get; init; }

        /// <summary>Set by the binder.</summary>
        public long Value { get; set; }

        /// <summary>vec&lt;f32&gt;.len: how many lanes the type has, rather than its bytes.</summary>
        public bool Lanes { get; init; }
    }

    /// <summary>new Type   or   new Type[count]   (32-bit kernels: memory from the heap, zeroed)</summary>
    public sealed class NewExpr : Expr
    {
        public TypeRef ElementType { get; init; } = null!;
        public Expr? Count { get; set; }

        /// <summary>Set by the binder: the number of bytes to ask for, and the method that allocates.</summary>
        public Expr Bytes { get; set; } = null!;
        public MethodSymbol? Allocator { get; set; }

        /// <summary>
        /// A struct that has an interface: what's made says which struct it is, in the word before
        /// it, as an object PHI makes does, so an interface's ref can hold it and free finds its block.
        /// </summary>
        public StructSymbol? Typed { get; set; }
    }

    /// <summary>in port, inw port, ind port</summary>
    public sealed class InExpr : Expr
    {
        public int Size { get; init; } = 1;
        public Expr Port { get; set; } = null!;
    }

    public enum UnaryOp { Negate, Not, BitNot }

    public sealed class UnaryExpr : Expr
    {
        public UnaryOp Op { get; init; }
        public Expr Operand { get; set; } = null!;
    }

    public enum BinaryOp
    {
        Add, Subtract, Multiply, Divide, Modulo, Power,
        BitAnd, BitOr, BitXor, ShiftLeft, ShiftRight,
        Equal, NotEqual, Less, LessEqual, Greater, GreaterEqual,
        And, Or,
    }

    public sealed class BinaryExpr : Expr
    {
        public BinaryOp Op { get; set; }
        public Expr Left { get; set; } = null!;
        public Expr Right { get; set; } = null!;

        /// <summary>
        /// Written `x exists`: there is one. Read as x >= 0, which is what it is for a number
        /// (an index, a count, a handle: what a method that found nothing gives as -1); the
        /// binder makes it x is not empty for an object and x is not 0 for a pointer.
        /// </summary>
        public bool Exists { get; init; }

        /// <summary>Set by the binder when two objects (or an object and empty) are compared.</summary>
        public StructSymbol? ObjectCompare { get; set; }

        /// <summary>Set by the binder when two whole arrays are compared, element by element.</summary>
        public bool ArrayCompare { get; set; }

        public bool IsComparison => Op is >= BinaryOp.Equal and <= BinaryOp.GreaterEqual;
        public bool IsLogical => Op is BinaryOp.And or BinaryOp.Or;

        /// <summary>
        /// An int (or i8 or i16) and a u32 compared as i64s, as the binder has them when the int may
        /// be below 0 and the u32 past int's top: the two 32-bit values, and whether the int is the
        /// left. A 32-bit program needn't do 64-bit work for it: an int below 0 is the less, and
        /// otherwise the two compare as u32s.
        /// </summary>
        public bool MixedSignCompare(out Expr signed, out Expr unsigned, out bool signedLeft)
        {
            signed = unsigned = null!;
            signedLeft = false;
            if (!IsComparison || ArrayCompare || ObjectCompare != null) return false;
            if (Left is not CastExpr { Type.Kind: TypeKind.I64, Type.IsArray: false } l
                || Right is not CastExpr { Type.Kind: TypeKind.I64, Type.IsArray: false } r) return false;
            static bool Signed(Expr e) => !e.Type.IsArray && e.Type.Kind is TypeKind.I8 or TypeKind.I16 or TypeKind.I32;
            static bool Unsigned(Expr e) => !e.Type.IsArray && e.Type.Kind == TypeKind.U32;
            if (Signed(l.Operand) && Unsigned(r.Operand)) (signed, unsigned, signedLeft) = (l.Operand, r.Operand, true);
            else if (Unsigned(l.Operand) && Signed(r.Operand)) (signed, unsigned, signedLeft) = (r.Operand, l.Operand, false);
            else return false;
            return true;
        }

        /// <summary>
        /// What a MixedSignCompare gives when its int is below 0 (and so the less of the two).
        /// </summary>
        public bool HoldsWhenSignedNegative(bool signedLeft) => Op switch
        {
            BinaryOp.Equal => false,
            BinaryOp.NotEqual => true,
            BinaryOp.Less or BinaryOp.LessEqual => signedLeft,
            _ => !signedLeft,
        };
    }
}
