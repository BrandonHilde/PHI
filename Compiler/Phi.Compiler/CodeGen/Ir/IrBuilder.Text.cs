using Phi.Compiler.Semantics;
using Phi.Compiler.Syntax;

namespace Phi.Compiler.CodeGen.Ir
{
    // Text in the intermediate form, as the generator has it: a str's value is where its text
    // is (zero-terminated bytes). A method's own str with a size (a parameter, which the method
    // copies what it's given into when it starts, or a variable) is a buffer in its frame; a
    // class's is at its label; a struct's is where the field is (or, for one that grows, where
    // its slot says). Text that grows on the heap, and building text, are still the generator's.
    public sealed partial class IrBuilder
    {
        /// <summary>A method's own str with a size, kept in its frame: how far below rbp its bytes start.</summary>
        readonly Dictionary<VariableSymbol, int> frameTexts = new();

        /// <summary>A str this form keeps in the method's frame: a parameter (not the caller's own, str into) or a variable, with a size.</summary>
        static bool FrameText(VariableSymbol v) =>
            v.Type.IsString && !v.Type.IsArray && !v.Grows && !v.TextRef && v.Capacity > 0 && !v.Type.IsInlineText;

        string TextPlace(VariableSymbol v) => $"rbp - {frameTexts[v]}";

        /// <summary>
        /// A str parameter with no default (str target;) that the method only reads: the caller's
        /// own text, through the address of its slot (where the text is, then its room).
        /// </summary>
        static bool CallersText(VariableSymbol p) => p.IsParameter && p.TextRef && p.Type.IsString && !p.Type.IsArray;

        /// <summary>A method's own str that grows (a variable, or a parameter without a size): its slot in the frame.</summary>
        static bool GrowingText(VariableSymbol v) => v.Grows && !v.TextRef && v.Type.IsString && !v.Type.IsArray;

        /// <summary>The generator's RemembersLength: a method's own str whose length is kept beside it (every use of it only reads it, or stores into it).</summary>
        Func<VariableSymbol, bool> remembersLength = _ => false;

        /// <summary>Where each such str's length is kept (plus 1; 0 for not known), as the generator's lengthOf; and a text built where it's used's.</summary>
        readonly Dictionary<VariableSymbol, string> textLengths = new();
        readonly Dictionary<TextExpr, string> inlineLengths = new();

        /// <summary>Each such str's slot: where its text's address is (0 while it has none), then its room.</summary>
        readonly Dictionary<VariableSymbol, string> growingTexts = new();

        /// <summary>The slots, two homes each, empty to start with (as the generator's frame starts zeroed), freed at its end.</summary>
        /// <summary>
        /// The program has a heap: text built where it's used goes in a slot that grows (to a str's
        /// max), as the generator's GrowResults; without one, 256 bytes of the frame.
        /// </summary>
        readonly bool growResults;

        /// <summary>Every node of the method's body (and its [end: result]).</summary>
        IEnumerable<Node> BodyNodes() => method.Decl.Body.SelectMany(SyntaxWalker.Nodes)
            .Concat(method.Decl.Result is Expr r ? SyntaxWalker.Nodes(r) : Enumerable.Empty<Node>());

        /// <summary>With a heap, each text built where it's used: its slot (empty to start with, freed at the end).</summary>
        readonly Dictionary<TextExpr, string> inlineSlots = new();

        void PlaceGrowingTexts()
        {
            // (text built from its own elements is built aside first when they're the same: that text too)
            foreach (StringBuildStmt build in BodyNodes().OfType<StringBuildStmt>().Where(b => b.AsideWhen.Count > 0))
            {
                var whole = new TextExpr { Span = build.Span, Type = PhiType.Str };
                whole.Parts.AddRange(build.Parts);
                asides[build] = whole;
            }
            if (growResults)
                foreach (TextExpr built in BodyNodes().OfType<TextExpr>().Concat(asides.Values).Distinct())
                {
                    fn.NewHome();
                    fn.NewHome();
                    string slot = $"rbp - {8 * fn.Homes}";
                    inlineSlots[built] = slot;
                    fn.OwnedTexts.Add(slot);
                    Emit(new ZeroI { Place = slot, Size = 16 });
                    // (only it builds it, so it keeps how long it is, as a method's own str can)
                    fn.NewHome();
                    inlineLengths[built] = $"rbp - {8 * fn.Homes}";
                }
            foreach (VariableSymbol v in method.Parameters.Concat(method.Locals).Where(GrowingText))
            {
                fn.NewHome();
                fn.NewHome();
                string slot = $"rbp - {8 * fn.Homes}";
                growingTexts[v] = slot;
                fn.OwnedTexts.Add(slot);
                Emit(new ZeroI { Place = slot, Size = 16 });
                if (!v.IsParameter && remembersLength(v))
                {
                    fn.NewHome();
                    textLengths[v] = $"rbp - {8 * fn.Homes}";
                    Emit(new StoreI { Place = textLengths[v], Src = Opnd.Const(0), Kind = MemKind.D32 });
                }
            }
        }

        /// <summary>Where a str that grows keeps its slot (its text's address, then its room).</summary>
        VReg SlotOf(Expr target)
        {
            switch (target)
            {
                case NameExpr { Symbol: VariableSymbol v } when growingTexts.TryGetValue(v, out string? home):
                {
                    VReg d = fn.NewAddress();
                    Emit(new AddrI { Dst = d, Label = home });
                    return d;
                }
                case NameExpr { Symbol: VariableSymbol p } when callersTexts.TryGetValue(p, out VReg? given):
                    return given;
                case NameExpr { Symbol: VariableSymbol { Grows: true } g } when !Ours(g) && SimpleLabel(g.Label):
                {
                    VReg d = fn.NewAddress();
                    Emit(new AddrI { Dst = d, Label = g.Label });
                    return d;
                }
            }
            return AddressOf(target);
        }

