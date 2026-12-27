# One table of every node's fields, which both sides' dumpers are made from: run it after a node's
# fields change, and it writes tools/port/dump/Dump.cs and Compiler/phi/syntax/dump.phi.
import os
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SPEC='''
TypeRef: Name=name:W Pointee=pointee:T FromParameter=from_parameter:B Parameters=parameters:LT ParameterInto=parameter_into:LB Result=result:T
UseDecl: Path=path:W
ClassDecl: File=file:F Name=name:W Base=base:W BaseSpan=base:P Methods=methods:L.MethodDecl End=finish:O Body=body:LS ForStruct=for_struct:NAME
RawBlockDecl: File=file:F Language=language:W Name=name:W TextSpan=text:P
OutsideParameter: Type=type:T Name=name:W
SysCallDecl: File=file:F Name=name:W Number=number:I Parameters=parameters:L.OutsideParameter Result=result:T
LibraryUseDecl: File=file:F Path=path:S Paths=paths:LSTR Name=name:W PhiLibrary=phi_library:W PhiLibrarySpan=phi_library:P
OutsideFunctionDecl: File=file:F Library=library:W Name=name:W Parameters=parameters:L.OutsideParameter Result=result:T Symbol=symbol:SYM VariadicFrom=variadic_from:VAR
StructDecl: File=file:F Name=name:W Fields=fields:L.FieldDecl Has=has_interfaces:HAS IsForeign=is_foreign:B IsInterface=is_interface:B Methods=methods:L.MethodDecl
StructAlias: File=file:F Name=name:W Target=target:W
EnumDecl: File=file:F Name=name:W Members=members:L.EnumMember
EnumMember: Name=name:W Value=value:E
FieldDecl: Type=type:T Volatile=is_volatile:B Name=name:W Count=count:E MoreSizes=more_sizes:LE Filled=filled:B Unsized=unsized:B IsNew=is_new:B TextSize=text_size:E Text=text:P
MethodDecl: Name=name:W IsInterruptHandler=is_interrupt_handler:B Parameters=parameters:LV Body=body:LS Result=result:E Fails=fails:N.FailTest DeclaredResult=declared_result:T IsCompiled=is_compiled:B DeclaredRoom=declared_room:I Writes=writes:LW Owner=owner:NAME OwnFile=own_file:OWN End=finish:O
FailTest: Op=op:EN Value=value:E Words=words:W
StructTemplate: File=file:F Name=name:W NameSpan=name:P Parameters=parameters:TPS StartToken=start_token:I Text=text:P
MethodTemplate: File=file:F Owner=owner:NAME Name=name:W NameSpan=name:P Parameters=parameters:TPS StartToken=start_token:I Text=text:PQ Given=given:GIVEN
MethodTemplateUse: File=file:F Class=class_name:W InClass=in_class:W Exact=exact:B Template=template:W Arguments=arguments:LT FullName=full_name:W
TemplateUse: File=file:F Template=template:W Arguments=arguments:LT FullName=full_name:W
WhenBranch: Values=values:LE Body=body:LS
'''
STMT='''
VarDecl: Type=type:T Volatile=is_volatile:B Name=name:W NameSpan=name:P Values=values:LE BufferSize=buffer_size:E MoreSizes=more_sizes:LE Filled=filled:B Unsized=unsized:B SizeAfterColon=size_after_colon:B TextSize=text_size:E EachOf=each_of:E EachFinds=each_finds:B EachAs=each_as:T IsNew=is_new:B AtAddress=at_address:E Narrows=narrows:E Text=text:PQ
ConstDecl: Type=type:T Name=name:W NameSpan=name:P Value=value:E
LogStmt: Target=serial_only:EN Values=values:LE
AskStmt: Target=target:E
ExitStmt: Code=code:E
ThrowStmt: Values=values:LE
OutStmt: Size=size:I Port=port:E Value=value:E
FreeStmt: Pointer=pointer:E
UnsafeStmt: Body=body:LS
LockedStmt: Lock=guard:E Body=body:LS
AtomicStmt: Target=target:E Op=op:EN Value=value:E Expected=expected:E
CallStmt: ResultTarget=result_target:E Callee=callee:W CalleeSpan=callee:P CalleeTarget=callee_target:E Arguments=arguments:LE
BreakStmt:
ContinueStmt:
ReturnStmt: Value=value:E
IfStmt: Condition=condition:E Then=then:LS Else=otherwise:LSQ
WhileStmt: Init=init:ST Condition=condition:E Step=step:ST Body=body:LS
WhileEachStmt: Element=element:ST Index=index:ST Array=array:E Body=body:LS Finds=finds:B
TakesStmt: Target=target:E Source=source:E
AssignStmt: Target=target:E Op=op:EN Value=value:E Values=values:LEQ ValueIsWhole=value_is_whole:B Bare=bare:B
WhenStmt: Subject=subject:E Branches=branches:L.WhenBranch Else=otherwise:LSQ
'''
EXPR='''
NumberExpr: Value=value:I Unsigned64=unsigned64:B
DecimalExpr: Value=bits:D
StringExpr: Value=value:S
BoolExpr: Value=value:B
EmptyExpr:
NameExpr: Name=name:W InParens=in_parens:B
CallExpr: Callee=callee:W CalleeSpan=callee:P CalleeTarget=callee_target:E Arguments=arguments:LE
IndexExpr: Target=target:E Index=index:E InParens=in_parens:B
MemberExpr: Target=target:E Member=member:W MemberSpan=member:P InParens=in_parens:B
AddrExpr: Operand=operand:E Foreign=foreign_call:B
CastExpr: Operand=operand:E TargetType=target_type:T
PointerViewExpr: Pointer=pointer:E ElementType=element_type:T Count=count:E
SizeofExpr: TypeName=type_name:T Operand=operand:E Lanes=lanes:B
NewExpr: ElementType=element_type:T Count=count:E
InExpr: Size=size:I Port=port:E
AtomicExpr: Target=target:E Value=value:E Expected=expected:E
TextExpr: Parts=parts:LE
ThrowsExpr: Call=guarded:ST Name=name:W NameSpan=name:P Answer=answer:ST
HasWhenExpr: Collection=collection:E Name=name:W NameSpan=name:P Condition=condition:E
HasExpr: Collection=collection:E Value=value:E
IsTypeExpr: Value=value:E TypeName=type_name:W TypeSpan=type:P Name=name:W NameSpan=name:P Declares=declares:B
UnaryExpr: Op=op:EN Operand=operand:E
BinaryExpr: Op=op:EN Left=left:E Right=right:E Exists=exists_test:B
'''
# What the binder sets on them, written too once a program is bound (the dumpers' bound),
BOUND='''
VarDecl: EachOfText=each_of_text:W FieldValues=field_values:LS Source=source:ST Then=then:ST Symbol=symbol:VS
ThrowStmt: Kind=kind:I Text=text:E
FreeStmt: Releaser=releaser:NAME Owner=of:NAME
CallStmt: Resolved=resolved:CA
WhileEachStmt: Current=current:E Fetch=fetch:ST
TakesStmt: Struct=of:NAME Inside=inside:E
NameExpr: Symbol=symbol:SY Call=call_:MC
CallExpr: Resolved=resolved:CA
IndexExpr: CheckLimit=check_limit:LIM Proved=proved:B
MemberExpr: Field=field:NAME OfRef=of_ref:B Call=call_:MC Count=count:CNT FilledLength=filled_length:B TextLength=text_length:B
AddrExpr: CodeLabel=code_label:W Borrows=borrows:B Method=of_method:NAME OfObject=of_object:B
PointerViewExpr: Passed=passed:B
SizeofExpr: Value=value:I
NewExpr: Bytes=bytes:E Allocator=allocator:NAME Typed=typed:NAME
ThrowsExpr: After=after:LS
HasExpr: Kind=kind:EN
IsTypeExpr: Struct=of:NAME
BinaryExpr: ObjectCompare=object_compare:NAME ArrayCompare=array_compare:B
WhenBranch: TypeName=type_name:W Struct=of:NAME
'''
# and the nodes it makes.
STMT+='''ObjectAssignStmt: Target=target:E Value=value:E Kind=kind:EN Struct=of:NAME TargetOwned=target_owned:B
KeepStmt: Slot=slot:NAME Object=object:E
StringBuildStmt: Target=target:E Parts=parts:LE Append=append:B AsideWhen=aside_when:LE
AppendStmt: Target=target:E Values=values:LE
AppendArrayStmt: Target=target:E Source=source:E Count=count:E
ArrayAssignStmt: Target=target:E Source=source:E Overlaps=overlaps:B
SetLengthStmt: Array=array:E Value=value:E
'''
EXPR+='''VecExpr: Lanes=lanes:LE
CheckedNumberExpr: Operand=operand:E What=what:S
InterfaceMethodExpr: Receiver=receiver:E Interface=of:NAME Index=index:I
'''
PROGRAM='Classes=classes:ClassDecl RawBlocks=raw_blocks:RawBlockDecl SysCalls=sys_calls:SysCallDecl Libraries=libraries:LibraryUseDecl OutsideFunctions=outside_functions:OutsideFunctionDecl Structs=structs:StructDecl StructAliases=struct_aliases:StructAlias Enums=enums:EnumDecl Uses=uses:UseDecl Templates=templates:StructTemplate TemplateUses=template_uses:TemplateUse MethodTemplates=method_templates:MethodTemplate MethodTemplateUses=method_template_uses:MethodTemplateUse'
def parse(s):
    r=[]
    for l in s.strip().split('\n'):
        n,f=l.split(':',1); r.append((n,[(x.split('=')[0],x.split('=')[1].split(':')[0],x.split(':')[1]) for x in f.split()]))
    return r
