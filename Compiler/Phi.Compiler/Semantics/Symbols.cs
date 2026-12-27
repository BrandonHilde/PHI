using Phi.Compiler.Syntax;

namespace Phi.Compiler.Semantics
{
    public enum TypeKind { Error, Void, I8, U8, I16, U16, I32, U32, Bool, Str, Pointer, Struct, Method, Object, Enum, I64, U64, F16, F32, F64, Chr, Lock, Vec }

    /// <summary>What a method takes and returns, for method&lt;...&gt; types.</summary>
    public sealed class MethodSignature
    {
        public IReadOnlyList<PhiType> Parameters { get; }
        public PhiType Result { get; }

        /// <summary>For each parameter: a str into (method&lt;str into&gt;), the caller's own text.</summary>
        public IReadOnlyList<bool> Into { get; }

        public MethodSignature(IReadOnlyList<PhiType> parameters, PhiType result, IReadOnlyList<bool>? into = null)
        {
            Parameters = parameters;
            Result = result;
            Into = into ?? parameters.Select(_ => false).ToList();
        }

        public override bool Equals(object? other) =>
            other is MethodSignature s && s.Result == Result && s.Parameters.SequenceEqual(Parameters) && s.Into.SequenceEqual(Into);

        public override int GetHashCode() => Parameters.Aggregate(Result.GetHashCode(), (h, p) => h * 31 + p.GetHashCode());

        public override string ToString() =>
            $"method<{string.Join(" ", Parameters.Select((p, i) => Into[i] ? $"{p} into" : p.ToString()))}{(Result.Kind == TypeKind.Void ? "" : ": " + Result)}>";
    }

    /// <summary>A call through a method variable: its value is the address to call.</summary>
    public sealed class PointerCall
    {
        public Expr Target { get; init; } = null!;
        public MethodSignature Signature { get; init; } = null!;
    }