        bool CanSlot(Expr target) => target switch
        {
            NameExpr { Symbol: VariableSymbol v } when growingTexts.ContainsKey(v) || callersTexts.ContainsKey(v) => true,
            NameExpr { Symbol: VariableSymbol { Grows: true } g } when !Ours(g) && SimpleLabel(g.Label) => true,
            _ => target.Type.IsHeapText && CanAddress(target),
        };

        /// <summary>
        /// s is a b c; (or s++ ...): each value in turn, a text or a number written out, into a
        /// str that grows, the first in place of what it had unless it's added to.
        /// </summary>
        /// <summary>Each build from its own elements: all of its values as one text, built aside when they're the same element.</summary>
        readonly Dictionary<StringBuildStmt, TextExpr> asides = new();

        void BuildText(StringBuildStmt build)
        {
            if (build.AsideWhen.Count > 0)
            {
                // texts:i++ texts:j; when i is j as it runs (both texts are in the same place), the values
                // are built into a text of their own first, so each is read as it was; otherwise straight
                // into it (the generator's)
                Need(CanText(build.Target) && build.AsideWhen.All(CanText), "text built from its own elements");
                Block aside = fn.NewBlock(), done = fn.NewBlock();
                foreach (Expr place in build.AsideWhen)
                {
                    VReg one = (VReg)TextValue(place).Reg!, into = (VReg)TextValue(build.Target).Reg!;
                    Block next = fn.NewBlock();
                    if (current.End != null) Enter(fn.NewBlock());
                    current.End = new BranchT { Cond = Cond.Eq, A = one, B = into, Then = aside, Else = next };
                    Enter(next);
                }
                var straight = new StringBuildStmt { Target = build.Target, Append = build.Append, Span = build.Span };
                straight.Parts.AddRange(build.Parts);
                BuildText(straight);
                if (current.End == null) current.End = new JumpT { Target = done };
                Enter(aside);
                var whole = new StringBuildStmt { Target = build.Target, Append = build.Append, Span = build.Span };
                whole.Parts.Add(asides[build]);
                BuildText(whole);
                if (current.End == null) current.End = new JumpT { Target = done };
                Enter(done);
                return;
            }
            Need(CanSlot(build.Target) || TableSlot(build.Target) || CanFix(build.Target), $"text built in {Unknown(build.Target)}");
            List<Expr> parts = Flattened(build);
            if (BuildInOneGo(build.Target, parts, build.Append)) return;
            for (int k = 0; k < parts.Count; k++) PutText(build.Target, parts[k], append: build.Append || k > 0);
        }

        /// <summary>
        /// A build's values, with a text built where it's used ('tick ' t ': ' ...) given as its own
        /// values: put in the str one by one, not built in a slot of its own and then copied (and
        /// the str keeps how long it is, which the copy lost). Only into a method's own str that
        /// keeps its length (nothing else can read it while it's made) and that no value names.
        /// </summary>
        List<Expr> Flattened(StringBuildStmt build)
        {
            if (build.Target is not NameExpr { Symbol: VariableSymbol v } || !textLengths.ContainsKey(v)) return build.Parts;
            var parts = new List<Expr>();
            foreach (Expr part in build.Parts)
            {
                bool names = SyntaxWalker.Nodes(part).Any(n => n is NameExpr { Symbol: VariableSymbol named } && named == v);
                if (part is TextExpr joined && joined.Parts.Count > 0 && !names) parts.AddRange(joined.Parts);
                else parts.Add(part);
            }
            return parts;
        }

        /// <summary>
        /// (ARM and x64) Text built in one go in a method's own str that keeps its length: room made once
        /// for the most its values can take, then each written where the last ended (a text written
        /// in the program copied as it is, a whole number written out there), and its zero and
        /// length after them: one call to make room, not one a value that makes room, copies and
        /// measures each time. Only for values that are texts written in the program (128 bytes at
        /// most), whole numbers of 32 bits or less, and other strs by name (measured first: their
        /// lengths added to the room wanted, their bytes copied), that call nothing and don't name the str, and
        /// not where a text that doesn't fit is to be cut (textMayCut). False: built a value at a time.
        /// </summary>
        bool BuildInOneGo(Expr target, List<Expr> parts, bool append)
        {
            if (!oneGo || textMayCut || parts.Count < 2) return false;
            if (target is not NameExpr { Symbol: VariableSymbol v }) return false;
            if (!growingTexts.ContainsKey(v) || !textLengths.TryGetValue(v, out string? length))
                return BuildFixedInOneGo(target, v, parts, append);
            if (!InOneGo(parts, v, out int most, out List<Expr> named)) return false;
            var (texts, more) = Measured(named);
            VReg slot = SlotOf(target);
            VReg at = fn.NewAddress();
            Emit(new TextReserveI { Dst = at, Slot = slot, Length = length, Most = most, More = more, Append = append, Held = HeldStores() });
            at = WriteInOneGo(parts, texts, at);
            Emit(new TextEndI { At = at, Slot = slot, Length = length });
            return true;
        }