decls,stmts,exprs,bound=parse(SPEC),parse(STMT),parse(EXPR),dict(parse(BOUND))
prog=[(x.split('=')[0],x.split('=')[1].split(':')[0],x.split(':')[1]) for x in PROGRAM.split()]
# ---- C#
cs={'W':'W(n.{0});','S':'S(n.{0});','B':'B(n.{0});','I':'I(n.{0});','O':'I(n.{0});','EN':'I((int)n.{0});','D':'H(n.{0});','T':'T(n.{0});','E':'E(n.{0});','ST':'St(n.{0});','P':'P(n.{0});',
 'PQ':'if (n.{0} is Span q{0}) P(q{0}); else A(" -");','F':'W(n.{0}.Path);','LT':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) T(x); A("]");','LB':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) B(x); A("]");',
 'LW':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) W(x); A("]");','LSTR':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) S(x); A("]");','LE':'LE(n.{0});','LEQ':'if (n.{0} == null) A(" -"); else LE(n.{0});','LS':'LS(n.{0});','LSQ':'if (n.{0} == null) A(" -"); else LS(n.{0});',
 'LV':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) St(x); A("]");','NAME':'W(n.{0}?.Name);','SYM':'if (n.{0} == null) A(" -"); else S(n.{0});','VAR':'I(n.{0} ?? -1);','OWN':'B(n.{0} != null);',
 'SY':'Sy(n.{0});','VS':'W(n.{0}?.Label);','CA':'Ca(n.{0});','MC':'if (n.{0} == null) A(" -"); else {{ A(" "+n.{0}.Type); Ca(n.{0}.Resolved); LE(n.{0}.Arguments); }}','LIM':'if (n.{0} is int q{0}) I(q{0}); else A(" -");','CNT':'if (n.{0} is int q{0}) I(q{0}); else A(" -");',
 'HAS':'A(" [" + n.{0}.Count); foreach (var x in n.{0}) {{ W(x.Name); P(x.Span); }} A("]");',
 'TPS':'A(" [" + n.{0}.Count); for (int i = 0; i < n.{0}.Count; i++) {{ W(n.{0}[i].Name); P(n.{0}[i].Span); if (n.MustHave[i] is (string, Span) h) {{ W(h.Name); P(h.Span); }} else A(" -"); }} A("]");',
 'GIVEN':'if (n.{0} == null) A(" -"); else {{ A(" [" + n.{0}.Count); foreach (var x in n.{0}) {{ W(x.Key); T(x.Value); }} A("]"); }}'}
