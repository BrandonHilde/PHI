# One table of the intermediate form's instructions (Compiler/Phi.Compiler/CodeGen/Ir/Ir.cs and
# Compiler/phi/ir/ir.phi), which both sides' dumpers are made from: run it after an instruction's fields change,
# and it writes tools/port/dump/FormDump.cs and Compiler/phi/ir/formdump.phi. Each function is written whole: what
# it keeps in its frame, its values, its blocks in order and every field of every instruction, so two that are
# written the same are the same. A value is numbered by where it's first named, and a block by its place (the C#'s own
# numbers for them, which two can share once a method is put in where it's called, are written once each, beside them).
import os
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
# C#'s name = the port's : what it is (V a value, OP an operand, LO a list of them, QOP one that may not be there,
# I a number, QI one that may not be there, LI a list, B, QB, EN an enum's, LK a list of MemKinds, W a text that's a
# name, LIT one written in the program, D an f64, BL a block, CASES a when's, HELD the stores of what a loop holds,
# TY a type, NAME a struct, AT a place in the file, F a file, BYTES a vec's)
SPEC = '''
FConstI: Dst=dst:V Value=value:D
FBinI: Op=op:EN Dst=dst:V A=a:V B=b:V
X87I: Dst=dst:V A=a:V B=b:V Instruction=instruction:W Rounding=rounding:I
FNegI: Dst=dst:V A=a:V
ToFloatI: Dst=dst:V Src=src:V Signed=signed:B
ToWholeI: Dst=dst:V Src=src:V
VecI: Op=op:EN Dst=dst:V A=a:V B=b:V C=c:V Count=count:OP Lane=lane:EN To=to:EN
VecMakeI: Dst=dst:V Bytes=bytes:BYTES Lanes=lanes:LO Lane=lane:EN
VecGetI: Dst=dst:V A=a:V Index=index:OP Lane=lane:EN
VecSetI: Dst=dst:V A=a:V Index=index:OP Value=value:OP Lane=lane:EN
VecReduceI: Op=op:EN Dst=dst:V A=a:V B=b:V Lane=lane:EN
RoundF32I: Dst=dst:V Src=src:V Half=half:B
TextI: Op=op:EN Dst=dst:V A=a:V B=b:V Literal=literal:LIT Place=place:W Room=room:I Held=held:HELD
ArrayGrowI: View=view:V Count=count:V Size=size:I Texts=texts:B
SysCallI: Number=number:I Name=name:W Args=args:LO Dst=dst:V
AtomicI: Op=op:EN Address=address:V Value=value:OP Expected=expected:OP Bytes=bytes:I Dst=dst:V
GrowStoreI: Slot=slot:V Value=value:OP SourceIsString=source_is_string:B Append=append:B Unsigned=unsigned:B Known=known:QI MayCut=may_cut:B Length=length:W RoomOffset=room_offset:QI Rooms=rooms:W
TextReserveI: Dst=dst:V Slot=slot:V RoomOffset=room_offset:I Length=length:W Most=most:I More=more:V Append=append:B Held=held:HELD
TextBytesI: At=at_:V Src=src:V Count=count:I
TextIntI: Dst=dst:V At=at_:V Value=value:OP Unsigned=unsigned:B
TextEndI: At=at_:V Slot=slot:V Length=length:W
FixedStoreI: Dst=dst:V Room=room:I Value=value:OP SourceIsString=source_is_string:B Append=append:B Unsigned=unsigned:B MayCut=may_cut:B Held=held:HELD
ResultTextI: Dst=dst:V Value=value:V Grow=grow:B Room=room:I Held=held:HELD
CompareBytesI: Dst=dst:V A=a:V B=b:V Count=count:V
CopyBytesI: Dst=dst:V Src=src:V Count=count:V
AddrOfI: Dst=dst:V Of=of:V
InterfaceMethodI: Dst=dst:V Receiver=receiver:V Interface=interface_:NAME Index=index:I
HasTextI: Dst=dst:V Text=text:V Value=value:OP Character=character:B
StopI: Text=text:W Kind=kind:I At=at_:AT Held=held:HELD
ArrayRoutineI: Kind=kind:W Element=element:TY View=view:V Made=made:V
ExitI: Code=code:OP Held=held:HELD
NumberTextI: Dst=dst:V Value=value:OP Kind=kind:EN
FreeTextI: Place=place:W Value=value:V
ThrowI: Text=text:V At=at_:AT Held=held:HELD Kind=kind:I
PrintI: Kind=kind:EN Value=value:OP Literal=literal:LIT Label=label:W Serial=serial:B
RoutineI: Label=label:W
LineMark: Node=node:AT File=file:F
ConstI: Dst=dst:V Value=value:I
CopyI: Dst=dst:V Src=src:OP
BinI: Op=op:EN Dst=dst:V A=a:OP B=b:OP
UnI: Op=op:EN Dst=dst:V A=a:V
ExtendI: Dst=dst:V Src=src:V Signed=signed:B
NarrowI: Dst=dst:V Src=src:V Kind=kind:EN
SetCcI: Float=is_float:B Cond=cond:EN Dst=dst:V A=a:V B=b:OP
SelectI: Dst=dst:V Cond=cond:EN A=a:V B=b:OP TestMask=test_mask:QI IfTrue=if_true:OP IfFalse=if_false:OP PlusTrue=plus_true:I PlusFalse=plus_false:I
LoadI: Dst=dst:V Place=place:W Kind=kind:EN
StoreI: Place=place:W Src=src:OP Kind=kind:EN
ObjCallI: Kind=kind:W Struct=struct_:NAME Arg=arg:V Home=home:W Second=second:V Dst=dst:V
ObjectLineI: At=at_:AT
UnwindI: On=on:B
RawCallI: Label=label:W Dst=dst:V
LockI: Label=label:W At=at_:V Saved=saved:V
UnlockI: Label=label:W At=at_:V Saved=saved:V
LeaI: Dst=dst:V A=a:V Factor=factor:I Add=add:I
AddrI: Dst=dst:V Label=label:W
LoadIdxI: Dst=dst:V Base=base:V Index=index:OP Scale=scale:I Kind=kind:EN IndexSigned=index_signed:QB
StoreIdxI: Base=base:V Index=index:OP Scale=scale:I Src=src:OP Kind=kind:EN IndexSigned=index_signed:QB
SignCheckI: Held=held:HELD Value=value:V At=at_:AT Text=text:W
CallI: Label=label:W Routine=routine:B Outside=outside:B VariadicFrom=variadic_from:QI ResultKind=result_kind:EN Target=target:V Args=args:LO ArgKinds=arg_kinds:LK Dst=dst:V Result=result:EN StructInto=struct_into:V ArgCopies=arg_copies:LI StructKind=struct_kind:I StructSize=struct_size:I
CheckI: Held=held:HELD Index=index:V Limit=limit:I LimitValue=limit_value:V At=at_:AT
TryT: Body=body:BL Caught=caught:BL
CatchI: Record=record:W Caught=caught:BL
UncatchI: Record=record:W
CaughtI: Place=place:W
ZeroI: Place=place:W Size=size:I
SwitchT: Value=value:V Cases=case_values:CASES Default=default:BL
JumpT: Target=target:BL
BranchT: TestMask=test_mask:QI Float=is_float:B Cond=cond:EN A=a:V B=b:OP Then=then:BL Else=otherwise:BL
RetT: Value=value:QOP Wide=wide:B Pointer=pointer:B Float=is_float:B Vec=is_vec:B
'''