        /// <summary>
        /// Whether a text's values can be written in one go (BuildInOneGo): texts written in the
        /// program (128 bytes at most), whole numbers of 32 bits or less, and other strs by name
        /// (named); none calling, none naming v. most: the bytes the first two can take.
        /// </summary>
        bool InOneGo(List<Expr> parts, VariableSymbol v, out int most, out List<Expr> named)
        {
            most = 0;
            named = new List<Expr>();
            foreach (Expr part in parts)
            {
                if (SyntaxWalker.Nodes(part).Any(n => n is CallExpr || n is NameExpr { Call: not null } || n is NameExpr { Symbol: VariableSymbol same } && same == v)) return false;
                PhiType t = Real(part);
                if (part is StringExpr literal && t.IsString && !t.IsArray)
                {
                    int bytes = literal.Value.IndexOf('\0') is int zero and >= 0 ? zero : literal.Value.Length;
                    if (bytes > 128) return false;
                    most += bytes;
                }
                else if (part is NameExpr { Call: null, Symbol: VariableSymbol { } } && t.IsString && !t.IsArray && CanText(part)) named.Add(part);
                else if (t.IsNumeric && !t.IsPointer && !t.IsArray && !t.IsString && !t.IsTextPointer && !t.IsWide && !IsF(t) && !t.IsChar && Supported(t))
                    most += 11;         // (-2147483648)
                else return false;
            }
            return true;
        }

        /// <summary>The strs among the values, first: where each is and how long; what they come to (null for none).</summary>
        (Dictionary<Expr, (VReg At, VReg Count)> Texts, VReg? More) Measured(List<Expr> named)
        {
            var texts = new Dictionary<Expr, (VReg At, VReg Count)>();
            VReg? more = null;
            foreach (Expr part in named)
            {
                VReg where = (VReg)TextValue(part).Reg!;
                VReg count = TextLength(part);
                VReg wide = fn.NewAddress();
                Emit(new ExtendI { Dst = wide, Src = count, Signed = false });
                texts[part] = (where, wide);
                if (more == null) more = count;
                else
                {
                    VReg sum = fn.NewValue(false);
                    Emit(new BinI { Op = BinOp.Add, Dst = sum, A = more, B = count });
                    more = sum;
                }
            }
            return (texts, more);
        }

        /// <summary>Each value written from at, where the one before ended: where the last ends.</summary>
        VReg WriteInOneGo(List<Expr> parts, Dictionary<Expr, (VReg At, VReg Count)> texts, VReg at)
        {
            foreach (Expr part in parts)
            {
                if (part is StringExpr literal)
                {
                    int bytes = literal.Value.IndexOf('\0') is int zero and >= 0 ? zero : literal.Value.Length;
                    if (bytes == 0) continue;
                    VReg src = TextAddress(literal);
                    Emit(new TextBytesI { At = at, Src = src, Count = bytes });
                    VReg after = fn.NewAddress();
                    Emit(new BinI { Op = BinOp.Add, Dst = after, A = at, B = Opnd.Const(bytes) });
                    at = after;
                    continue;
                }
                if (texts.TryGetValue(part, out var text))
                {
                    Emit(new CopyBytesI { Dst = at, Src = text.At, Count = text.Count });
                    VReg after = fn.NewAddress();
                    Emit(new BinI { Op = BinOp.Add, Dst = after, A = at, B = text.Count });
                    at = after;
                    continue;
                }
                PhiType t = Real(part);
                Opnd value = Small(Value(part, t.IsUnsigned32 ? PhiType.U32 : PhiType.Int), true);
                VReg end = fn.NewAddress();
                Emit(new TextIntI { Dst = end, At = at, Value = value, Unsigned = t.IsUnsigned32 });
                at = end;
            }
            return at;
        }

        /// <summary>
        /// (ARM and x64) BuildInOneGo for a str with a size: when the most its values can take (and what's
        /// there, when added to) fits its room, they're written in one go; when it may not, a value
        /// at a time as before, which stops with the text's error where one doesn't fit, as now.
        /// </summary>
        bool BuildFixedInOneGo(Expr target, VariableSymbol v, List<Expr> parts, bool append)
        {
            if (CanSlot(target) || !CanFix(target) || !InOneGo(parts, v, out int most, out List<Expr> named)) return false;
            if (FixedPlace(target) is not (VReg dst, int room)) return false;
            var (texts, more) = Measured(named);
            // (where the values start: after what's there, or at its start)
            VReg need = fn.NewValue(false);
            VReg? had = null;
            if (append)
            {
                had = fn.NewValue(false);
                Emit(new TextI { Op = TextOp.Length, Dst = had, A = dst });
                Emit(new BinI { Op = BinOp.Add, Dst = need, A = had, B = Opnd.Const(most + 1) });
            }
            else Emit(new ConstI { Dst = need, Value = most + 1 });
            if (more != null)
            {
                VReg sum = fn.NewValue(false);
                Emit(new BinI { Op = BinOp.Add, Dst = sum, A = need, B = more });
                need = sum;
            }
            Block fast = fn.NewBlock(), slow = fn.NewBlock(), done = fn.NewBlock();
            current.End = new BranchT { Cond = Cond.LeU, A = need, B = Opnd.Const(room), Then = fast, Else = slow };
            Enter(fast);
            VReg at = dst;
            if (had != null)
            {
                VReg wideStart = fn.NewAddress();
                Emit(new ExtendI { Dst = wideStart, Src = had, Signed = false });
                VReg from = fn.NewAddress();
                Emit(new BinI { Op = BinOp.Add, Dst = from, A = dst, B = wideStart });
                at = from;
            }
            at = WriteInOneGo(parts, texts, at);
            Emit(new TextEndI { At = at });
            current.End = new JumpT { Target = done };
            Enter(slow);
            for (int k = 0; k < parts.Count; k++) PutPart(parts[k], append || k > 0, (dst, room), null);
            current.End = new JumpT { Target = done };
            Enter(done);
            return true;
        }