def cs_bound(n):
    return ' if (bound) { '+' '.join(csf(p,k) for p,_,k in bound[n])+' }' if n in bound else ''
def csf(p,k):
    if k.startswith('L.'): return 'A(" [" + n.%s.Count); foreach (var x in n.%s) %s(x); A("]");'%(p,p,k[2:])
    if k.startswith('N.'): return 'if (n.%s == null) A(" -"); else %s(n.%s);'%(p,k[2:],p)
    return cs[k].format(p)
o='''// made by gen.py
using System.Text; using Phi.Compiler; using Phi.Compiler.Semantics; using Phi.Compiler.Syntax;
public class Dump { public StringBuilder o=new(); int depth; public bool bound;
 void A(string s)=>o.Append(s);
 void W(string? s){ if(string.IsNullOrEmpty(s)) A(" -"); else { A(" "); A(s); } }
 void S(string s){ A(" '"); foreach(char c in s) if(c>=' '&&c<127) o.Append(c); else o.Append('%').Append(((int)c).ToString("x2")); A("'"); }
 void B(bool b)=>A(b?" y":" n"); void I(long n)=>A(" "+n); void H(double d)=>A(" "+BitConverter.DoubleToUInt64Bits(d).ToString("x"));
 void P(Span s)=>A(" "+s.Start+"-"+s.End);
 void Open(string name,Span s){ A("\\n"); for(int i=0;i<depth;i++) A(" "); depth++; A(name); P(s); } void Close()=>depth--;
 // what a name was found to stand for, and what a call calls
 public void Sy(Symbol? s){ switch(s){ case null: A(" -"); break;
  case VariableSymbol v: A(" var"); W(v.Label); break;
  case ConstantSymbol c: A(" const "+c.Type); I(c.Value); break;
  case FloatConstantSymbol f: A(" const "+f.Type); H(f.Value); break;
  case LengthSymbol l: A(" len"); W(l.Open?.Label); B(l.Max); if(l.Count is int c2) I(c2); else A(" -"); W(l.Str?.Label); E(l.Filled); E(l.Text); W(l.TextRef?.Label); E(l.View); break;
  case FieldPathSymbol f: A(" field"); W(f.Root.Label); I(f.Offset); A(" "+f.Type); break;
  case SelfFieldSymbol f: A(" self"); W(f.Self.Label); I(f.Offset); A(" "+f.Type); break;
  case PathSymbol p: A(" path"); W(p.Root.Label); I(p.BaseOffset); foreach(int h in p.Hops) I(h); A(" "+p.Type); break;
  default: A(" "+s.GetType().Name); break; } }
 public void Ca(object? c){ switch(c){ case null: A(" -"); break;
  case MethodSymbol m: A(" method"); W(m.Name); break;
  case BuiltinFunction b: A(" builtin"); W(b.Name); break;
  case RawBlockDecl r: A(" block"); W(r.Language); W(r.Name); break;
  case SysCallDecl s: A(" sys"); W(s.Name); break;
  case OutsideFunctionDecl f: A(" outside"); W(f.Library); W(f.Name); break;
  case PointerCall p: A(" pointer "+p.Signature); E(p.Target); break;
  case VecMethod v: A(" vec"); W(v.Name); A(" "+v.Vec+" "+v.Result); break;
  default: A(" "+c.GetType().Name); break; } }
 void T(TypeRef? n){ if(n==null) A(" -"); else TypeRef(n); }
 void LE(List<Expr> l){ A(" ["+l.Count); foreach(var x in l) E(x); A("]"); } void LS(List<Stmt> l){ A(" ["+l.Count); foreach(var x in l) St(x); A("]"); }
'''
for n,f in decls:
    t='SysCallParameter' if n=='OutsideParameter' else n
    o+=' void %s(%s n){ Open("%s",n.Span); %s%s Close(); }\n'%(n,t,n,' '.join(csf(p,k) for p,_,k in f),cs_bound(n))