nodes = []
for line in SPEC.strip().split('\n'):
    name, rest = line.split(':', 1)
    fields = []
    for f in rest.split():
        cs, it = f.split('=')
        phi, kind = it.rsplit(':', 1)
        fields.append((cs, phi, kind))
    nodes.append((name, fields))
ENDS = ('TryT', 'SwitchT', 'JumpT', 'BranchT', 'RetT')

# ---------------------------------------------------------------- the C# side
c = '''// made by genir.py: a function of the intermediate form as text, to compare with the port's
using System.Text;
using Phi.Compiler;
using Phi.Compiler.CodeGen.Ir;
using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

static class FormDump
{
    static StringBuilder o = new();

    static void S(string? text)
    {
        o.Append(" '");
        // (a text's characters are its bytes)
        foreach (char b in text ?? "")
            if (b >= 32 && b < 127) o.Append(b); else o.Append('%').Append(((int)b).ToString("x2"));
        o.Append('\\'');
    }
    static void W(string? word) { if (string.IsNullOrEmpty(word)) o.Append(" -"); else o.Append(' ').Append(word); }
    static void LIT(string? text) { if (text == null) o.Append(" -"); else S(text); }
    static readonly Dictionary<VReg, int> values = new();
    static readonly Dictionary<Block, int> places = new();
    static void V(VReg? v)
    {
        if (v == null) { o.Append(" -"); return; }
        if (!values.TryGetValue(v, out int n)) values[v] = n = values.Count;
        o.Append(" v").Append(n);
    }
    static void OP(Opnd v) { if (v.IsImm) o.Append(" #").Append(v.Imm); else V(v.Reg); }
    static void QOP(Opnd? v) { if (v is Opnd its) OP(its); else o.Append(" -"); }
    static void I(long n) => o.Append(' ').Append(n);
    static void QI(long? n) { if (n is long its) I(its); else o.Append(" -"); }
    static void B(bool b) => o.Append(b ? " 1" : " 0");
    static void QB(bool? b) { if (b is bool its) B(its); else o.Append(" -"); }
    static void D(double d) => o.Append(' ').Append(BitConverter.DoubleToInt64Bits(d));
    static void BL(Block? b) { if (b == null) o.Append(" -"); else if (places.TryGetValue(b, out int n)) o.Append(" b").Append(n); else o.Append(" b?").Append(b.Id); }
    static void AT(Node? n) { if (n == null) o.Append(" -"); else I(n.Span.Start); }
    static void F(SourceFile? f) => W(f?.Path);
    static void NAME(StructSymbol? s) => W(s?.Name);
    static void TY(PhiType? t) => W(t?.ToString());
    static void LO(IEnumerable<Opnd> all) { o.Append(" ["); foreach (Opnd v in all) OP(v); o.Append(']'); }
    static void LI(IEnumerable<int> all) { o.Append(" ["); foreach (int n in all) I(n); o.Append(']'); }
    static void LK(IEnumerable<MemKind> all) { o.Append(" ["); foreach (MemKind k in all) I((int)k); o.Append(']'); }
    static void CASES(IEnumerable<(long Value, Block Target)> all) { o.Append(" ["); foreach (var (k, b) in all) { I(k); BL(b); } o.Append(']'); }
    static void HELD(IEnumerable<StoreI> all) { o.Append(" ["); foreach (StoreI s in all) { W(s.Place); OP(s.Src); I((int)s.Kind); } o.Append(']'); }
    static void BYTES(byte[]? b) { if (b == null) o.Append(" -"); else { o.Append(' '); foreach (byte x in b) o.Append(x.ToString("x2")); } }

    public static void Function(StringBuilder into, string name, IrFunction? fn, string why)
    {
        o = into;
        o.Append($"fn {name}");
        if (fn == null) { o.Append($": {why}\\n"); return; }
        o.Append($" homes {fn.Homes} unwind {fn.UnwindRecord} scratch");
        W(fn.Scratch);
        o.Append("\\n");
        foreach (string t in fn.OwnedTexts) o.Append($" text {t}\\n");
        foreach (var (home, objects) in fn.OwnedViews) o.Append($" view {home} {objects?.Name ?? "-"}\\n");
        foreach (var (slot, room) in fn.OwnedTableTexts) o.Append($" slot {slot} {room}\\n");
        foreach (var (home, its, _) in fn.Owned) o.Append($" owns {home} {its.Name}\\n");
        foreach (StructSymbol s in fn.TypeTables) o.Append($" type {s.Name}\\n");
        foreach (var (at, note) in fn.Notes) { o.Append(" note"); AT(at); o.Append($" {note}\\n"); }
        values.Clear();
        places.Clear();
        foreach (Block b in fn.Blocks) places[b] = places.Count;
        foreach (Block b in fn.Blocks)
        {
            o.Append($"b{places[b]}: {b.Id}\\n");
            foreach (Instr i in b.Instrs) One(i);
            End(b.End);
        }
        o.Append(" values");
        foreach (VReg v in values.Keys) o.Append(v.Vec ? " v" : v.Float ? " f" : v.Wide ? " w" : " n").Append(v.Id).Append(v.Pinned ? "!" : "");
        o.Append('\\n');
    }

    static void One(Instr i)
    {
        switch (i)
        {
'''
def cs(kind, name):
    if kind == 'EN': return 'I((int)n.%s);' % name
    return '%s(n.%s);' % (kind, name)