        /// <summary>One value put in a str that grows (its slot found after the value, as the generator does).</summary>
        void PutText(Expr target, Expr part, bool append)
        {
            if (!CanSlot(target) && !TableSlot(target))
            {
                PutPart(part, append, null, target);
                return;
            }
            PutPart(part, append, null, null, target);
        }

        /// <summary>
        /// One value into a str: one with a size at fixedAt (or found from fixedTarget, after the
        /// value), or else the slot of slotTarget, a str that grows.
        /// </summary>
        void PutPart(Expr part, bool append, (VReg At, int Room)? fixedAt, Expr? fixedTarget, Expr? slotTarget = null, string? slotHome = null, string? length = null)
        {
            Expr? target = slotTarget;
            var (value, isText, unsigned, known) = PartValue(part);
            if (fixedAt == null && fixedTarget != null) fixedAt = FixedPlace(fixedTarget) ?? throw new InvalidOperationException("no place for the text");
            if (fixedAt is (VReg at, int room))
            {
                Emit(new FixedStoreI { Dst = at, Room = room, Value = value, SourceIsString = isText, Append = append, Unsigned = unsigned, MayCut = textMayCut, Held = HeldStores() });
                return;
            }
            VReg slot;
            int? roomOffset = null;
            string? rooms = null;
            if (slotHome != null)
            {
                slot = fn.NewAddress();
                Emit(new AddrI { Dst = slot, Label = slotHome });
            }
            else if (TableSlot(target!)) (slot, roomOffset, rooms) = TableSlotOf((IndexExpr)target!);
            else slot = SlotOf(target!);
            // (a method's own str that keeps how long it is: the store uses it and keeps it)
            if (length == null && target is NameExpr { Symbol: VariableSymbol kept } && textLengths.TryGetValue(kept, out string? keptLength)) length = keptLength;
            Emit(new GrowStoreI { Slot = slot, Value = value, SourceIsString = isText, Append = append, Unsigned = unsigned, Known = known, MayCut = textMayCut,
                                  RoomOffset = roomOffset, Rooms = rooms, Length = length });
        }

        /// <summary>A value put in text, worked out: a text's address, or a number (written out as text, or a whole one the store writes).</summary>
        (Opnd Value, bool IsText, bool Unsigned, int? Known) PartValue(Expr part)
        {
            PhiType t = Real(part);
            Opnd value;
            bool isText = true;
            bool unsigned = false;
            if (t.IsString && !t.IsArray) value = TextValue(part);
            else if (t.IsTextPointer) value = InReg(Value(part), Addr);     // (a ptr<u8>: the text it points at)
            else if (t.IsWide || IsF(t) || t.IsChar)
            {
                Need(Supported(t), $"{A(t)} written out as text");
                VReg written = fn.NewAddress();
                fn.NeedScratch();
                PrintKind kind = t.IsChar ? PrintKind.Char : IsF(t) ? PrintKind.Float : t.Kind == TypeKind.U64 ? PrintKind.Uint64 : PrintKind.Int64;
                Emit(new NumberTextI { Dst = written, Value = Value(part), Kind = kind });
                value = written;
            }
            else
            {
                Need(t.IsNumeric && !t.IsPointer, $"{A(t)} written out as text");
                value = Value(part, t.IsUnsigned32 ? PhiType.U32 : PhiType.Int);
                isText = false;
                unsigned = t.IsUnsigned32;
            }
            int? known = part is StringExpr s && s.Type.IsString ? (s.Value.IndexOf('\0') is int zero and >= 0 ? zero : s.Value.Length) : null;
            return (Small(value, true), isText, unsigned, isText ? known : null);
        }

        /// <summary>Each such parameter's value: the address of the caller's slot.</summary>
        readonly Dictionary<VariableSymbol, VReg> callersTexts = new();

        /// <summary>Its buffer in the frame (the parameters' and variables' together, before anything else is built).</summary>
        void PlaceFrameTexts()
        {
            foreach (VariableSymbol v in method.Parameters.Concat(method.Locals).Where(FrameText))
            {
                for (int k = 0; k < (v.Capacity + 7) / 8; k++) fn.NewHome();
                frameTexts[v] = 8 * fn.Homes;
            }
        }

        /// <summary>True when <see cref="TextAddress"/> takes the text (asking only, with nothing built).</summary>
        bool CanText(Expr e) => e switch
        {
            StringExpr => true,
            NameExpr { Symbol: VariableSymbol v } when frameTexts.ContainsKey(v) || callersTexts.ContainsKey(v) || growingTexts.ContainsKey(v) => true,
            NameExpr { Symbol: VariableSymbol { TextRef: false } g } when !Ours(g) && !g.Type.IsArray && SimpleLabel(g.Label) => true,
            _ when e.Type.IsInlineText || e.Type.IsHeapText => CanAddress(e),
            TextExpr t => t.Parts.All(CanPart),
            IndexExpr element when TextTableElement(element) => true,
            CallExpr or NameExpr { Call: not null } or MemberExpr { Call: not null } => !e.Type.IsArray,
            _ => false,
        };

        /// <summary>A value that can be put in text: a text, or a number written out.</summary>
        bool CanPart(Expr part)
        {
            PhiType t = Real(part);
            if (t.IsString && !t.IsArray) return CanText(part);
            if (t.IsTextPointer) return true;
            return (t.IsNumeric || t.IsWide || IsF(t) || t.IsChar) && !t.IsPointer;
        }