for fn,base,l in(('St','Stmt',stmts),('E','Expr',exprs)):
    o+=' void %s(%s? any){ switch(any){ case null: A(" -"); break;\n'%(fn,base)
    for n,f in l: o+='  case %s n: { Open("%s",n.Span);%s %s%s Close(); break; }\n'%(n,n,' if (bound) A(" "+n.Type);' if fn=='E' else '',' '.join(csf(p,k) for p,_,k in f),cs_bound(n))
    o+='  default: throw new Exception(any.GetType().Name); } }\n'
o+=' public void Program(ProgramNode n){\n'
for p,_,k in prog: o+='  A("\\n%s ["+n.%s.Count); foreach(var x in n.%s) %s(x); A("]");\n'%(p,p,p,k)
o+='  B(n.TemplatesGaveUp); A("\\n"); }\n'
o+=' public void Said(DiagnosticBag bag){ foreach(var d in bag.Items){ A(d.Severity==Severity.Warning?"warning":"error"); if(d.File!=null){ W(d.File.Path); P(d.Span); var (l,c)=d.File.GetLocation(d.Span.Start); A(" "+l+":"+c); } B(d.ForAUse); A(" "+d.Message.Replace("\\0","")+"\\n"); } }\n}\n'
open(os.path.join(ROOT, 'tools/port/dump/Dump.cs'), 'w').write(o)
# ---- PHI
ph={'W':'call W: n.{0};','S':'call S: n.{0};','B':'call B: n.{0};','I':'call I: n.{0};','O':'call O: n.{0};','EN':'call I: n.{0} as int;','D':'call H: n.{0};','T':'ref TypeRef {0}_: n.{0};\ncall T: {0}_;','E':'ref Expr {0}_: n.{0};\ncall E: {0}_;',
 'ST':'ref Stmt {0}_: empty;\nif n.{0} is not empty\n\t{0}_ is n.{0};\n;;\ncall St: {0}_;','P':'call P: n.{0}_start n.{0}_stop;','PQ':'if n.has_{0}\n\tcall P: n.{0}_start n.{0}_stop;\n;;\nelse\n\tcall A: \' -\';\n;;','F':'call F: n.{0};',
 'LT':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall T: x;\n;;\ncall A: \']\';','LB':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall B: x;\n;;\ncall A: \']\';',
 'LW':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall W: x;\n;;\ncall A: \']\';','LSTR':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall S: x;\n;;\ncall A: \']\';',
 'LE':'call LE: n.{0};','LEQ':'if n.has_{0}\n\tcall LE: n.{0};\n;;\nelse\n\tcall A: \' -\';\n;;','LS':'call LS: n.{0};','LSQ':'if n.has_else\n\tcall LS: n.{0};\n;;\nelse\n\tcall A: \' -\';\n;;',
 'LV':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tref Stmt one: x;\n\tcall St: one;\n;;\ncall A: \']\';','NAME':'if n.{0} is empty\n\tcall A: \' -\';\n;;\nelse\n\tcall W: n.{0}.name;\n;;',
 'SYM':'if n.has_{0}\n\tcall S: n.{0};\n;;\nelse\n\tcall A: \' -\';\n;;','VAR':'call I: n.{0};','OWN':'call B: n.{0} is not empty;',
 'SY':'ref Symbol {0}_: n.{0};\ncall Sy: {0}_;','VS':'if n.{0} is empty\n\tcall A: \' -\';\n;;\nelse\n\tcall W: n.{0}.label;\n;;','CA':'ref Callee {0}_: n.{0};\ncall Ca: {0}_;','MC':'if n.{0} is empty\n\tcall A: \' -\';\n;;\nelse\n\tcall Ty: n.{0}.head.type;\n\tref Callee {0}_: n.{0}.resolved;\n\tcall Ca: {0}_;\n\tcall LE: n.{0}.arguments;\n;;',
 'LIM':'if n.checked\n\tcall I: n.{0};\n;;\nelse\n\tcall A: \' -\';\n;;','CNT':'if n.has_{0}\n\tcall I: n.{0};\n;;\nelse\n\tcall A: \' -\';\n;;',
 'HAS':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall W: x.name;\n\tcall P: x.start x.stop;\n;;\ncall A: \']\';',
 'TPS':'call N: n.{0}.len;\nwhile each x in n.{0}\n\tcall W: x.name;\n\tcall P: x.start x.stop;\n\tif x.needs_interface\n\t\tcall W: x.interface_name;\n\t\tcall P: x.interface_start x.interface_stop;\n\t;;\n\telse\n\t\tcall A: \' -\';\n\t;;\n;;\ncall A: \']\';',
 'GIVEN':'if n.has_given\n\tcall N: n.{0}.len;\n\twhile each x in n.{0}\n\t\tcall W: x.name;\n\t\tref TypeRef its: x.type;\n\t\tcall T: its;\n\t;;\n\tcall A: \']\';\n;;\nelse\n\tcall A: \' -\';\n;;'}