    /// <summary>
    /// int is i32 and byt is u8; bln is 8-bit 0/1; str is a zero-terminated byte buffer with a
    /// fixed capacity; ptr&lt;T&gt; is a 32-bit linear address; structs are packed (no padding).
    /// An Object is a struct reached through the address it lives at (a `new` variable or
    /// field, an `at` variable, a struct parameter): it's used like the struct itself.
    /// <see cref="Length"/> is the element count for arrays and 0 for everything else.
    /// A <see cref="Filled"/> array (name[atmost N]) has room for Length elements and keeps how
    /// many are in it in a u32 right after them, so its elements are where any array's are.
    /// A str with <see cref="Room"/> is text kept in place (a struct's str name: [24] or
    /// chr name[24]): Room bytes, the text and the zero that ends it.
    /// </summary>
    public sealed record PhiType(TypeKind Kind, int Length = 0, PhiType? Pointee = null, StructSymbol? Struct = null,
                                 MethodSignature? Signature = null, bool Filled = false, EnumSymbol? Enum = null,
                                 bool Open = false, int Room = 0, PhiType? Lane = null)
    {
        public static readonly PhiType Error = new(TypeKind.Error);
        public static readonly PhiType Void = new(TypeKind.Void);
        public static readonly PhiType I8 = new(TypeKind.I8);
        public static readonly PhiType U8 = new(TypeKind.U8);
        public static readonly PhiType I16 = new(TypeKind.I16);
        public static readonly PhiType U16 = new(TypeKind.U16);
        public static readonly PhiType I32 = new(TypeKind.I32);
        public static readonly PhiType U32 = new(TypeKind.U32);
        public static readonly PhiType Bool = new(TypeKind.Bool);
        public static readonly PhiType Str = new(TypeKind.Str);
        public static readonly PhiType I64 = new(TypeKind.I64);
        public static readonly PhiType U64 = new(TypeKind.U64);
        public static readonly PhiType F16 = new(TypeKind.F16);

        /// <summary>A character: a byte that log and str building write as its character, not its number.</summary>
        public static readonly PhiType Chr = new(TypeKind.Chr);

        /// <summary>A lock (lock guard;): a u32, 0 while it's free, that locked blocks take and give back.</summary>
        public static readonly PhiType Lock = new(TypeKind.Lock);
        public static readonly PhiType F32 = new(TypeKind.F32);
        public static readonly PhiType F64 = new(TypeKind.F64);

        public static PhiType Int => I32;
        public static PhiType Byte => U8;
        public static PhiType PointerTo(PhiType pointee) => new(TypeKind.Pointer, Pointee: pointee);
        public static PhiType Of(StructSymbol s) => new(TypeKind.Struct, Struct: s);
        public static PhiType MethodOf(MethodSignature s) => new(TypeKind.Method, Signature: s);
        public static PhiType ObjectOf(StructSymbol s) => new(TypeKind.Object, Struct: s);
        public static PhiType EnumOf(EnumSymbol e) => new(TypeKind.Enum, Enum: e);

        /// <summary>
        /// vec&lt;T&gt;: as many Ts as a vector register holds, worked on by one instruction each
        /// (VecBytes: 16, an SSE2 register, so 16 u8s, 8 i16s, 4 f32s, 2 f64s). T is a whole
        /// number or an f32 or f64. It's a value, copied whole, 16 bytes on a multiple of 16.
        /// </summary>
        public static PhiType VecOf(PhiType lane) => new(TypeKind.Vec, Lane: lane);

        /// <summary>How many bytes a vec is: one SSE2 register (a wider build may make it more).</summary>
        public const int VecBytes = 16;

        /// <summary>A vec&lt;T&gt;: several numbers worked on at once.</summary>
        public bool IsVec => !IsArray && Kind == TypeKind.Vec;

        /// <summary>A vec's number of lanes (16 / its element's size).</summary>
        public int Lanes => Kind == TypeKind.Vec ? VecBytes / Lane!.ElementSize : 0;

        /// <summary>The types a vec's lanes can be: whole numbers of any size, f32 and f64.</summary>
        public static bool CanBeLane(PhiType t) =>
            !t.IsArray && t.Kind is TypeKind.I8 or TypeKind.U8 or TypeKind.I16 or TypeKind.U16 or TypeKind.I32 or TypeKind.U32
                or TypeKind.I64 or TypeKind.U64 or TypeKind.F32 or TypeKind.F64;

        /// <summary>Text of up to <paramref name="characters"/> characters, kept in place.</summary>
        public static PhiType TextOf(int characters) => new(TypeKind.Str, Room: characters + 1);

        /// <summary>A str kept in place, like a struct's str field: its value is where its text is.</summary>
        public bool IsInlineText => IsString && Room > 0;

        /// <summary>
        /// A struct's new str field: text that grows on the heap, which the struct owns. The field
        /// is laid out like a str variable that grows: the text's address (0 while it's empty),
        /// then its room.
        /// </summary>
        public static readonly PhiType HeapText = new(TypeKind.Str, Room: -1);
        public bool IsHeapText => IsString && Room < 0;

        public bool IsArray => Length > 0 || Open;

        /// <summary>
        /// An array parameter of any length (int numbers[]): where its elements are, how many there
        /// are, and the most the caller's array holds (three u32s), known when it runs.
        /// </summary>
        public PhiType OpenOf() => this with { Length = 0, Filled = false, Open = true };
        public bool IsError => Kind == TypeKind.Error;
        public bool IsString => !IsArray && Kind == TypeKind.Str;
        public bool IsPointer => !IsArray && Kind == TypeKind.Pointer;

        /// <summary>A ptr&lt;u8&gt; or ptr&lt;chr&gt;: the address of zero-terminated text, written out as that text.</summary>
        public bool IsTextPointer => IsPointer && (Pointee == U8 || Pointee == Chr);
        public bool IsStruct => !IsArray && Kind == TypeKind.Struct;

        /// <summary>A struct reached through its address: x.field works on it like on a struct.</summary>
        public bool IsObject => !IsArray && Kind == TypeKind.Object;

        /// <summary>An array of objects (new T name[N]): each element holds the address of one PHI owns.</summary>
        public bool IsObjectArray => IsArray && Kind == TypeKind.Object;

        /// <summary>The struct whose fields x.field reaches: for a struct or an object.</summary>
        public StructSymbol? Fields => IsStruct || IsObject ? Struct : null;

        /// <summary>The address of a method that can be called: method&lt;int: int&gt;.</summary>
        public bool IsMethod => !IsArray && Kind == TypeKind.Method;

        /// <summary>A single value that fits in a register: integers, bln, pointers and enums.</summary>
        public bool IsNumeric => !IsArray && Kind is >= TypeKind.I8 and <= TypeKind.Bool or TypeKind.Pointer or TypeKind.Enum or TypeKind.Chr;

        /// <summary>A chr: written as a character in text.</summary>
        public bool IsChar => !IsArray && Kind == TypeKind.Chr;

        /// <summary>
        /// A 64-bit integer (i64, u64). Not IsNumeric: it takes two registers (edx:eax), so only
        /// code that knows that handles it, and a 32-bit place takes one only through `as`.
        /// </summary>
        public bool IsWide => !IsArray && Kind is TypeKind.I64 or TypeKind.U64;

        /// <summary>
        /// A floating point number (f16, f32, f64). Not IsNumeric: it's worked on in the FPU
        /// (st0), and becomes a whole number only through `as`.
        /// </summary>
        public bool IsFloat => !IsArray && Kind is TypeKind.F16 or TypeKind.F32 or TypeKind.F64;

        /// <summary>One of an enum's values: a number that only its own names go into.</summary>
        public bool IsEnum => !IsArray && Kind == TypeKind.Enum;

        public bool IsSigned => Kind is TypeKind.I8 or TypeKind.I16 or TypeKind.I32 or TypeKind.Enum or TypeKind.I64;

        /// <summary>32-bit unsigned values: math and comparisons on them must be unsigned.</summary>
        public bool IsUnsigned32 => !IsArray && Kind is TypeKind.U32 or TypeKind.Pointer or TypeKind.Method;

        public PhiType Element => this with { Length = 0, Filled = false, Open = false };
        public PhiType ArrayOf(int length) => this with { Length = length };

        /// <summary>
        /// Bytes in an address for the program being compiled: 8 in 64-bit code, 4 otherwise. The
        /// binder sets it for each program (one at a time on a thread), so pointers, method values
        /// and objects' places, and the structs they're in, are laid out for where it runs.
        /// </summary>
        [ThreadStatic] static int addressSize;

        /// <summary>
        /// What a value of this type starts on a multiple of, in a struct (the one rule: each
        /// field on a multiple of this, and a struct's size one of its largest): a number, bln,
        /// chr, pointer, object or method value its own size; text kept in place 1 (it's bytes);
        /// text that grows, an array that grows and an array of texts' table an address's; an
        /// array its element's, and an atmost one's 4 at least (its count); a struct its own.
        /// </summary>
        public int Alignment
        {
            get
            {
                if (Open) return AddressSize;
                if (IsHeapText) return AddressSize;
                int element = Kind switch
                {
                    TypeKind.Str => Room > 0 ? 1 : AddressSize,
                    TypeKind.Struct => Struct!.Alignment,
                    _ => Math.Max(ElementSize, 1),
                };
                return Filled ? Math.Max(element, 4) : element;
            }
        }

        public static int AddressSize
        {
            get => addressSize == 0 ? 4 : addressSize;
            set => addressSize = value;
        }

        /// <summary>Bytes taken by one element in memory.</summary>
        public int ElementSize => Kind switch
        {
            TypeKind.I8 or TypeKind.U8 or TypeKind.Bool or TypeKind.Chr => 1,
            TypeKind.I16 or TypeKind.U16 => 2,
            TypeKind.Pointer or TypeKind.Method or TypeKind.Object => AddressSize,
            TypeKind.I32 or TypeKind.U32 => 4,
            TypeKind.Str => Room > 0 ? Room : Room < 0 ? 2 * AddressSize : AddressSize,  // arrays of strings hold pointers, texts kept in place, or text slots that grow
            TypeKind.Struct => Struct!.Size,
            TypeKind.Enum => 4,
            TypeKind.Lock => 4,
            TypeKind.I64 or TypeKind.U64 or TypeKind.F64 => 8,
            TypeKind.F32 => 4,
            TypeKind.F16 => 2,
            TypeKind.Vec => VecBytes,
            _ => 0,
        };

        /// <summary>Bytes taken by the whole value: every element, and a filled array's count.</summary>
        public int ByteSize => Open ? AddressSize + 8 : IsInlineText ? Room : IsHeapText ? 2 * AddressSize : Filled ? CountOffset + 4 : ElementSize * Math.Max(Length, 1);

        /// <summary>
        /// Where a filled array keeps its count, from the start of the array: after the elements,
        /// on a multiple of 4 (u8 buf[atmost 5] has it at 8). A filled array of texts that grow
        /// has each one's room after the table, then the count.
        /// </summary>
        public int CountOffset => TextTable ? 2 * AddressSize * Length
            : (ElementSize * Length + 3) / 4 * 4;

        /// <summary>An array of strs that each keep their text elsewhere: a table of their addresses.</summary>
        public bool TextTable => IsArray && Kind == TypeKind.Str && Room == 0;

        /// <summary>A type, or a struct's name, with the a or an that goes before it: a u8, an int, an f64 ("eff"), an Enemy.</summary>
        public static string An(object of)
        {
            string name = of.ToString()!;
            bool vowel = name.Length > 0 && "aeioAEIO".Contains(name[0]) || name.Length > 1 && name[0] == 'f' && char.IsAsciiDigit(name[1]);
            return (vowel ? "an " : "a ") + name;
        }

        public override string ToString()
        {
            string name = Kind switch
            {
                TypeKind.I8 => "i8",
                TypeKind.U8 => "u8",
                TypeKind.I16 => "i16",
                TypeKind.U16 => "u16",
                TypeKind.I32 => "int",
                TypeKind.U32 => "u32",
                TypeKind.Bool => "bln",
                TypeKind.Str => "str",
                TypeKind.Pointer => $"ptr<{Pointee}>",
                TypeKind.Struct or TypeKind.Object => Parser.RefWritten(Struct!.Name),     // (a Ref<Node> as it's written: ref Node)
                TypeKind.Enum => Enum!.Name,
                TypeKind.I64 => "i64",
                TypeKind.U64 => "u64",
                TypeKind.F16 => "f16",
                TypeKind.Chr => "chr",
                TypeKind.Lock => "lock",
                TypeKind.F32 => "f32",
                TypeKind.F64 => "f64",
                TypeKind.Vec => $"vec<{Lane}>",
                TypeKind.Method => Signature!.ToString(),
                TypeKind.Void => "nothing",
                _ => "?",
            };
            return Filled ? $"{name} array (at most {Length})" : IsArray ? $"{name} array" : name;
        }
    }