        /// <summary>
        /// For a str parameter with no default (str into;): the address of a slot, its text and
        /// room, as the generator's PushTextRef. A str that grows gives its own (the method can
        /// make it bigger); anything else a slot of this call's, with its room and the Fixed bit:
        /// a str with a size, its size; text only read (a literal, a ptr&lt;u8&gt;, a number written
        /// out), its length and 1.
        /// </summary>
        VReg TextRefArg(Expr value)
        {
            First(value);
            if (CanSlot(value)) return SlotOf(value);
            if (arm && value is IndexExpr element && TableSlot(element))
            {
                // (for ARM, as the generator's PushTextRef: lent through a slot of this call's, and
                // taken back after it: TakeBackTexts. How the slot is laid out: X86Generator's lent,
                // and after it the slot to give, which phi_lend_text puts there, then its record)
                VReg? array = element.Target.Type.Open ? ViewOf(element.Target) : null;
                VReg elementSlot = TextSlotOf(element);
                for (int k = 0; k < 12; k++) fn.NewHome();
                string temp = $"rbp - {8 * fn.Homes}";
                Emit(new StoreI { Place = $"{temp} + 16", Src = elementSlot, Kind = Ptr });
                Emit(new StoreI { Place = $"{temp} + 32", Src = array is VReg itsArray ? itsArray : Opnd.Const(0), Kind = Ptr });
                if (array == null)
                {
                    VReg roomAt = fn.NewAddress();
                    int across = PhiType.AddressSize * ((VariableSymbol)((NameExpr)element.Target).Symbol!).Count;
                    Emit(new BinI { Op = BinOp.Add, Dst = roomAt, A = elementSlot, B = Opnd.Const(across) });
                    Emit(new StoreI { Place = $"{temp} + 40", Src = roomAt, Kind = Ptr });
                }
                Opnd before = Opnd.Const(0);
                if (lentTexts.Count > 0)
                {
                    VReg last = fn.NewAddress();
                    Emit(new AddrI { Dst = last, Label = lentTexts[^1] });
                    before = last;
                }
                Emit(new StoreI { Place = $"{temp} + 56", Src = before, Kind = Ptr });
                VReg at = fn.NewAddress();
                Emit(new AddrI { Dst = at, Label = temp });
                Emit(new ArrayRoutineI { Kind = "lend", Element = PhiType.Str, View = at });
                lentTexts.Add(temp);
                VReg given = fn.NewAddress();
                Emit(new LoadI { Dst = given, Place = $"{temp} + 64", Kind = Ptr });
                return given;
            }
            Need(value is not IndexExpr { Type.IsString: true }, "an element of a str array given for a str to write");
            int room = value.Type.IsInlineText ? value.Type.Room
                : value is NameExpr { Symbol: VariableSymbol { Type.IsString: true, Type.IsArray: false } sized } ? sized.Capacity : 0;
            fn.NewHome();
            fn.NewHome();
            string slot = $"rbp - {8 * fn.Homes}";
            VReg text;
            PhiType t = Real(value);
            if (t.IsString && !t.IsArray) text = (VReg)TextValue(value).Reg!;
            else if (t.IsTextPointer) text = InReg(Value(value), Addr);
            else
            {
                // a number, written out as text first (in 16 bytes of its own)
                Need(CanPart(value), $"{A(t)} given for a str");
                fn.NewHome();
                fn.NewHome();
                string written = $"rbp - {8 * fn.Homes}";
                VReg at = fn.NewAddress();
                Emit(new AddrI { Dst = at, Label = written });
                PutPart(value, false, (at, 12), null);
                text = fn.NewAddress();
                Emit(new AddrI { Dst = text, Label = written });
            }
            Emit(new StoreI { Place = slot, Src = text, Kind = Ptr });
            if (room > 0) Emit(new StoreI { Place = $"{slot} + {PhiType.AddressSize}", Src = Opnd.Const(room | 0x40000000), Kind = MemKind.D32 });
            else
            {
                // read only: its room is what it has, so .max is its length
                VReg length = fn.NewValue(false), roomed = fn.NewValue(false), marked = fn.NewValue(false);
                Emit(new TextI { Op = TextOp.Length, Dst = length, A = text });
                Emit(new BinI { Op = BinOp.Add, Dst = roomed, A = length, B = Opnd.Const(1) });
                Emit(new BinI { Op = BinOp.Or, Dst = marked, A = roomed, B = Opnd.Const(0x40000000) });
                Emit(new StoreI { Place = $"{slot} + {PhiType.AddressSize}", Src = marked, Kind = MemKind.D32 });
            }
            VReg d = fn.NewAddress();
            Emit(new AddrI { Dst = d, Label = slot });
            return d;
        }

        /// <summary>
        /// An element of an array of str without a size (a table of where each text is, 0 for
        /// none): of a view (a struct's, a class's that grows, a parameter), or a class's table.
        /// </summary>
        bool TextTableElement(IndexExpr e) => e.Target.Type.TextTable && e.Type.IsString && !e.Type.IsArray
            && (e.Target.Type.Open
                    ? Binder.IsFieldView(e.Target) && CanAddress(e.Target)
                      || e.Target is NameExpr { Symbol: VariableSymbol v } && (paramViews.ContainsKey(v) || GrowingView(v))
                    : e.Target is NameExpr { Symbol: VariableSymbol t } && !t.GrowingArray && (!Ours(t) && SimpleLabel(t.Label) || localTables.ContainsKey(t))
                      && (e.CheckLimit != null || unsafeDepth > 0 || ConstantFolder.Evaluate(e.Index) != null));

        /// <summary>An element of a str array written (its text grows): a struct's or a class's that grows, or a class's table of texts that grow (not a parameter's).</summary>
        bool TableSlot(Expr target) => target is IndexExpr ix && TextTableElement(ix)
            && (ix.Target.Type.Open || ix.Target is NameExpr { Symbol: VariableSymbol { GrowingElements: true } });