def phf(p,k):
    if k.startswith('L.'): return 'call N: n.%s.len;\nwhile each x in n.%s\n\tcall %s: x;\n;;\ncall A: \']\';'%(p,p,k[2:])
    if k.startswith('N.'): return 'if n.%s is empty\n\tcall A: \' -\';\n;;\nelse\n\tcall %s: n.%s;\n;;'%(p,k[2:],p)
    return ph[k].format(p)
def ph_bound(n,d):
    return '\n'+ind('if bound\n'+'\n'.join(ind(phf(p,k),1) for _,p,k in bound[n])+'\n;;',d) if n in bound else ''
ind=lambda s,d:'\n'.join('\t'*d+l for l in s.split('\n'))
o='''# made by gen.py: a program's tree as text, to compare with the C#'s
use words;
use source;
use syntax.tree;
use data.buffer;
use semantics.types;
use semantics.symbols;
use semantics.builtins;
use semantics.state;

struct.Dump
{
	Buffer out_;
	int depth;
	ref SourceFile file;        # whose places are being written
	bln bound;                  # and what the binder made of it

	[A: ptr<u8> text: 0;]
		call out_.Add: text;
	[end]

	[W: Word word: Word.NONE;]
		if word is Word.NONE
			call out_.Add: ' -';
			return;
		;;
		call out_.AddByte: ' ';
		call out_.Add: (Words.Text: word);
	[end]

	[F: ref SourceFile its;]
		file is its;
		call W: its.path;
	[end]

	[S: Word word: Word.NONE;]
		call out_.Add: ' \\'';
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

	[B: bln yes: false;]
		if yes
			call out_.Add: ' y';
		;;
		else
			call out_.Add: ' n';
		;;
	[end]

	[I: i64 n: 0;]
		call out_.AddByte: ' ';
		call out_.AddNumber: n;
	[end]

	[O: int place: 0;]
		call I: (file.Units: place);
	[end]

	[N: int n: 0;]
		call out_.Add: ' [';
		call out_.AddNumber: n;
	[end]

	[H: u64 bits: 0;]
		call out_.AddByte: ' ';
		call out_.AddHex: bits 1;
	[end]

	[P: int start: 0; int stop: 0;]
		call out_.AddByte: ' ';
		call out_.AddNumber: (file.Units: start);
		call out_.AddByte: '-';
		call out_.AddNumber: (file.Units: stop);
	[end]

	[Open: ptr<u8> name: 0; int start: 0; int stop: 0;]
		call out_.AddByte: '\\n';
		call out_.AddRepeated: ' ' depth;
		depth++;
		call out_.Add: name;
		call P: start stop;
	[end]

	[Ty: ptr<PhiType> type: 0;]
		call out_.AddByte: ' ';
		if type is 0
			type is Types.error;
		;;
		call out_.Add: (Types.Show: type);
	[end]

	[Label: ref VariableSymbol v;]
		if v is empty
			call out_.Add: ' -';
			return;
		;;
		call W: v.label;
	[end]

	# what a name was found to stand for
	[Sy: ref Symbol s;]
		if s is empty
			call out_.Add: ' -';
			return;
		;;
		when s
			is VariableSymbol v
				call A: ' var';
				call W: v.label;
			;;
			is ConstantSymbol c
				call A: ' const';
				call Ty: c.type;
				call I: c.value;
			;;
			is FloatConstantSymbol f
				call A: ' const';
				call Ty: f.type;
				ptr<u64> bits: (addr f.value) as ptr<u64>;
				call H: bits:0;
			;;
			is LengthSymbol l
				call A: ' len';
				call Label: l.open_;
				call B: l.max;
				if l.has_count
					call I: l.count;
				;;
				else
					call A: ' -';
				;;
				call Label: l.text_of;
				ref Expr part: l.filled;
				call E: part;
				part is l.text;
				call E: part;
				call Label: l.text_ref;
				part is l.view;
				call E: part;
			;;
			is FieldPathSymbol f
				call A: ' field';
				call Label: f.root;
				call I: f.offset;
				call Ty: f.type;
			;;
			is SelfFieldSymbol f
				call A: ' self';
				call Label: f.self_;
				call I: f.offset;
				call Ty: f.type;
			;;
			is PathSymbol p
				call A: ' path';
				call Label: p.root;
				call I: p.base_offset;
				while each h in p.hops
					call I: h;
				;;
				call Ty: p.type;
			;;
			else
				call A: ' ?';
			;;
		;;
	[end]

	# and what a call calls
	[Ca: ref Callee c;]
		if c is empty
			call out_.Add: ' -';
			return;
		;;
		when c
			is MethodSymbol m
				call A: ' method';
				call W: m.name;
			;;
			is BuiltinCallee b
				call A: ' builtin';
				call W: Builtins.all:(b.place).name;
			;;
			is RawBlockDecl r
				call A: ' block';
				call W: r.language;
				call W: r.name;
			;;
			is SysCallDecl s
				call A: ' sys';
				call W: s.name;
			;;
			is OutsideFunctionDecl f
				call A: ' outside';
				call W: f.library;
				call W: f.name;
			;;
			is PointerCall p
				call A: ' pointer';
				call Ty: (Types.MethodOf: p.signature);
				ref Expr target: p.target;
				call E: target;
			;;
			is VecMethod v
				call A: ' vec';
				call W: v.name;
				call Ty: v.vec_;
				call Ty: v.result;
			;;
			else
				call A: ' ?';
			;;
		;;
	[end]

	[T: ref TypeRef type;]
		if type is empty
			call out_.Add: ' -';
			return;
		;;
		call TypeRef: type;
	[end]

	[LE: Exprs all;]
		call N: all.list.len;
		while each x in all.list
			call E: x;
		;;
		call out_.AddByte: ']';
	[end]

	[LS: Stmts all;]
		call N: all.list.len;
		while each x in all.list
			call St: x;
		;;
		call out_.AddByte: ']';
	[end]

'''
for n,f in decls:
    # (a declaration's file is set before its place is written)
    pre='\t\tfile is n.file;\n' if any(k=='F' for _,_,k in f) else ''
    if n=='MethodDecl': pre='\t\tref SourceFile outer: file;\n\t\tif n.own_file is not empty\n\t\t\tfile is n.own_file;\n\t\t;;\n'
    post='\t\tfile is outer;\n' if n=='MethodDecl' else ''
    o+='\t[%s: ref %s n;]\n%s\t\tcall Open: \'%s\' n.start n.stop;\n%s%s\n\t\tdepth--;\n%s\t[end]\n\n'%(n,n,pre,n,'\n'.join(ind(phf(p,k),2) for _,p,k in f),ph_bound(n,2),post)
