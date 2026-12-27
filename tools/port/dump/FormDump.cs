// made by genir.py: a function of the intermediate form as text, to compare with the port's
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
        o.Append('\'');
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
        if (fn == null) { o.Append($": {why}\n"); return; }
        o.Append($" homes {fn.Homes} unwind {fn.UnwindRecord} scratch");
        W(fn.Scratch);
        o.Append("\n");
        foreach (string t in fn.OwnedTexts) o.Append($" text {t}\n");
        foreach (var (home, objects) in fn.OwnedViews) o.Append($" view {home} {objects?.Name ?? "-"}\n");
        foreach (var (slot, room) in fn.OwnedTableTexts) o.Append($" slot {slot} {room}\n");
        foreach (var (home, its, _) in fn.Owned) o.Append($" owns {home} {its.Name}\n");
        foreach (StructSymbol s in fn.TypeTables) o.Append($" type {s.Name}\n");
        foreach (var (at, note) in fn.Notes) { o.Append(" note"); AT(at); o.Append($" {note}\n"); }
        values.Clear();
        places.Clear();
        foreach (Block b in fn.Blocks) places[b] = places.Count;
        foreach (Block b in fn.Blocks)
        {
            o.Append($"b{places[b]}: {b.Id}\n");
            foreach (Instr i in b.Instrs) One(i);
            End(b.End);
        }
        o.Append(" values");
        foreach (VReg v in values.Keys) o.Append(v.Vec ? " v" : v.Float ? " f" : v.Wide ? " w" : " n").Append(v.Id).Append(v.Pinned ? "!" : "");
        o.Append('\n');
    }

    static void One(Instr i)
    {
        switch (i)
        {
            case FConstI n: o.Append("  FConstI"); V(n.Dst); D(n.Value); break;
            case FBinI n: o.Append("  FBinI"); I((int)n.Op); V(n.Dst); V(n.A); V(n.B); break;
            case X87I n: o.Append("  X87I"); V(n.Dst); V(n.A); V(n.B); W(n.Instruction); I(n.Rounding); break;
            case FNegI n: o.Append("  FNegI"); V(n.Dst); V(n.A); break;
            case ToFloatI n: o.Append("  ToFloatI"); V(n.Dst); V(n.Src); B(n.Signed); break;
            case ToWholeI n: o.Append("  ToWholeI"); V(n.Dst); V(n.Src); break;
            case VecI n: o.Append("  VecI"); I((int)n.Op); V(n.Dst); V(n.A); V(n.B); V(n.C); OP(n.Count); I((int)n.Lane); I((int)n.To); break;
            case VecMakeI n: o.Append("  VecMakeI"); V(n.Dst); BYTES(n.Bytes); LO(n.Lanes); I((int)n.Lane); break;
            case VecGetI n: o.Append("  VecGetI"); V(n.Dst); V(n.A); OP(n.Index); I((int)n.Lane); break;
            case VecSetI n: o.Append("  VecSetI"); V(n.Dst); V(n.A); OP(n.Index); OP(n.Value); I((int)n.Lane); break;
            case VecReduceI n: o.Append("  VecReduceI"); I((int)n.Op); V(n.Dst); V(n.A); V(n.B); I((int)n.Lane); break;
            case RoundF32I n: o.Append("  RoundF32I"); V(n.Dst); V(n.Src); B(n.Half); break;
            case TextI n: o.Append("  TextI"); I((int)n.Op); V(n.Dst); V(n.A); V(n.B); LIT(n.Literal); W(n.Place); I(n.Room); HELD(n.Held); break;
            case ArrayGrowI n: o.Append("  ArrayGrowI"); V(n.View); V(n.Count); I(n.Size); B(n.Texts); break;
            case SysCallI n: o.Append("  SysCallI"); I(n.Number); W(n.Name); LO(n.Args); V(n.Dst); break;
            case AtomicI n: o.Append("  AtomicI"); I((int)n.Op); V(n.Address); OP(n.Value); OP(n.Expected); I(n.Bytes); V(n.Dst); break;
            case GrowStoreI n: o.Append("  GrowStoreI"); V(n.Slot); OP(n.Value); B(n.SourceIsString); B(n.Append); B(n.Unsigned); QI(n.Known); B(n.MayCut); W(n.Length); QI(n.RoomOffset); W(n.Rooms); break;
            case TextReserveI n: o.Append("  TextReserveI"); V(n.Dst); V(n.Slot); I(n.RoomOffset); W(n.Length); I(n.Most); V(n.More); B(n.Append); HELD(n.Held); break;
            case TextBytesI n: o.Append("  TextBytesI"); V(n.At); V(n.Src); I(n.Count); break;
            case TextIntI n: o.Append("  TextIntI"); V(n.Dst); V(n.At); OP(n.Value); B(n.Unsigned); break;
            case TextEndI n: o.Append("  TextEndI"); V(n.At); V(n.Slot); W(n.Length); break;
            case FixedStoreI n: o.Append("  FixedStoreI"); V(n.Dst); I(n.Room); OP(n.Value); B(n.SourceIsString); B(n.Append); B(n.Unsigned); B(n.MayCut); HELD(n.Held); break;
            case ResultTextI n: o.Append("  ResultTextI"); V(n.Dst); V(n.Value); B(n.Grow); I(n.Room); HELD(n.Held); break;
            case CompareBytesI n: o.Append("  CompareBytesI"); V(n.Dst); V(n.A); V(n.B); V(n.Count); break;
            case CopyBytesI n: o.Append("  CopyBytesI"); V(n.Dst); V(n.Src); V(n.Count); break;
            case AddrOfI n: o.Append("  AddrOfI"); V(n.Dst); V(n.Of); break;
            case InterfaceMethodI n: o.Append("  InterfaceMethodI"); V(n.Dst); V(n.Receiver); NAME(n.Interface); I(n.Index); break;
            case HasTextI n: o.Append("  HasTextI"); V(n.Dst); V(n.Text); OP(n.Value); B(n.Character); break;
            case StopI n: o.Append("  StopI"); W(n.Text); I(n.Kind); AT(n.At); HELD(n.Held); break;
            case ArrayRoutineI n: o.Append("  ArrayRoutineI"); W(n.Kind); TY(n.Element); V(n.View); V(n.Made); break;
            case ExitI n: o.Append("  ExitI"); OP(n.Code); HELD(n.Held); break;
            case NumberTextI n: o.Append("  NumberTextI"); V(n.Dst); OP(n.Value); I((int)n.Kind); break;
            case FreeTextI n: o.Append("  FreeTextI"); W(n.Place); V(n.Value); break;
            case ThrowI n: o.Append("  ThrowI"); V(n.Text); AT(n.At); HELD(n.Held); I(n.Kind); break;
            case PrintI n: o.Append("  PrintI"); I((int)n.Kind); OP(n.Value); LIT(n.Literal); W(n.Label); B(n.Serial); break;
            case RoutineI n: o.Append("  RoutineI"); W(n.Label); break;
            case LineMark n: o.Append("  LineMark"); AT(n.Node); F(n.File); break;
            case ConstI n: o.Append("  ConstI"); V(n.Dst); I(n.Value); break;
            case CopyI n: o.Append("  CopyI"); V(n.Dst); OP(n.Src); break;
            case BinI n: o.Append("  BinI"); I((int)n.Op); V(n.Dst); OP(n.A); OP(n.B); break;
            case UnI n: o.Append("  UnI"); I((int)n.Op); V(n.Dst); V(n.A); break;
            case ExtendI n: o.Append("  ExtendI"); V(n.Dst); V(n.Src); B(n.Signed); break;
            case NarrowI n: o.Append("  NarrowI"); V(n.Dst); V(n.Src); I((int)n.Kind); break;
            case SetCcI n: o.Append("  SetCcI"); B(n.Float); I((int)n.Cond); V(n.Dst); V(n.A); OP(n.B); break;
            case SelectI n: o.Append("  SelectI"); V(n.Dst); I((int)n.Cond); V(n.A); OP(n.B); QI(n.TestMask); OP(n.IfTrue); OP(n.IfFalse); I(n.PlusTrue); I(n.PlusFalse); break;
            case LoadI n: o.Append("  LoadI"); V(n.Dst); W(n.Place); I((int)n.Kind); break;
            case StoreI n: o.Append("  StoreI"); W(n.Place); OP(n.Src); I((int)n.Kind); break;
            case ObjCallI n: o.Append("  ObjCallI"); W(n.Kind); NAME(n.Struct); V(n.Arg); W(n.Home); V(n.Second); V(n.Dst); break;
            case ObjectLineI n: o.Append("  ObjectLineI"); AT(n.At); break;
            case UnwindI n: o.Append("  UnwindI"); B(n.On); break;
            case RawCallI n: o.Append("  RawCallI"); W(n.Label); V(n.Dst); break;
            case LockI n: o.Append("  LockI"); W(n.Label); V(n.At); V(n.Saved); break;
            case UnlockI n: o.Append("  UnlockI"); W(n.Label); V(n.At); V(n.Saved); break;
            case LeaI n: o.Append("  LeaI"); V(n.Dst); V(n.A); I(n.Factor); I(n.Add); break;
            case AddrI n: o.Append("  AddrI"); V(n.Dst); W(n.Label); break;
            case LoadIdxI n: o.Append("  LoadIdxI"); V(n.Dst); V(n.Base); OP(n.Index); I(n.Scale); I((int)n.Kind); QB(n.IndexSigned); break;
            case StoreIdxI n: o.Append("  StoreIdxI"); V(n.Base); OP(n.Index); I(n.Scale); OP(n.Src); I((int)n.Kind); QB(n.IndexSigned); break;
            case SignCheckI n: o.Append("  SignCheckI"); HELD(n.Held); V(n.Value); AT(n.At); W(n.Text); break;
            case CallI n: o.Append("  CallI"); W(n.Label); B(n.Routine); B(n.Outside); QI(n.VariadicFrom); I((int)n.ResultKind); V(n.Target); LO(n.Args); LK(n.ArgKinds); V(n.Dst); I((int)n.Result); V(n.StructInto); LI(n.ArgCopies); I(n.StructKind); I(n.StructSize); break;
            case CheckI n: o.Append("  CheckI"); HELD(n.Held); V(n.Index); I(n.Limit); V(n.LimitValue); AT(n.At); break;
            case CatchI n: o.Append("  CatchI"); W(n.Record); BL(n.Caught); break;
            case UncatchI n: o.Append("  UncatchI"); W(n.Record); break;
            case CaughtI n: o.Append("  CaughtI"); W(n.Place); break;
            case ZeroI n: o.Append("  ZeroI"); W(n.Place); I(n.Size); break;
            default: o.Append("  " + i.GetType().Name + "?"); break;
        }
        o.Append('\n');
    }

    static void End(Terminator? t)
    {
        switch (t)
        {
            case null: o.Append("  -"); break;
            case TryT n: o.Append("  TryT"); BL(n.Body); BL(n.Caught); break;
            case SwitchT n: o.Append("  SwitchT"); V(n.Value); CASES(n.Cases); BL(n.Default); break;
            case JumpT n: o.Append("  JumpT"); BL(n.Target); break;
            case BranchT n: o.Append("  BranchT"); QI(n.TestMask); B(n.Float); I((int)n.Cond); V(n.A); OP(n.B); BL(n.Then); BL(n.Else); break;
            case RetT n: o.Append("  RetT"); QOP(n.Value); B(n.Wide); B(n.Pointer); B(n.Float); B(n.Vec); break;
            default: o.Append("  " + t.GetType().Name + "?"); break;
        }
        o.Append('\n');
    }
}