        /// <summary>Its slot, and where its room is: .max slots on (kept in a home for the store), or the table's size on.</summary>
        (VReg Slot, int RoomOffset, string? Rooms) TableSlotOf(IndexExpr ix)
        {
            VReg slot = TextSlotOf(ix);
            if (!ix.Target.Type.Open) return (slot, PhiType.AddressSize * ((VariableSymbol)((NameExpr)ix.Target).Symbol!).Count, null);
            VReg most = LoadAt(ViewOf(ix.Target), ViewMax, PhiType.U32);
            fn.NewHome();
            string rooms = $"rbp - {8 * fn.Homes}";
            Emit(new StoreI { Place = rooms, Src = most, Kind = MemKind.D32 });
            return (slot, 0, rooms);
        }

        /// <summary>Where an element's text pointer is, the index checked: against how many a view has, or the table's size.</summary>
        VReg TextSlotOf(IndexExpr e)
        {
            PhiType it = Real(e.Index);
            Need(Supported(it) && !it.IsPointer && !IsF(it), $"an index that's {A(it)}");
            Opnd index = Convert(IndexValue(e), it, IndexType(it.IsSigned));
            VReg elements;
            if (e.Target.Type.Open)
            {
                VReg view = ViewOf(e.Target);
                if (unsafeDepth == 0)
                {
                    VReg count = LoadAt(view, ViewCount, PhiType.U32);
                    VReg limit = fn.NewAddress();
                    Emit(new ExtendI { Dst = limit, Src = count, Signed = false });
                    VReg checkedIndex = InReg(index, Addr);
                    Emit(new CheckI { Index = checkedIndex, LimitValue = limit, At = e, Held = HeldStores() });
                    index = checkedIndex;
                }
                elements = LoadAt(view, 0, PhiType.PointerTo(PhiType.U8));
            }
            else
            {
                if (e.CheckLimit is int limit && !e.Proved && unsafeDepth == 0 && !(index.IsImm && index.Imm >= 0 && index.Imm < limit))
                {
                    VReg checkedIndex = InReg(index, Addr);
                    Emit(new CheckI { Index = checkedIndex, Limit = limit, At = e, Held = HeldStores() });
                    index = checkedIndex;
                }
                elements = fn.NewAddress();
                var table = (VariableSymbol)((NameExpr)e.Target).Symbol!;
                Emit(new AddrI { Dst = elements, Label = localTables.TryGetValue(table, out string? mine) ? mine : table.Label });
            }
            return Offset(elements, InReg(index, Addr), PhiType.AddressSize, fn.NewAddress());
        }

        /// <summary>A method's own table of texts (str names: 'a' 'b';, str list[3];): each element its own buffer in the frame, its text growing out of it when it must.</summary>
        static bool LocalTable(VariableSymbol v) => v.IsLocal && v.Type.TextTable && !v.Type.Open && !v.GrowingArray && v.Type.Length is > 0 and <= 64 && v.Capacity > 0;

        /// <summary>Each one's table: where its slots are (then its rooms, when its texts grow).</summary>
        readonly Dictionary<VariableSymbol, string> localTables = new();

        /// <summary>
        /// The frame for each: the table, then each element's buffer; each slot set to its buffer (its
        /// room, its size, in data), as the generator's frame start. An [atmost N] one keeps its
        /// rooms and then its count after the table, where the type says (CountOffset), so it can be
        /// added to and its count read as a class's is.
        /// </summary>
        void PlaceLocalTables()
        {
            foreach (VariableSymbol v in method.Locals.Where(LocalTable))
            {
                int count = v.Type.Length, room = (v.Capacity + 7) / 8 * 8;
                int tableBytes = v.Type.Filled ? (v.Type.CountOffset + 4 + 7) / 8 * 8
                                               : PhiType.AddressSize * count * (v.GrowingElements ? 2 : 1);
                for (int k = 0; k < (tableBytes + count * room) / 8; k++) fn.NewHome();
                int top = 8 * fn.Homes;
                string table = $"rbp - {top}";
                localTables[v] = table;
                Emit(new ZeroI { Place = table, Size = tableBytes + count * room });
                for (int k = 0; k < count; k++)
                {
                    string slot = $"rbp - {top - PhiType.AddressSize * k}", buffer = $"rbp - {top - tableBytes - room * k}";
                    VReg at = fn.NewAddress();
                    Emit(new AddrI { Dst = at, Label = buffer });
                    Emit(new StoreI { Place = slot, Src = at, Kind = Ptr });
                    if (v.GrowingElements)
                    {
                        string roomPlace = $"rbp - {top - PhiType.AddressSize * (count + k)}";
                        VReg mark = fn.NewValue(false);
                        Emit(new ConstI { Dst = mark, Value = unchecked((int)(0x80000000u | (uint)v.Capacity)) });
                        Emit(new StoreI { Place = roomPlace, Src = mark, Kind = MemKind.D32 });
                        fn.OwnedTableTexts.Add((slot, roomPlace));
                    }
                }
            }
        }

        /// <summary>A throw's text is being built: cut short, it's kept as far as it goes (as the generator's textMayCut).</summary>
        bool textMayCut;