def cs_cases(which):
    s = ''
    for name, fields in which:
        s += '            case %s n: o.Append("  %s"); %s break;\n' % (name, name, ' '.join(cs(k, a) for a, _, k in fields))
    return s
c += cs_cases([n for n in nodes if n[0] not in ENDS])
c += '''            default: o.Append("  " + i.GetType().Name + "?"); break;
        }
        o.Append('\\n');
    }

    static void End(Terminator? t)
    {
        switch (t)
        {
            case null: o.Append("  -"); break;
'''
c += cs_cases([n for n in nodes if n[0] in ENDS])
c += '''            default: o.Append("  " + t.GetType().Name + "?"); break;
        }
        o.Append('\\n');
    }
}
'''
open(os.path.join(ROOT, 'tools/port/dump/FormDump.cs'), 'w').write(c)

# ---------------------------------------------------------------- the port's
p = '''# made by genir.py: a function of the intermediate form as text, to compare with the C#'s
use words;
use source;
use data.buffer;
use ir.ir;
use syntax.tree;
use semantics.types;
use semantics.symbols;

phi.FormDump:Library
{
	new Buffer out_;
	ref SourceFile file;            # whose places are being written, which the C# counts in UTF-16's units
	ref SourceFile own;
	ref IrFunction fn_;
	int names[];                    # each value's number here, and 1
	VReg named[];

	[A: ptr<u8> text: 0;]
		call out_.Add: text;
	[end]

	[S: Word word: Word.NONE;]
		call A: ' \\'';
		ptr<u8> text: (Words.Text: word);
		while int i: 0; i < (Words.Size: word); i++;
			if text:i >= ' ' and text:i < 127
				call out_.AddByte: text:i;
			;;
			else
				call out_.AddByte: '%';
				call out_.AddHex: text:i 2;
			;;
		;;
		call out_.AddByte: '\\'';
	[end]

	[W: Word word: Word.NONE;]
		if word is Word.NONE
			call A: ' -';
			return;
		;;
		call out_.AddByte: ' ';
		call A: (Words.Text: word);
	[end]

	[LIT: bln there: false; Word word: Word.NONE;]
		if not there call A: ' -';
		if there call S: word;
	[end]

	[V: VReg v;]
		if v is VReg.NONE
			call A: ' -';
			return;
		;;
		call A: ' v';
		while names.len <= v as int
			names++ 0;
		;;
		if names:(v as int) is 0
			named++ v;
			names:(v as int) is named.len;
		;;
		call out_.AddNumber: names:(v as int) - 1;
	[end]

	[OP: Opnd v;]
		if (Ir.IsImm: v)
			call A: ' #';
			call I64: (Ir.Imm: v);
			return;
		;;
		call V: (Ir.Reg: v);
	[end]

	[QOP: bln there: false; Opnd v;]
		if not there call A: ' -';
		if there call OP: v;
	[end]

	[I64: i64 n: 0;]
		str digits: n;
		call A: digits;
	[end]

	[I: i64 n: 0;]
		call out_.AddByte: ' ';
		call I64: n;
	[end]

	[QI: bln there: false; i64 n: 0;]
		if not there call A: ' -';
		if there call I: n;
	[end]

	[B: bln b: false;]
		if b call A: ' 1';
		if not b call A: ' 0';
	[end]

	[QB: bln there: false; bln b: false;]
		if not there call A: ' -';
		if there call B: b;
	[end]

	[D: f64 d: 0.0;]
		f64 kept: d;
		ptr<i64> bits: (addr kept) as ptr<i64>;
		call I: bits:0;
	[end]

	[BL: ref Block b;]
		if b is empty
			call A: ' -';
			return;
		;;
		call A: ' b';
		int place: b.place;
		if place < fn_.blocks.len
			if fn_.blocks:place is b
				call out_.AddNumber: place;
				return;
			;;
		;;
		call A: '?';
		call out_.AddNumber: b.id;
	[end]

	[AT: int at_: 0;]
		if at_ < 0
			call A: ' -';
			return;
		;;
		call I: (file.Units: at_);
	[end]

	[F: ref SourceFile f;]
		if f is empty
			call A: ' -';
			return;
		;;
		call W: f.path;
	[end]

	[NAME: ref StructSymbol s;]
		if s is empty
			call A: ' -';
			return;
		;;
		call W: s.name;
	[end]

	[TY: ptr<PhiType> t: 0;]
		if t is 0
			call A: ' -';
			return;
		;;
		call out_.AddByte: ' ';
		call A: (Types.Show: t);
	[end]

	[LO: Opnd all[];]
		call A: ' [';
		while each v in all
			call OP: v;
		;;
		call out_.AddByte: ']';
	[end]

	[LI: int all[];]
		call A: ' [';
		while each n in all
			call I: n;
		;;
		call out_.AddByte: ']';
	[end]

	[LK: MemKind all[];]
		call A: ' [';
		while each k in all
			call I: k as int;
		;;
		call out_.AddByte: ']';
	[end]

	[HELD: ref HeldStores held;]
		call A: ' [';
		if held exists
			while each s in held.stores
				call W: s.place;
				call OP: s.src;
				call I: s.kind as int;
			;;
		;;
		call out_.AddByte: ']';
	[end]

	[BYTES: bln there: false; ptr<u8> b: 0;]
		if not there
			call A: ' -';
			return;
		;;
		call out_.AddByte: ' ';
		while int k: 0; k < 16; k++;
			call out_.AddHex: b:k 2;
		;;
	[end]

	[Function: Word name: Word.NONE; ref SourceFile its; ref IrFunction fn; ptr<u8> why: 0;]
		file is its;
		own is its;
		call A: 'fn ';
		call A: (Words.Text: name);
		if fn is empty
			call A: ': ';
			call A: why;
			call A: '\\n';
			return;
		;;
		call A: ' homes';
		call I: fn.homes;
		call A: ' unwind';
		call I: fn.unwind_record;
		call A: ' scratch';
		call W: fn.scratch;
		call A: '\\n';
		while each t in fn.owned_texts
			call A: ' text';
			call W: t;
			call A: '\\n';
		;;
		while int k: 0; k < fn.owned_views.len; k++;
			call A: ' view';
			call W: fn.owned_views:k.home;
			call NAME: fn.owned_views:k.objects;
			call A: '\\n';
		;;
		while each t in fn.owned_table_texts
			call A: ' slot';
			call W: t.slot;
			call W: t.room;
			call A: '\\n';
		;;
		while int k: 0; k < fn.owned.len; k++;
			call A: ' owns';
			call W: fn.owned:k.home;
			call NAME: fn.owned:k.of;
			call A: '\\n';
		;;
		while each s in fn.type_tables
			call A: ' type';
			call W: s.name;
			call A: '\\n';
		;;
		while each n in fn.notes
			call A: ' note';
			call AT: n.at_;
			call W: n.note;
			call A: '\\n';
		;;
		names.len is 0;
		named.len is 0;
		fn_ is fn;
		call fn.Number;
		while each b in fn.blocks
			call A: 'b';
			call out_.AddNumber: b.place;
			call A: ':';
			call I: b.id;
			call A: '\\n';
			while each i in b.instrs
				ref Instr one: i;
				call One: one;
			;;
			call End_: b.finish;
		;;
		call A: ' values';
		while each v in named
			int k: v as int;
			if fn.values:k.is_vec
				call A: ' v';
			;;
			elif fn.values:k.is_float
				call A: ' f';
			;;
			elif fn.values:k.wide
				call A: ' w';
			;;
			else
				call A: ' n';
			;;
			call out_.AddNumber: fn.values:k.id;
			if fn.values:k.pinned
				call out_.AddByte: '!';
			;;
		;;
		call A: '\\n';
	[end]

'''
OPTIONAL = {'QI', 'QB', 'QOP', 'LIT', 'BYTES'}
def ph(kind, name):
    if kind == 'EN': return 'call I: n.%s as int;' % name
    if kind == 'CASES':
        return ('call A: \' [\';\n\t\t\t\twhile int k: 0; k < n.case_values.len; k++;\n\t\t\t\t\tcall I: n.case_values:k;\n'
                '\t\t\t\t\tcall BL: n.case_targets:k;\n\t\t\t\t;;\n\t\t\t\tcall out_.AddByte: \']\';')
    if kind in OPTIONAL: return 'call %s: n.has_%s %sn.%s;' % (kind, name, 'addr ' if kind == 'BYTES' else '', name)
    return 'call %s: n.%s;' % (kind, name)