for fn,base,l in(('St','Stmt',stmts),('E','Expr',exprs)):
    o+='\t[%s: ref %s any;]\n\t\tif any is empty\n\t\t\tcall out_.Add: \' -\';\n\t\t\treturn;\n\t\t;;\n\t\twhen any\n'%(fn,base)
    for n,f in l:
        o+='\t\t\tis %s n\n\t\t\t\tcall Open: \'%s\' n.head.start n.head.stop;\n%s%s%s\n\t\t\t\tdepth--;\n\t\t\t;;\n'%(n,n,'\t\t\t\tif bound\n\t\t\t\t\tcall Ty: n.head.type;\n\t\t\t\t;;\n' if fn=='E' else '','\n'.join(ind(phf(p,k),4) for _,p,k in f),ph_bound(n,4))
    o+='\t\t;;\n\t[end]\n\n'
o+='\t[Program: ref ProgramNode n;]\n'
for p,q,k in prog: o+='\t\tcall out_.Add: \'\\n%s\';\n\t\tcall N: n.%s.len;\n\t\twhile each x in n.%s\n\t\t\tcall %s: x;\n\t\t;;\n\t\tcall out_.AddByte: \']\';\n'%(p,q,q,k)
o+='''		call B: n.templates_gave_up;
		call out_.AddByte: '\\n';
	[end]

	[Said: ref DiagnosticBag bag;]
		while each d in bag.items
			if d.warning
				call out_.Add: 'warning';
			;;
			else
				call out_.Add: 'error';
			;;
			if d.file is not empty
				call F: d.file;
				call P: d.start d.stop;
				call I: (file.Line: d.start);
				call out_.AddByte: ':';
				call out_.AddNumber: (file.Column: d.start);
			;;
			call B: d.for_a_use;
			call out_.AddByte: ' ';
			call out_.Add: d.message;
			call out_.AddByte: '\\n';
		;;
	[end]
}
'''
import re
o=re.sub(r'\n\n(\t+depth--;)',r'\n\1',o)
open(os.path.join(ROOT, 'Compiler/phi/syntax/dump.phi'), 'w').write(o)