        /// <summary>A str with a size to build in: its address and its room, or null.</summary>
        (VReg At, int Room)? FixedPlace(Expr target)
        {
            switch (target)
            {
                case NameExpr { Symbol: VariableSymbol v } when frameTexts.ContainsKey(v):
                {
                    VReg d = fn.NewAddress();
                    Emit(new AddrI { Dst = d, Label = TextPlace(v) });
                    return (d, v.Capacity);
                }
                case NameExpr { Symbol: VariableSymbol { Grows: false, TextRef: false } g } when !Ours(g) && !g.Type.IsArray && g.Capacity > 0 && SimpleLabel(g.Label):
                {
                    VReg d = fn.NewAddress();
                    Emit(new AddrI { Dst = d, Label = g.Label });
                    return (d, g.Capacity);
                }
            }
            if (target.Type.IsInlineText && target.Type.Room > 0 && CanAddress(target)) return (AddressOf(target), target.Type.Room);
            if (target is IndexExpr fixedText && TextTableElement(fixedText) && fixedText.Target is NameExpr { Symbol: VariableSymbol { GrowingElements: false, Capacity: > 0 } sized })
                return (LoadAt(TextSlotOf(fixedText), 0, PhiType.PointerTo(PhiType.U8)), sized.Capacity);
            return null;
        }

        bool CanFix(Expr target) => target switch
        {
            NameExpr { Symbol: VariableSymbol v } when frameTexts.ContainsKey(v) => true,
            NameExpr { Symbol: VariableSymbol { Grows: false, TextRef: false } g } when !Ours(g) && !g.Type.IsArray && g.Capacity > 0 && SimpleLabel(g.Label) => true,
            IndexExpr fixedText when TextTableElement(fixedText) && fixedText.Target is NameExpr { Symbol: VariableSymbol { GrowingElements: false, Capacity: > 0 } } => true,
            _ => target.Type.IsInlineText && target.Type.Room > 0 && CanAddress(target),
        };

        /// <summary>Text built where it's used ('a' n 'b'): in 256 bytes of the frame of its own, as the generator's 64-bit code does.</summary>
        VReg BuildInline(TextExpr text)
        {
            if (inlineSlots.TryGetValue(text, out string? slot))
            {
                Emit(new StoreI { Place = inlineLengths[text], Src = Opnd.Const(0), Kind = MemKind.D32 });
                // into its own slot, which grows; its value is the text there ('' for none)
                for (int k = 0; k < text.Parts.Count; k++) PutPart(text.Parts[k], k > 0, null, null, slotTarget: null, slotHome: slot, length: inlineLengths[text]);
                if (text.Parts.Count == 0)
                {
                    VReg home = fn.NewAddress();
                    Emit(new AddrI { Dst = home, Label = slot });
                    Emit(new GrowStoreI { Slot = home, Value = TextAddress(new StringExpr { Value = "", Type = PhiType.Str }), SourceIsString = true, MayCut = textMayCut });
                }
                VReg at = fn.NewAddress(), value = fn.NewAddress();
                Emit(new LoadI { Dst = at, Place = slot, Kind = Ptr });
                Emit(new TextI { Op = TextOp.OrEmpty, Dst = value, A = at });
                return value;
            }
            for (int k = 0; k < 32; k++) fn.NewHome();
            string place = $"rbp - {8 * fn.Homes}";
            for (int k = 0; k < text.Parts.Count; k++)
            {
                VReg at = fn.NewAddress();
                Emit(new AddrI { Dst = at, Label = place });
                PutPart(text.Parts[k], k > 0, (at, 256), null);
            }
            if (text.Parts.Count == 0)
            {
                Emit(new StoreI { Place = place, Src = Opnd.Const(0), Kind = MemKind.U8 });
            }
            VReg d = fn.NewAddress();
            Emit(new AddrI { Dst = d, Label = place });
            return d;
        }

        /// <summary>Where a text is: written in the program, a method's own, a class's, a struct's field ('' for one that grows and has none yet).</summary>
        VReg TextAddress(Expr e)
        {
            VReg d = fn.NewAddress();
            switch (e)
            {
                case StringExpr s:
                    Emit(new TextI { Op = TextOp.Literal, Dst = d, Literal = s.Value });
                    return d;
                case NameExpr { Symbol: VariableSymbol v } when frameTexts.ContainsKey(v):
                    Emit(new AddrI { Dst = d, Label = TextPlace(v) });
                    return d;
                case TextExpr built:
                    return BuildInline(built);
                case IndexExpr element when TextTableElement(element):
                {
                    VReg at = TextSlotOf(element);
                    VReg text = LoadAt(at, 0, PhiType.PointerTo(PhiType.U8));
                    Emit(new TextI { Op = TextOp.OrEmpty, Dst = d, A = text });
                    return d;
                }
                case CallExpr or NameExpr { Call: not null } or MemberExpr { Call: not null }:
                    return InReg(Value(e), Addr);
                case NameExpr { Symbol: VariableSymbol mine } when growingTexts.TryGetValue(mine, out string? home):
                {
                    VReg at = fn.NewAddress();
                    Emit(new LoadI { Dst = at, Place = home, Kind = Ptr });
                    Emit(new TextI { Op = TextOp.OrEmpty, Dst = d, A = at });
                    return d;
                }
                case NameExpr { Symbol: VariableSymbol caller } when callersTexts.TryGetValue(caller, out VReg? slot):
                {
                    // (the caller's text: where its slot says, '' while it has none)
                    VReg at = LoadAt(slot, 0, PhiType.PointerTo(PhiType.U8));
                    Emit(new TextI { Op = TextOp.OrEmpty, Dst = d, A = at });
                    return d;
                }
                case NameExpr { Symbol: VariableSymbol g } when g.Grows:
                {
                    VReg at = fn.NewAddress();
                    Emit(new LoadI { Dst = at, Place = g.Label, Kind = Ptr });
                    Emit(new TextI { Op = TextOp.OrEmpty, Dst = d, A = at });
                    return d;
                }
                case NameExpr { Symbol: VariableSymbol g }:
                    Emit(new AddrI { Dst = d, Label = g.Label });
                    return d;
            }
            if (e.Type.IsInlineText) return AddressOf(e);
            if (e.Type.IsHeapText)
            {
                VReg slot = LoadAt(AddressOf(e), 0, PhiType.PointerTo(PhiType.U8));
                Emit(new TextI { Op = TextOp.OrEmpty, Dst = d, A = slot });
                return d;
            }
            throw new NotYet($"text that's {Unknown(e)}");
        }

