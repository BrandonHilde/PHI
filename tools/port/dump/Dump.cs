// made by gen.py
using System.Text; using Phi.Compiler; using Phi.Compiler.Syntax;
public class Dump { public StringBuilder o=new(); int depth;
 void A(string s)=>o.Append(s);
 void W(string? s){ if(string.IsNullOrEmpty(s)) A(" -"); else { A(" "); A(s); } }
 void S(string s){ A(" '"); foreach(char c in s) if(c>=' '&&c<127) o.Append(c); else o.Append('%').Append(((int)c).ToString("x2")); A("'"); }
 void B(bool b)=>A(b?" y":" n"); void I(long n)=>A(" "+n); void H(double d)=>A(" "+BitConverter.DoubleToUInt64Bits(d).ToString("x"));
 void P(Span s)=>A(" "+s.Start+"-"+s.End);
 void Open(string name,Span s){ A("\n"); for(int i=0;i<depth;i++) A(" "); depth++; A(name); P(s); } void Close()=>depth--;
 void T(TypeRef? n){ if(n==null) A(" -"); else TypeRef(n); }
 void LE(List<Expr> l){ A(" ["+l.Count); foreach(var x in l) E(x); A("]"); } void LS(List<Stmt> l){ A(" ["+l.Count); foreach(var x in l) St(x); A("]"); }
 void TypeRef(TypeRef n){ Open("TypeRef",n.Span); W(n.Name); T(n.Pointee); B(n.FromParameter); A(" [" + n.Parameters.Count); foreach (var x in n.Parameters) T(x); A("]"); A(" [" + n.ParameterInto.Count); foreach (var x in n.ParameterInto) B(x); A("]"); T(n.Result); Close(); }
 void UseDecl(UseDecl n){ Open("UseDecl",n.Span); W(n.Path); Close(); }
 void ClassDecl(ClassDecl n){ Open("ClassDecl",n.Span); W(n.File.Path); W(n.Name); W(n.Base); P(n.BaseSpan); A(" [" + n.Methods.Count); foreach (var x in n.Methods) MethodDecl(x); A("]"); I(n.End); LS(n.Body); W(n.ForStruct?.Name); Close(); }
 void RawBlockDecl(RawBlockDecl n){ Open("RawBlockDecl",n.Span); W(n.File.Path); W(n.Language); W(n.Name); P(n.TextSpan); Close(); }
 void OutsideParameter(SysCallParameter n){ Open("OutsideParameter",n.Span); T(n.Type); W(n.Name); Close(); }
 void SysCallDecl(SysCallDecl n){ Open("SysCallDecl",n.Span); W(n.File.Path); W(n.Name); I(n.Number); A(" [" + n.Parameters.Count); foreach (var x in n.Parameters) OutsideParameter(x); A("]"); T(n.Result); Close(); }
 void LibraryUseDecl(LibraryUseDecl n){ Open("LibraryUseDecl",n.Span); W(n.File.Path); S(n.Path); A(" [" + n.Paths.Count); foreach (var x in n.Paths) S(x); A("]"); W(n.Name); W(n.PhiLibrary); P(n.PhiLibrarySpan); Close(); }
 void OutsideFunctionDecl(OutsideFunctionDecl n){ Open("OutsideFunctionDecl",n.Span); W(n.File.Path); W(n.Library); W(n.Name); A(" [" + n.Parameters.Count); foreach (var x in n.Parameters) OutsideParameter(x); A("]"); T(n.Result); if (n.Symbol == null) A(" -"); else S(n.Symbol); I(n.VariadicFrom ?? -1); Close(); }
 void StructDecl(StructDecl n){ Open("StructDecl",n.Span); W(n.File.Path); W(n.Name); A(" [" + n.Fields.Count); foreach (var x in n.Fields) FieldDecl(x); A("]"); A(" [" + n.Has.Count); foreach (var x in n.Has) { W(x.Name); P(x.Span); } A("]"); B(n.IsForeign); B(n.IsInterface); A(" [" + n.Methods.Count); foreach (var x in n.Methods) MethodDecl(x); A("]"); Close(); }
 void StructAlias(StructAlias n){ Open("StructAlias",n.Span); W(n.File.Path); W(n.Name); W(n.Target); Close(); }
 void EnumDecl(EnumDecl n){ Open("EnumDecl",n.Span); W(n.File.Path); W(n.Name); A(" [" + n.Members.Count); foreach (var x in n.Members) EnumMember(x); A("]"); Close(); }
 void EnumMember(EnumMember n){ Open("EnumMember",n.Span); W(n.Name); E(n.Value); Close(); }
 void FieldDecl(FieldDecl n){ Open("FieldDecl",n.Span); T(n.Type); B(n.Volatile); W(n.Name); E(n.Count); LE(n.MoreSizes); B(n.Filled); B(n.Unsized); B(n.IsNew); E(n.TextSize); P(n.Text); Close(); }
 void MethodDecl(MethodDecl n){ Open("MethodDecl",n.Span); W(n.Name); B(n.IsInterruptHandler); A(" [" + n.Parameters.Count); foreach (var x in n.Parameters) St(x); A("]"); LS(n.Body); E(n.Result); if (n.Fails == null) A(" -"); else FailTest(n.Fails); T(n.DeclaredResult); B(n.IsCompiled); I(n.DeclaredRoom); A(" [" + n.Writes.Count); foreach (var x in n.Writes) W(x); A("]"); W(n.Owner?.Name); B(n.OwnFile != null); I(n.End); Close(); }
 void FailTest(FailTest n){ Open("FailTest",n.Span); I((int)n.Op); E(n.Value); W(n.Words); Close(); }
 void StructTemplate(StructTemplate n){ Open("StructTemplate",n.Span); W(n.File.Path); W(n.Name); P(n.NameSpan); A(" [" + n.Parameters.Count); for (int i = 0; i < n.Parameters.Count; i++) { W(n.Parameters[i].Name); P(n.Parameters[i].Span); if (n.MustHave[i] is (string, Span) h) { W(h.Name); P(h.Span); } else A(" -"); } A("]"); I(n.StartToken); P(n.Text); Close(); }
 void MethodTemplate(MethodTemplate n){ Open("MethodTemplate",n.Span); W(n.File.Path); W(n.Owner?.Name); W(n.Name); P(n.NameSpan); A(" [" + n.Parameters.Count); for (int i = 0; i < n.Parameters.Count; i++) { W(n.Parameters[i].Name); P(n.Parameters[i].Span); if (n.MustHave[i] is (string, Span) h) { W(h.Name); P(h.Span); } else A(" -"); } A("]"); I(n.StartToken); if (n.Text is Span qText) P(qText); else A(" -"); if (n.Given == null) A(" -"); else { A(" [" + n.Given.Count); foreach (var x in n.Given) { W(x.Key); T(x.Value); } A("]"); } Close(); }
 void MethodTemplateUse(MethodTemplateUse n){ Open("MethodTemplateUse",n.Span); W(n.File.Path); W(n.Class); W(n.InClass); B(n.Exact); W(n.Template); A(" [" + n.Arguments.Count); foreach (var x in n.Arguments) T(x); A("]"); W(n.FullName); Close(); }
 void TemplateUse(TemplateUse n){ Open("TemplateUse",n.Span); W(n.File.Path); W(n.Template); A(" [" + n.Arguments.Count); foreach (var x in n.Arguments) T(x); A("]"); W(n.FullName); Close(); }
 void WhenBranch(WhenBranch n){ Open("WhenBranch",n.Span); LE(n.Values); LS(n.Body); Close(); }
 void St(Stmt? any){ switch(any){ case null: A(" -"); break;
  case VarDecl n: { Open("VarDecl",n.Span); T(n.Type); B(n.Volatile); W(n.Name); P(n.NameSpan); LE(n.Values); E(n.BufferSize); LE(n.MoreSizes); B(n.Filled); B(n.Unsized); B(n.SizeAfterColon); E(n.TextSize); E(n.EachOf); B(n.EachFinds); T(n.EachAs); B(n.IsNew); E(n.AtAddress); E(n.Narrows); if (n.Text is Span qText) P(qText); else A(" -"); Close(); break; }
  case ConstDecl n: { Open("ConstDecl",n.Span); T(n.Type); W(n.Name); P(n.NameSpan); E(n.Value); Close(); break; }
  case LogStmt n: { Open("LogStmt",n.Span); I((int)n.Target); LE(n.Values); Close(); break; }
  case AskStmt n: { Open("AskStmt",n.Span); E(n.Target); Close(); break; }
  case ExitStmt n: { Open("ExitStmt",n.Span); E(n.Code); Close(); break; }
  case ThrowStmt n: { Open("ThrowStmt",n.Span); LE(n.Values); Close(); break; }
  case OutStmt n: { Open("OutStmt",n.Span); I(n.Size); E(n.Port); E(n.Value); Close(); break; }
  case FreeStmt n: { Open("FreeStmt",n.Span); E(n.Pointer); Close(); break; }
  case UnsafeStmt n: { Open("UnsafeStmt",n.Span); LS(n.Body); Close(); break; }
  case LockedStmt n: { Open("LockedStmt",n.Span); E(n.Lock); LS(n.Body); Close(); break; }
  case AtomicStmt n: { Open("AtomicStmt",n.Span); E(n.Target); I((int)n.Op); E(n.Value); E(n.Expected); Close(); break; }
  case CallStmt n: { Open("CallStmt",n.Span); E(n.ResultTarget); W(n.Callee); P(n.CalleeSpan); E(n.CalleeTarget); LE(n.Arguments); Close(); break; }
  case BreakStmt n: { Open("BreakStmt",n.Span);  Close(); break; }
  case ContinueStmt n: { Open("ContinueStmt",n.Span);  Close(); break; }
  case ReturnStmt n: { Open("ReturnStmt",n.Span); E(n.Value); Close(); break; }
  case IfStmt n: { Open("IfStmt",n.Span); E(n.Condition); LS(n.Then); if (n.Else == null) A(" -"); else LS(n.Else); Close(); break; }
  case WhileStmt n: { Open("WhileStmt",n.Span); St(n.Init); E(n.Condition); St(n.Step); LS(n.Body); Close(); break; }
  case WhileEachStmt n: { Open("WhileEachStmt",n.Span); St(n.Element); St(n.Index); E(n.Array); LS(n.Body); B(n.Finds); Close(); break; }
  case TakesStmt n: { Open("TakesStmt",n.Span); E(n.Target); E(n.Source); Close(); break; }
  case AssignStmt n: { Open("AssignStmt",n.Span); E(n.Target); I((int)n.Op); E(n.Value); if (n.Values == null) A(" -"); else LE(n.Values); B(n.ValueIsWhole); B(n.Bare); Close(); break; }
  case WhenStmt n: { Open("WhenStmt",n.Span); E(n.Subject); A(" [" + n.Branches.Count); foreach (var x in n.Branches) WhenBranch(x); A("]"); if (n.Else == null) A(" -"); else LS(n.Else); Close(); break; }
  default: throw new Exception(any.GetType().Name); } }
 void E(Expr? any){ switch(any){ case null: A(" -"); break;
  case NumberExpr n: { Open("NumberExpr",n.Span); I(n.Value); B(n.Unsigned64); Close(); break; }
  case DecimalExpr n: { Open("DecimalExpr",n.Span); H(n.Value); Close(); break; }
  case StringExpr n: { Open("StringExpr",n.Span); S(n.Value); Close(); break; }
  case BoolExpr n: { Open("BoolExpr",n.Span); B(n.Value); Close(); break; }
  case EmptyExpr n: { Open("EmptyExpr",n.Span);  Close(); break; }
  case NameExpr n: { Open("NameExpr",n.Span); W(n.Name); B(n.InParens); Close(); break; }
  case CallExpr n: { Open("CallExpr",n.Span); W(n.Callee); P(n.CalleeSpan); E(n.CalleeTarget); LE(n.Arguments); Close(); break; }
  case IndexExpr n: { Open("IndexExpr",n.Span); E(n.Target); E(n.Index); B(n.InParens); Close(); break; }
  case MemberExpr n: { Open("MemberExpr",n.Span); E(n.Target); W(n.Member); P(n.MemberSpan); B(n.InParens); Close(); break; }
  case AddrExpr n: { Open("AddrExpr",n.Span); E(n.Operand); B(n.Foreign); Close(); break; }
  case CastExpr n: { Open("CastExpr",n.Span); E(n.Operand); T(n.TargetType); Close(); break; }
  case PointerViewExpr n: { Open("PointerViewExpr",n.Span); E(n.Pointer); T(n.ElementType); E(n.Count); Close(); break; }
  case SizeofExpr n: { Open("SizeofExpr",n.Span); T(n.TypeName); E(n.Operand); B(n.Lanes); Close(); break; }
  case NewExpr n: { Open("NewExpr",n.Span); T(n.ElementType); E(n.Count); Close(); break; }
  case InExpr n: { Open("InExpr",n.Span); I(n.Size); E(n.Port); Close(); break; }
  case AtomicExpr n: { Open("AtomicExpr",n.Span); E(n.Target); E(n.Value); E(n.Expected); Close(); break; }
  case TextExpr n: { Open("TextExpr",n.Span); LE(n.Parts); Close(); break; }
  case ThrowsExpr n: { Open("ThrowsExpr",n.Span); St(n.Call); W(n.Name); P(n.NameSpan); St(n.Answer); Close(); break; }
  case HasWhenExpr n: { Open("HasWhenExpr",n.Span); E(n.Collection); W(n.Name); P(n.NameSpan); E(n.Condition); Close(); break; }
  case HasExpr n: { Open("HasExpr",n.Span); E(n.Collection); E(n.Value); Close(); break; }
  case IsTypeExpr n: { Open("IsTypeExpr",n.Span); E(n.Value); W(n.TypeName); P(n.TypeSpan); W(n.Name); P(n.NameSpan); B(n.Declares); Close(); break; }
  case UnaryExpr n: { Open("UnaryExpr",n.Span); I((int)n.Op); E(n.Operand); Close(); break; }
  case BinaryExpr n: { Open("BinaryExpr",n.Span); I((int)n.Op); E(n.Left); E(n.Right); B(n.Exists); Close(); break; }
  default: throw new Exception(any.GetType().Name); } }
 public void Program(ProgramNode n){
  A("\nClasses ["+n.Classes.Count); foreach(var x in n.Classes) ClassDecl(x); A("]");
  A("\nRawBlocks ["+n.RawBlocks.Count); foreach(var x in n.RawBlocks) RawBlockDecl(x); A("]");
  A("\nSysCalls ["+n.SysCalls.Count); foreach(var x in n.SysCalls) SysCallDecl(x); A("]");
  A("\nLibraries ["+n.Libraries.Count); foreach(var x in n.Libraries) LibraryUseDecl(x); A("]");
  A("\nOutsideFunctions ["+n.OutsideFunctions.Count); foreach(var x in n.OutsideFunctions) OutsideFunctionDecl(x); A("]");
  A("\nStructs ["+n.Structs.Count); foreach(var x in n.Structs) StructDecl(x); A("]");
  A("\nStructAliases ["+n.StructAliases.Count); foreach(var x in n.StructAliases) StructAlias(x); A("]");
  A("\nEnums ["+n.Enums.Count); foreach(var x in n.Enums) EnumDecl(x); A("]");
  A("\nUses ["+n.Uses.Count); foreach(var x in n.Uses) UseDecl(x); A("]");
  A("\nTemplates ["+n.Templates.Count); foreach(var x in n.Templates) StructTemplate(x); A("]");
  A("\nTemplateUses ["+n.TemplateUses.Count); foreach(var x in n.TemplateUses) TemplateUse(x); A("]");
  A("\nMethodTemplates ["+n.MethodTemplates.Count); foreach(var x in n.MethodTemplates) MethodTemplate(x); A("]");
  A("\nMethodTemplateUses ["+n.MethodTemplateUses.Count); foreach(var x in n.MethodTemplateUses) MethodTemplateUse(x); A("]");
  B(n.TemplatesGaveUp); A("\n"); }
 public void Said(DiagnosticBag bag){ foreach(var d in bag.Items){ A(d.Severity==Severity.Warning?"warning":"error"); if(d.File!=null){ W(d.File.Path); P(d.Span); var (l,c)=d.File.GetLocation(d.Span.Start); A(" "+l+":"+c); } B(d.ForAUse); A(" "+d.Message.Replace("\0","")+"\n"); } }
}