    public enum UnitKind
    {
        /// <summary>The 512-byte boot sector at 0x7C00 (16-bit).</summary>
        Boot,

        /// <summary>The OS classes, loaded right after the boot sector at 0x7E00 (16-bit).</summary>
        Os,

        /// <summary>The Kernel classes: a 32-bit protected-mode kernel at 0x10000.</summary>
        Kernel,

        /// <summary>The Program classes: a 32-bit user program (ring 3) at 0x40000000, run by a kernel.</summary>
        Program,
    }

    public abstract class Symbol
    {
        public string Name { get; init; } = "";
    }

    /// <summary>What a variable holding an object does with it.</summary>
    public enum Ownership
    {
        /// <summary>Not an object.</summary>
        None,

        /// <summary>new T x: PHI allocates it, and frees it when x goes away.</summary>
        Owned,

        /// <summary>new T x at address: memory that already exists; never allocated or freed.</summary>
        At,

        /// <summary>A struct parameter: the caller's object, for the length of the call.</summary>
        Borrowed,
    }

    public sealed class VariableSymbol : Symbol
    {
        public PhiType Type { get; set; } = PhiType.Error;

        /// <summary>The assembly label of the variable's storage.</summary>
        public string Label { get; set; } = "";

        public VarDecl Decl { get; init; } = null!;
        public UnitKind Unit { get; init; }
        public bool IsParameter { get; init; }
        public Ownership Ownership { get; set; }