        /// <summary>A text's value, for where text goes: its address (a number written out as text is the generator's).</summary>
        Opnd TextValue(Expr e)
        {
            Need(e.Type.IsString, $"{A(e.Type)} written out as text");
            Need(CanText(e), $"text that's {Unknown(e)}");
            return TextAddress(e);
        }

        /// <summary>
        /// Two texts compared: the right side's address first, unless the left calls something
        /// (as the generator's EmitTextPair); 0 when they're the same text (is, is not), or -1, 0
        /// or 1 for their order.
        /// </summary>
        (VReg Result, Cond Cond) CompareTexts(BinaryExpr cmp)
        {
            VReg left, right;
            if (EvaluationOrder.HasEffect(cmp.Left))
            {
                left = (VReg)TextValue(cmp.Left).Reg!;
                right = (VReg)TextValue(cmp.Right).Reg!;
            }
            else
            {
                right = (VReg)TextValue(cmp.Right).Reg!;
                left = (VReg)TextValue(cmp.Left).Reg!;
            }
            bool order = cmp.Op is not (BinaryOp.Equal or BinaryOp.NotEqual);
            VReg d = fn.NewValue(false);
            Emit(new TextI { Op = order ? TextOp.Order : TextOp.Equal, Dst = d, A = left, B = right });
            Cond c = cmp.Op switch
            {
                BinaryOp.Equal => Cond.Eq,
                BinaryOp.NotEqual => Cond.Ne,
                BinaryOp.Less => Cond.LtS,
                BinaryOp.LessEqual => Cond.LeS,
                BinaryOp.Greater => Cond.GtS,
                _ => Cond.GeS,
            };
            return (d, c);
        }

        static bool TextCompare(BinaryExpr b) => IsComparison(b.Op) && b.Left.Type.IsString && b.Right.Type.IsString && !b.Left.Type.IsArray && !b.Right.Type.IsArray;

        /// <summary>
        /// How long a text is, measured; for a method's own str that keeps how long it is, what it
        /// keeps, measured (and kept) only when that isn't known: s.len in a loop's test isn't
        /// all of s read each time round.
        /// </summary>
        VReg TextLength(Expr text)
        {
            VReg at = (VReg)TextValue(text).Reg!;
            VReg d = fn.NewValue(false);
            if (text is NameExpr { Symbol: VariableSymbol kept } && textLengths.TryGetValue(kept, out string? home))
            {
                VReg plusOne = fn.NewValue(false);
                Emit(new LoadI { Dst = plusOne, Place = home, Kind = MemKind.D32 });
                Block measure = fn.NewBlock(), known = fn.NewBlock(), done = fn.NewBlock();
                current.End = new BranchT { Cond = Cond.Eq, A = plusOne, B = Opnd.Const(0), Then = measure, Else = known };
                Enter(known);
                Emit(new BinI { Op = BinOp.Sub, Dst = d, A = plusOne, B = Opnd.Const(1) });
                current.End = new JumpT { Target = done };
                Enter(measure);
                Emit(new TextI { Op = TextOp.Length, Dst = d, A = at });
                VReg keep = fn.NewValue(false);
                Emit(new BinI { Op = BinOp.Add, Dst = keep, A = d, B = Opnd.Const(1) });
                Emit(new StoreI { Place = home, Src = keep, Kind = MemKind.D32 });
                current.End = new JumpT { Target = done };
                Enter(done);
                return d;
            }
            Emit(new TextI { Op = TextOp.Length, Dst = d, A = at });
            return d;
        }

        /// <summary>A str of the method's own, or a class's with a size, given a text: copied in, too long an error.</summary>
        bool SetText(Expr target, Expr value)
        {
            if (TableSlot(target))
            {
                if (!(value.Type.IsString && CanText(value) || CanPart(value))) return false;
                PutText(target, value, append: false);
                return true;
            }
            if ((CanSlot(target) || TableSlot(target) || CanFix(target)) && Real(value).IsTextPointer)
            {
                PutText(target, value, append: false);
                return true;
            }
            if (CanSlot(target))
            {
                if (!(value.Type.IsString && CanText(value) || value.Type.IsNumeric || value.Type.IsWide || value.Type.IsFloat)) return false;
                PutText(target, value, append: false);
                return true;
            }
            if (CanFix(target) && !value.Type.IsString && CanPart(value))
            {
                PutText(target, value, append: false);
                return true;
            }
            string? place = target switch
            {
                NameExpr { Symbol: VariableSymbol v } when frameTexts.ContainsKey(v) => TextPlace(v),
                NameExpr { Symbol: VariableSymbol { Grows: false, TextRef: false } g } when !Ours(g) && !g.Type.IsArray && g.Capacity > 0 && SimpleLabel(g.Label) => g.Label,
                _ => null,
            };
            if (place == null && CanFix(target) && CanPart(value))
            {
                // a str field with a size (through an object, a pointer, self): the fixed store
                PutText(target, value, append: false);
                return true;
            }
            if (place == null || !value.Type.IsString || !CanText(value)) return false;
            int room = target is NameExpr { Symbol: VariableSymbol t } ? t.Capacity : 0;
            VReg from = TextAddress(value);
            Emit(new TextI { Op = TextOp.Copy, A = from, Place = place, Room = room, Held = HeldStores() });
            return true;
        }
    }
}