def ph_method(method, base, which):
    s = '\t[%s: ref %s any;]\n\t\tif any is empty\n\t\t\tcall A: \'  -\\n\';\n\t\t\treturn;\n\t\t;;\n\t\twhen any\n' % (method, base)
    for name, fields in which:
        # (a line of a method put in where it's called is in that method's file)
        first = '\t\t\t\tfile is own;\n\t\t\t\tif n.file exists\n\t\t\t\t\tfile is n.file;\n\t\t\t\t;;\n' if name == 'LineMark' else ''
        s += '\t\t\tis %s n\n\t\t\t\tcall A: \'  %s\';\n%s\t\t\t;;\n' % (name, name, first + ''.join('\t\t\t\t%s\n' % ph(k, b) for _, b, k in fields))
    return s + '\t\t\telse\n\t\t\t\tcall A: \'  ?\';\n\t\t\t;;\n\t\t;;\n\t\tcall A: \'\\n\';\n\t[end]\n'
p += ph_method('One', 'Instr', [n for n in nodes if n[0] not in ENDS]) + '\n' + ph_method('End_', 'Terminator', [n for n in nodes if n[0] in ENDS]) + '}\n'
open(os.path.join(ROOT, 'Compiler/phi/ir/formdump.phi'), 'w').write(p)