        /// <summary>Declared inside a method (as a parameter or in its body).</summary>
        public bool IsLocal { get; set; }

        /// <summary>Array element count (1 for anything that isn't an array).</summary>
        public int Count => Type.IsArray ? Type.Length : 1;

        /// <summary>For str (and each element of a str array): bytes of storage, including the zero terminator.</summary>
        public int Capacity { get; set; }

        /// <summary>
        /// A str declared without a size, in a 32-bit kernel or a user program: its text is on the
        /// heap and grows as it's written, up to <see cref="Capacity"/> - 1 characters. Its own
        /// storage is two u32s: the text's address (0 until something is written) and its room.
        /// A class variable's constant text starts in the program's data instead; the top bit of
        /// its room says so, so it's never freed.
        /// </summary>
        public bool Grows { get; set; }

        /// <summary>
        /// A str parameter with no default (str into;): the caller's own text. It holds the address
        /// of two u32s, where the text is and its room, laid out like a str that grows keeps them.
        /// A caller whose str has a size passes room with the Fixed bit, so writing is cut to fit.
        /// </summary>
        public bool TextRef { get; set; }

        /// <summary>A str parameter with no default that the method writes into, or passes on to a method that does.</summary>
        public bool Written { get; set; }

        /// <summary>A class variable whose storage is in other code: a compiled library's, or one the final build compiles.</summary>
        public bool IsOutside { get; set; }

        /// <summary>
        /// A str array whose elements grow, in a 32-bit kernel or a user program. Its storage is the
        /// table of each element's text (so it's still a ptr&lt;ptr&lt;u8&gt;&gt;), then each element's
        /// room. An element starts in a buffer of <see cref="Capacity"/> bytes of its own (the top bit
        /// of its room says so) and moves to the heap when it needs more.
        /// </summary>
        public bool GrowingElements { get; set; }

        /// <summary>
        /// An array without a size (int scores[];), in a 32-bit kernel or a user program: like an
        /// array parameter, its storage is where its elements are (on the heap), how many there are,
        /// and the room there is; ++ makes more room as it's needed.
        /// </summary>
        public bool GrowingArray { get; set; }

        /// <summary>
        /// A parameter that's the address of something the caller has (a struct, self, an array's elements, a str to
        /// write in), which can be inside an element of an array that grows (see <see cref="Moves"/>).
        /// </summary>
        public bool HoldsPlace { get; set; }

        /// <summary>For one of those: the kinds of array it may be inside of that may move while the method runs.</summary>
        public ulong Within { get; set; }

        /// <summary>
        /// Values known at compile time, placed directly in the data. Each is a long, or a
        /// string for str elements. Null when the declaration has to run code instead.
        /// </summary>
        public List<object>? StaticValues { get; set; }

        /// <summary>True when the declaration must emit code where it appears.</summary>
        public bool NeedsInitCode { get; set; }

        /// <summary>The binder's own: it keeps an object that something else has, for as long as a call or a loop needs it (see <see cref="Lends"/>). It's given back, not freed.</summary>
        public bool KeepsObject { get; set; }
    }

    public sealed class ConstantSymbol : Symbol
    {
        public long Value { get; init; }
        public PhiType Type { get; init; } = PhiType.Int;
    }

    /// <summary>const f64 HALF: 0.5; : a number with a point, known when the program is built. Where it's used is that number, as if written there.</summary>
    public sealed class FloatConstantSymbol : Symbol
    {
        public double Value { get; init; }
        public PhiType Type { get; init; } = PhiType.F64;
    }

    /// <summary>x.len: the element count of an array, or the current length of a str; x.max: the most it can hold.</summary>
    /// <summary>
    /// One of a vec's own methods, a call's Resolved: (a.Min: b), (v.Sum). The vec it's called
    /// on is the call's first argument, then what it's given.
    /// </summary>
    public sealed class VecMethod
    {
        public string Name { get; init; } = "";
        public PhiType Vec { get; init; } = PhiType.Error;
        public PhiType Result { get; init; } = PhiType.Error;
    }

    public sealed class LengthSymbol : Symbol
    {
        /// <summary>An array parameter whose .len (or .max, with Max) is read when it runs.</summary>
        public VariableSymbol? Open { get; init; }
        public bool Max { get; init; }

        /// <summary>Known element count, for arrays.</summary>
        public int? Count { get; init; }

        /// <summary>The str whose length is measured at run time.</summary>
        public VariableSymbol? Str { get; init; }

        /// <summary>The [atmost N] array whose count is read at run time.</summary>
        public Expr? Filled { get; init; }

        /// <summary>The text kept in place (a str field) whose length is measured at run time.</summary>
        public Expr? Text { get; init; }

        /// <summary>A str parameter that's the caller's text (str into;), whose .max is read when it runs.</summary>
        public VariableSymbol? TextRef { get; init; }

        /// <summary>A struct's array field without a size, whose count (or room, with Max) is read when it runs.</summary>
        public Expr? View { get; init; }
    }

    /// <summary>task.id: a field reached from a variable by name, at a fixed offset.</summary>
    public sealed class FieldPathSymbol : Symbol
    {
        public VariableSymbol Root { get; init; } = null!;
        public int Offset { get; init; }
        public PhiType Type { get; init; } = PhiType.Error;
    }

    /// <summary>A field of the struct a struct method was called on, by name: self:0.field.</summary>
    public sealed class SelfFieldSymbol : Symbol
    {
        public VariableSymbol Self { get; init; } = null!;
        public int Offset { get; init; }
        public PhiType Type { get; init; } = PhiType.Error;
    }