# ---------------------------------------------------------------- what the port's own steps ask of every kind (the C# asks by reflection)
f = '''# made by genir.py: what each instruction has in its fields, in the order they're declared, for the steps the C# does by
# reflection (A64Generator's Rename and NoteWrites)
use words;
use ir.ir;
use ir.walk;

phi.FormFields:Library
{
	Word texts[];                   # Texts', until the next
	new Slots places;               # and Named's

	[Text: Word word: Word.NONE;]
		if word is not Word.NONE
			texts++ word;
		;;
	[end]

	# another's places as Named's
	[Take: Slots other;]
		places.list.len is 0;
		while each place in other.list
			places.list++ place;
		;;
	[end]

	[Held: ref HeldStores held;]
		if held is empty return;
		while each s in held.stores
			call Text: s.place;
		;;
	[end]

'''
def fields_method(name, about, say):
    s = '\t# %s\n\t[%s: ref Instr any;]\n\t\t%s\n\t\twhen any\n' % (about, name, 'texts.len is 0;' if name == 'Texts' else 'places.list.len is 0;')
    for node, fields in nodes:
        if node in ENDS: continue
        lines = [x for x in (say(kind, phi) for _, phi, kind in fields) if x]
        if lines: s += '\t\t\tis %s n\n' % node + ''.join('\t\t\t\t%s\n' % l for l in lines) + '\t\t\t;;\n'
    return s + '\t\t\telse\n\t\t\t;;\n\t\t;;\n\t[end]\n'
f += fields_method('Texts', 'every text among its fields, and the places it writes what a loop holds back to', lambda kind, name:
                   'call Text: n.%s;' % name if kind in ('W', 'LIT') else 'call Held: n.%s;' % name if kind == 'HELD' else '')
f += '\n' + fields_method('Named', 'the places of every value it names, what it makes among them', lambda kind, name:
                          'call places.V: addr n.%s;' % name if kind == 'V' else 'call places.O: addr n.%s;' % name if kind in ('OP', 'QOP')
                          else 'call places.H: n.%s;' % name if kind == 'HELD'
                          else 'while int k: 0; k < n.%s.len; k++;\n\t\t\t\t\tcall places.O: addr n.%s:k;\n\t\t\t\t;;' % (name, name) if kind == 'LO' else '')
f += '}\n'
open(ROOT + '/Compiler/phi/ir/fields.phi', 'w').write(f)