    /// <summary>
    /// A field reached through one or more objects: start at Root's storage plus BaseOffset,
    /// then for each hop read the address stored there and add the hop. pt.x is Root pt, hops
    /// [x]; a.next.value is Root a, hops [next, value].
    /// </summary>
    public sealed class PathSymbol : Symbol
    {
        public VariableSymbol Root { get; init; } = null!;
        public int BaseOffset { get; init; }
        public List<int> Hops { get; init; } = new();
        public PhiType Type { get; init; } = PhiType.Error;
    }

    /// <summary>
    /// A `new` field inside a struct (directly or in an inline struct field): where, and of what.
    /// An array field without a size is one too, with its element type as Array: the struct owns
    /// the room its elements are in (and the objects in it, for objects), and Of is the element's
    /// struct for objects, otherwise <see cref="StructSymbol.Elements"/>.
    /// </summary>
    public readonly record struct OwnedSlot(int Offset, StructSymbol Of, PhiType? Array = null);

    /// <summary>enum.Name: its values by name, in the order they were written.</summary>
    public sealed class EnumSymbol : Symbol
    {
        public EnumDecl Decl { get; init; } = null!;
        public List<(string Name, long Value)> Members { get; } = new();
    }

    public sealed class StructSymbol : Symbol
    {
        public StructDecl Decl { get; init; } = null!;
        public List<FieldSymbol> Fields { get; } = new();
        public int Size { get; set; }
        public bool LayoutDone { get; set; }

        /// <summary>One of its objects may be lent (see <see cref="Lends"/>), so what frees one asks the heap first.</summary>
        public bool IsLent { get; set; }

        /// <summary>What it starts on a multiple of: its largest field's alignment (see PhiType.Alignment).</summary>
        public int Alignment { get; set; } = 1;

        /// <summary>
        /// Every object this struct owns, in address order: its `new` fields, including those of
        /// struct fields stored inside it. Freeing, copying or comparing one of these structs also
        /// frees, copies or compares these.
        /// </summary>
        public List<OwnedSlot> OwnedSlots { get; } = new();

        /// <summary>
        /// Whether OwnedSlots has been worked out (the binder's FindOwnedSlots, after every
        /// struct is laid out). Until then the list is empty whatever the struct owns.
        /// </summary>
        public bool OwnedSlotsFound { get; set; }

        /// <summary>
        /// Asked before OwnedSlots is worked out, this stops the compiler: an empty list would
        /// read as "owns nothing", and a check that relied on it would pass without a word
        /// (a struct's `Request items[];` did, until 561cd20). While structs are being laid
        /// out, the binder's WillOwnObjects is what to ask.
        /// </summary>
        public bool OwnsObjects => OwnedSlotsFound
            ? OwnedSlots.Count > 0
            : throw new InvalidOperationException($"what {Name} owns was asked before it was worked out");

        /// <summary>
        /// What an owned slot holds when it's a new str field's text rather than an object:
        /// freed, copied and compared as text.
        /// </summary>
        public static readonly StructSymbol Text = new() { Name = "_text", OwnedSlotsFound = true };

        /// <summary>
        /// The parts kept in its own bytes that can be the same and have other bytes in them: a str with
        /// a size (after its text's zero there's what's left of a longer one), an [atmost N] array (the
        /// same past its count), and arrays of these or of structs that have them. Those of a struct in it
        /// are among them, each with where it is. Comparing two structs compares these by their values.
        /// </summary>
        public List<(int Offset, PhiType Type)> LooseParts
        {
            get
            {
                if (looseParts != null) return looseParts;
                var parts = new List<(int, PhiType)>();
                foreach (FieldSymbol f in Fields)
                {
                    if (f.Type.IsStruct) parts.AddRange(f.Type.Struct!.LooseParts.Select(p => (f.Offset + p.Offset, p.Type)));
                    else if (IsLoose(f.Type)) parts.Add((f.Offset, f.Type));
                }
                return looseParts = parts;
            }
        }
        List<(int Offset, PhiType Type)>? looseParts;

        /// <summary>Whether two of a type, kept in place, can be the same with other bytes in them.</summary>
        public static bool IsLoose(PhiType t) =>
            t.IsInlineText || t.IsStruct && t.Struct!.LooseParts.Count > 0
            || t.IsArray && !t.Open && !t.TextTable && !t.IsObjectArray && (t.Filled || IsLoose(t.Element));

        /// <summary>What an owned array slot of numbers or structs (not objects) holds.</summary>
        public static readonly StructSymbol Elements = new() { Name = "_elements", OwnedSlotsFound = true };

        public FieldSymbol? Find(string name) => Fields.FirstOrDefault(f => f.Name == name);

        /// <summary>
        /// interface.Name: no fields of its own. A variable of it (always new) owns an object of
        /// any struct that has it, and its methods are called on whichever struct that is.
        /// </summary>
        public bool IsInterface => Decl?.IsInterface == true;

        /// <summary>The interfaces this struct has (struct.Circle has Shape).</summary>
        public List<StructSymbol> Interfaces { get; } = new();

        /// <summary>For an interface: the structs that have it, in the order they were declared.</summary>
        public List<StructSymbol> Members { get; } = new();

        /// <summary>
        /// For an interface: what each of its methods takes after self, and returns, taken from
        /// the first struct that has it (every other one must agree). Null until worked out.
        /// </summary>
        public List<MethodSignature?> Signatures { get; } = new();

        /// <summary>
        /// For an interface: where its methods start in a struct's type table, counted in
        /// methods, after every earlier interface's.
        /// </summary>
        public int TableStart { get; set; }

        /// <summary>
        /// A struct that has an interface: each of its objects on the heap keeps, just before it,
        /// the address of the struct's type table, so a Shape knows what it holds.
        /// </summary>
        public bool Typed => Interfaces.Count > 0;
    }

    public sealed class FieldSymbol : Symbol
    {
        public PhiType Type { get; set; } = PhiType.Error;
        public int Offset { get; set; }
    }

    public sealed class MethodSymbol : Symbol
    {
        public string Label { get; init; } = "";
        public MethodDecl Decl { get; init; } = null!;
        public UnitKind Unit { get; init; }
        public List<VariableSymbol> Parameters { get; } = new();

        /// <summary>The method's own variables (not its parameters), which live in its stack frame.</summary>
        public List<VariableSymbol> Locals { get; } = new();

        /// <summary>The methods whose code names this one (calls it, or takes its address).</summary>
        public HashSet<MethodSymbol> UsedBy { get; } = new();

        /// <summary>Named by a class's own code, or needed whoever calls it (an interface's method).</summary>
        public bool UsedOutsideMethods { get; set; }

        /// <summary>The values of its return statements, for working out <see cref="ResultCapacity"/>.</summary>
        public List<Expr> ReturnValues { get; } = new();

        /// <summary>
        /// For a method that returns a str: the bytes its result can take, including the zero.
        /// The caller gives it a buffer this big to copy the result into.
        /// </summary>
        public int ResultCapacity { get; set; }
        public PhiType ReturnType { get; set; } = PhiType.Void;

        /// <summary>
        /// The [end: value] has been bound, so ReturnType is known. A call can be bound before
        /// the method it calls, so this happens on first use (see Binder.ReturnTypeOf).
        /// </summary>
        public bool ResultBound { get; set; }
        public bool ResultBinding { get; set; }

        /// <summary>The [end: value] uses the method's own result, so its type was assumed to be a number.</summary>
        public bool ReturnTypeAssumed { get; set; }
        public bool IsHook { get; init; }
        public bool IsInterruptHandler { get; init; }

        /// <summary>Its code is elsewhere: in a compiled library, or one the final build compiles.</summary>
        public bool IsOutside { get; init; }

        /// <summary>The kinds of array that may move while it runs (see <see cref="Moves"/>): any, until that's worked out.</summary>
        public ulong Moves { get; set; } = Semantics.Moves.Any;

        /// <summary>
        /// One of its parameters may be inside an element of an array that moves while it runs: it has a second
        /// entry, for a caller that says where each is (see <see cref="Moves"/>).
        /// </summary>
        public bool TakesPlaces { get; set; }

        /// <summary>That entry.</summary>
        public string PlacesLabel => Label + PlacesEnd;

        /// <summary>Its code is built apart from what calls it, which looks whether it has that entry when it runs.</summary>
        public bool IsApart => IsOutside || Decl.IsCompiled;

        /// <summary>
        /// The program compiles it, and the library being built gives it something inside an element of an array
        /// that grows, or has its address (see <see cref="CompiledTarget.GivenPlaces"/>).
        /// </summary>
        public bool GivenPlaces { get; set; }
        public const string PlacesEnd = "$in";
    }
}
