# Programs made at random that bind: methods full of statements of every kind over variables of every type, where
# a statement the binder refuses is taken out until nothing is (with the port's binder, which says what the C#'s
# does). What the form, the steps over it, the registers and the assembly are compared on, beside real programs.
import os, random, re, subprocess
from concurrent.futures import ThreadPoolExecutor

WHOLE = ["int", "u8", "u16", "u32", "i8", "i16", "i64", "u64"]
FLOATS = ["f32", "f64"]
# what every method can name: class variables (c_), the method's own (v_), its parameters (p_)
DECLARED = [("%s %s_int: 5;", "int"), ("%s %s_int2: -3;", "int"), ("%s %s_u8: 200;", "u8"), ("%s %s_u16: 999;", "u16"), ("%s %s_u32: 77;", "u32"), ("%s %s_i8: -9;", "i8"), ("%s %s_i16: -300;", "i16"),
            ("%s %s_i64: 12345;", "i64"), ("%s %s_u64: 99;", "u64"), ("%s %s_bln: true;", "bln"), ("%s %s_chr: 'q';", "chr"), ("%s %s_f32: 1.5;", "f32"), ("%s %s_f64: 2.25;", "f64"),
            ("%s %s_mode: Mode.ON;", "Mode")]
HEAD = '''interface.Shape
{
	[Area: : int]
	[Grow: int by;]
}
struct.Square has Shape
{
	int side;
	[Area: : int]
	[end: side * side]
	[Grow: int by: 1;]
		side++ by;
	[end]
}
struct.Round has Shape
{
	f64 r;
	u8 tag;
	[Area: : int]
	[end: (r * r * 3.0) as int]
	[Grow: int by: 1;]
		r is r + by;
	[end]
}
struct.Spot
{
	int x;
	i64 y;
	u8 small;
	f32 part;
	int three[3];
	str name: [12];
	[Sum: int more: 0; : int]
	[end: x + more + small]
}
struct.Node
{
	int value;
	ref Node next;
	new Node own_;
	int list[];
	new str word;
	Spot spot;
}
enum.Mode
{
	OFF
	ON
	BUSY: 7
}
'''


class Maker:
    def __init__(self, seed):
        self.r = random.Random(seed)
        self.fresh = 0

    def pick(self, a): return self.r.choice(a)
    def new(self): self.fresh += 1; return f"n{self.fresh}"

    def where(self): return self.pick(["v", "v", "v", "c", "p"])

    def whole(self, deep):
        r, p = self.r, self.pick
        k = r.random()
        if deep <= 0 or k < .25:
            if r.random() < .35: return str(p([0, 1, 2, 3, 4, 5, 7, 8, 10, 12, 16, 31, 32, 63, 64, 100, 127, 255, 256, 1000, 4095, 4096, 65535, 65536, 1000000, 2147483647, 4294967295, 5000000000]))
            if self.loops and r.random() < .5: return p(self.loops)
            return f"{self.where()}_{p(['int', 'int', 'int2', 'u8', 'u16', 'u32', 'i8', 'i16', 'i64', 'u64'])}"
        if k < .60: return f"({self.whole(deep - 1)} {p(['+', '-', '*', '+', '-', '*', '&', '|', '^', '<<', '>>', '/', '%'])} {self.whole(deep - 1)})"
        if k < .66: return f"(-{self.whole(0)})" if r.random() < .5 else f"(~{self.whole(deep - 1)})"
        if k < .78: return f"({self.any(deep - 1)} as {p(WHOLE)})"
        if k < .90: return self.place(deep - 1)
        if k < .97: return self.call(deep - 1)
        return p(["v_list.len", "v_text.len", "c_many.len", "v_spot.name.len", "v_node.list.len", "(sizeof Spot)", "c_bytes.max", "v_mode as int", "v_chr as int"])

    def place(self, deep):          # somewhere a whole number is kept
        i = self.index(deep)
        return self.pick([f"v_array:{i}", f"c_bytes:{i}", f"v_list:{i}", f"c_many:{i}", "v_spot.x", "v_spot.small", "c_spot.x", f"v_spot.three:{i}", "v_node.value", "v_node.spot.x", f"v_node.list:{i}",
                          "v_ref.value", "v_ref.next.value", f"v_grid:{i}:{self.index(0)}", f"c_spots:{i}.x", f"c_spots:{i}.small", f"p_ptr:{i}", f"p_words:{i}", f"v_nodes:{i}.value", "v_spot.y", "c_node.spot.y",
                          f"c_shorts:{i}", f"c_longs:{i}", f"c_spots:{i}.three:{self.index(0)}"])

    def index(self, deep):
        if self.loops and self.r.random() < .6: return self.pick(self.loops)
        k = self.r.random()
        return self.pick(["0", "1", "2"]) if k < .5 else self.pick(["v_int", "p_int", "v_u8", "c_int"]) if k < .75 else f"({self.whole(max(deep, 0))} & 1)"

    def fraction(self, deep):
        r, p = self.r, self.pick
        k = r.random()
        if deep <= 0 or k < .3: return p(["1.5", "0.0", "0.1", "-2.0", "1000000.0", "v_f64", "v_f32", "c_f64", "c_f32", "p_f64", "p_f32", "v_spot.part", "c_floats:1", "v_doubles:v_u8"])
        if k < .7: return f"({self.fraction(deep - 1)} {p(['+', '-', '*', '/'])} {self.fraction(deep - 1) if r.random() < .8 else self.whole(0)})"
        if k < .8: return f"({self.whole(deep - 1)} as {p(FLOATS)})"
        if k < .9: return f"(Half: {self.fraction(deep - 1)})"
        return f"(-{self.fraction(0)})"

    def truth(self, deep):
        r, p = self.r, self.pick
        k = r.random()
        if deep <= 0 or k < .12: return p(["v_bln", "c_bln", "p_bln", "true", "false", "v_ref exists", "v_node.next is empty", "v_mode is Mode.ON", "v_chr is 'x'", "v_text is 'abc'", "p_ptr is 0", "c_mode is not v_mode"])
        if k < .55: return f"{self.whole(deep - 1)} {p(['<', '>', '<=', '>=', 'is', 'is not'])} {self.whole(deep - 1)}"
        if k < .65: return f"{self.fraction(deep - 1)} {p(['<', '>', '<=', '>=', 'is', 'is not'])} {self.fraction(deep - 1)}"
        if k < .9: return f"({self.truth(deep - 1)}) {p(['and', 'or'])} ({self.truth(deep - 1)})"
        return f"not ({self.truth(deep - 1)})"

    def text(self, deep):
        r, p = self.r, self.pick
        k = r.random()
        if k < .5: return p(["'abc'", "''", "'a longer text than the others'", "v_text", "c_text", "p_text", "v_node.word", "v_spot.name", "v_words:1", "v_short"])
        if k < .7: return f"({self.text(0)} {self.any(0)})"
        if k < .8: return f"({self.text(0)} {self.any(deep - 1)} {self.text(0)})"
        return p(["(Named: v_int)", "(Named: c_u8)", f"(Named: {self.whole(max(deep - 1, 0))})"])

    def any(self, deep):
        k = self.r.random()
        if k < .55: return self.whole(deep)
        if k < .75: return self.fraction(deep)
        if k < .85: return f"({self.truth(deep)})"
        return self.pick(["v_chr", "v_bln", "v_mode", "c_chr", "v_text:0", "'z'"])

    def call(self, deep):
        a = lambda: self.whole(deep)
        return self.pick([lambda: f"(Add: {a()} {a()})", lambda: f"(Wide: {a()} {self.pick(['v_i64', 'c_i64', '3'])})", lambda: f"(v_spot.Sum: {a()})", lambda: "(c_node.spot.Sum: 4)", lambda: "(v_shape.Area)",
                          lambda: f"(Measure: v_square)", lambda: f"(Total: v_array)", lambda: "(Total: v_list)", lambda: f"(v_pick: {a()} {a()})", lambda: f"(Many: {a()} {a()} {self.fraction(0)} {self.text(0)} {a()} {self.fraction(0)} {a()})",
                          lambda: f"(Small: {a()})"])()

    # each statement is a list: lines, or lists of statements inside
    def statement(self, deep):
        r, p = self.r, self.pick
        w = lambda: self.where()
        k = r.random()
        if k < .30:
            t = p(WHOLE)
            if r.random() < .35: return [f"{self.place(1)} {p(['is', 'is', '++', '--', '**'])} {self.whole(2)};"]
            return [f"{w()}_{t} {p(['is', 'is', 'is', '++', '--', '**', '//', '%%', '^^'])} {self.whole(p([0, 1, 2, 3]))};"]
        if k < .36:
            t = p(FLOATS)
            return [f"{w()}_{t} {p(['is', 'is', '++', '--', '**', '//'])} {self.fraction(p([0, 1, 2]))};"]
        if k < .39: return [f"{w()}_bln is ({self.truth(2)});"]
        if k < .47:
            t = p(["v_text", "c_text", "v_node.word", "v_spot.name", "v_short", "v_words:1", "p_text"])
            if r.random() < .5: return [f"{t} is {self.text(2)};"]
            return [f"{t}++ {' '.join(p([self.text(0), self.any(1), 'v_chr', self.text(1)]) for _ in range(p([1, 1, 2, 3])))};"]
        if k < .52: return [f"log {' '.join(p([self.text(0), self.any(1), self.whole(1)]) for _ in range(p([1, 2, 3])))} '\\n';"]
        if k < .56: return [f"{p(['v_list', 'c_many', 'v_node.list', 'c_node.list'])}++ {' '.join(self.whole(1) for _ in range(p([1, 1, 2])))};"]
        if k < .58:
            n = self.new()
            return [f"{p(WHOLE + FLOATS + ['bln', 'Mode', 'chr'])} {n}: {self.any(1)};", f"log {n} '\\n';"]
        if deep > 0:
            if k < .70:
                s = [f"if {self.truth(p([0, 1, 1, 2]))}", self.block(deep - 1)]
                if r.random() < .2: s += [";;", f"elif {self.truth(1)}", self.block(deep - 1)]
                if r.random() < .4: s += [";;", "else", self.block(deep - 1)]
                return s + [";;"]
            if k < .78:
                n = self.new()
                self.loops.append(n)
                form = r.randrange(9)
                limit = p(["3", "4", "v_array.len", "v_list.len", "c_many.len", "p_int", "v_int", "c_bytes.len", "v_u8"])
                head = (f"while int {n}: {p(['0', '0', '0', '1', 'v_int'])}; {n} < {limit}; {n}++{p(['', '', '', ' 2'])};" if form < 5 else f"while int {n}: {limit} - 1; {n} >= 0; {n}--;" if form < 7
                        else f"while u32 {n}: 0; {n} < {p(['3', 'v_u32', 'c_bytes.len as u32'])}; {n}++;" if form < 8 else f"while i64 {n}: 0; {n} < {p(['5', 'v_i64', 'c_i64'])}; {n}++;")
                body = self.block(deep - 1) if r.random() < .6 else [self.simple_loop(n) for _ in range(p([1, 1, 2, 3]))]
                self.loops.pop()
                return [head, body, ";;"]
            if k < .82:
                n = self.new()
                a, use = p([("v_array", n), ("v_list", n), ("c_many", n), ("c_bytes", n), ("c_spots", n + ".x"), ("v_nodes", n + ".value"), ("v_words", None), ("c_floats", None), ("v_node.list", n), ("v_grid:1", n)])
                if use: self.loops.append(use)
                body = self.block(deep - 1)
                if use:
                    self.loops.pop()
                    if r.random() < .5: body = [[f"{p(['v_int', 'v_i64', 'c_int', 'v_u32'])}++ {use};"]] + body[:p([0, 1, 9])]
                else: body = body + [[f"log {n};"]]
                return [f"while each {n} in {a}", body, ";;"]
            if k < .84: return [f"while {self.truth(1)}", self.block(deep - 1) + [["break;"]], ";;"]
            if k < .88:
                on, kinds = p([("v_int", ["0", "1", "2", "3", "-4", "9"]), ("v_mode", ["Mode.ON", "Mode.OFF", "Mode.BUSY"]), ("v_chr", ["'a'", "'b'", "'c'", "'x'", "'q'"]), ("c_u8", ["1", "2", "3", "4", "5", "200"]), ("v_text", ["'abc'", "'x'", "''"]), ("v_i64", ["1", "2", "5000000000"])])
                r.shuffle(kinds)
                s = [f"when {on}"]
                for v in kinds[:p([1, 2, 3, 6])]: s += [[[f"is {v}", self.block(deep - 1), ";;"]]]
                if r.random() < .5: s += [[["else", self.block(deep - 1), ";;"]]]
                return s + [";;"]
            if k < .90:
                n = self.new()
                return [f"if call {p(['v_int is Risky: ' + self.whole(1), 'Fails: ' + self.whole(1)])} throws {n}", [[f"log {n}.text '\\n';"]] + self.block(deep - 1), ";;"]
            if k < .91: return ["locked c_lock", self.block(deep - 1), ";;"]
            if k < .92:
                n = self.new()
                return [f"if v_shape is Square {n}", [[f"{n}.side is {self.whole(1)};"]], ";;", "else", self.block(deep - 1), ";;"]
        n = self.new()
        return self.pick([
            lambda: [f"atomic c_int++ {self.whole(1)};"], lambda: [f"atomic c_i64 is {self.whole(1)};"], lambda: [f"atomic c_int is {self.whole(1)} when {self.whole(0)};"],
            lambda: [f"call Nothing: {self.whole(1)} {self.text(1)};"], lambda: [f"call Change: addr v_int v_text v_spot;"], lambda: ["call Fill: v_array;"], lambda: [f"call v_shape.Grow: {self.whole(1)};"],
            lambda: ["v_ref is v_node as ref;"], lambda: ["v_ref is v_ref.next;"], lambda: ["v_ref is empty;"], lambda: [f"new Node {n}: {self.whole(0)};", f"v_node.own_ takes {n};"], lambda: ["free v_node.own_;"],
            lambda: ["v_node.next is c_node as ref;"], lambda: ["c_spot is v_spot;"], lambda: ["v_spot is c_spots:1;"], lambda: [f"c_spots:{self.index(0)} is v_spot;"], lambda: ["v_array is c_ints;"],
            lambda: ["v_bln is (v_spot is c_spot);"], lambda: [f"return;"], lambda: ["break;"], lambda: ["continue;"], lambda: [f"throw 'stopped ' {self.whole(0)};"],
            lambda: [f"v_vec is v_vec {p(['+', '-', '*'])} c_vec;"], lambda: [f"v_vec:1 is {self.whole(1)};"], lambda: ["v_int is v_vec:2 + v_vec.Sum;"], lambda: [f"v_vecf is v_vecf {p(['+', '*', '/'])} 2.0;", "v_f64 is v_vecf:0;"],
            lambda: ["v_vec is vec<int>.Load: p_words;"], lambda: ["log v_vec '\\n';"], lambda: ["v_list.len is 1;"], lambda: ["v_text is '';"], lambda: [f"v_words:{self.index(0)} is {self.text(1)};"],
            lambda: ["v_pick is addr Add;"], lambda: [f"p_ptr is p_ptr + {self.whole(0)};"], lambda: [f"p_words is addr v_array;"], lambda: [f"p_ptr is addr c_bytes;"], lambda: [f"v_mode is {p(['Mode.ON', 'Mode.OFF', 'c_mode'])};"],
            lambda: [f"v_chr is {p(['v_text:0', chr(39) + 'b' + chr(39), 'c_chr', '(v_int & 127) as chr'])};"], lambda: [f"exit {self.whole(0)};"], lambda: [f"c_floats:{self.index(0)} is {self.fraction(1)};"],
            lambda: [f"new Spot {n};", f"{n}.x is {self.whole(1)};", f"log {n}.x;"], lambda: [f"Spot {n}: v_spot;", f"v_int is {n}.x;"], lambda: [f"new Spot {n}[3];", f"{n}:1.x is {self.whole(1)};", f"v_int is {n}:1.x;"],
            lambda: [f"str {n}: {self.text(1)};", f"log {n} '\\n';"], lambda: [f"str {n}[];", f"{n}++ {self.text(1)};", f"log {n}:0;"], lambda: [f"call Take: v_list;"], lambda: [f"v_shape is v_square as ref;"],
            lambda: ["debug 'here ' v_int '\\n';"], lambda: ["call Mem.Fill: addr c_bytes 7 5;"], lambda: ["call Mem.Copy: addr v_array p_ptr 8;"], lambda: [f"log (v_int is 3) (v_f64 as f32);"]])()

    def simple_loop(self, n):
        a, b = self.pick(["c_ints", "v_array", "v_list", "c_many", "c_bytes", "c_floats", "v_doubles", "c_shorts", "c_longs", "p_words", "p_ptr"]), self.pick(["c_ints", "v_array", "c_many", "c_bytes", "c_floats", "v_doubles", "c_shorts", "c_longs", "p_words", "p_ptr"])
        c = self.pick(["3", "v_int", "p_int", "v_f64", "c_u8", "1.5", n, "p_f32"])
        op, sign = self.pick(["is", "is", "is", "++", "--", "**"]), self.pick(["+", "-", "*", "&", "|", "^", "<<", ">>"])
        return self.pick([[f"{a}:{n} {op} {b}:{n} {sign} {c};"], [f"{a}:{n} {op} {b}:{n};"], [f"{a}:{n} is {c};"], [f"{self.pick(['v_int', 'v_i64', 'v_u32', 'c_int', 'v_f64'])}++ {b}:{n};"], [f"{a}:{n} is {b}:{n} {sign} {a}:{n};"],
                          [f"{a}:{n} is {b}:({n} + 1);"], [f"v_i64++ {a}:{n} * {b}:{n};"], [f"{a}:({n} * 2) is {b}:{n};"], [f"v_int is v_int {self.pick(['^', '&', '|'])} {b}:{n};"], [f"{a}:{n} is ({b}:{n} as f64 * 0.5) as int;"]])

    def block(self, deep): return [self.statement(deep) for _ in range(self.pick([1, 1, 2, 3]))]

    def method(self, k):
        self.loops = []
        gives = self.pick(["", "", "int", "i64", "f64", "bln", "str", "u32"])
        own = ["\t\t" + (d % (t, "v")) for d, t in DECLARED] + [
            "\t\tint v_array: 1 2 3 4;", "\t\tint v_list[];", "\t\tv_list++ 5 6 7;", "\t\tstr v_text: 'some text';", "\t\tstr v_short: [30];", "\t\tSpot v_spot;", "\t\tnew Node v_node;", "\t\tref Node v_ref: v_node as ref;",
            "\t\tint v_grid[2][3];", "\t\tnew Node v_nodes[2];", "\t\tstr v_words: 'one' 'two';", "\t\tf64 v_doubles[4];", "\t\tnew Square v_square: 3;", "\t\tref Shape v_shape: v_square as ref;",
            "\t\tvec<int> v_vec: 1 2 3 4;", "\t\tvec<f32> v_vecf: 1.0 2.0 3.0 4.0;", "\t\tmethod<int int : int> v_pick: addr Add;"]
        # (each only when it's used, so a method can be small too)
        body = [self.statement(2) for _ in range(self.pick([1, 2, 3, 4, 6, 9]))]
        end = {"": "", "int": self.whole(1), "i64": self.whole(2), "f64": self.fraction(1), "bln": f"({self.truth(1)})", "str": self.text(1), "u32": f"({self.whole(1)} & 255) as u32"}[gives]
        params = "int p_int: 2; int p_int2: 4; u8 p_u8: 5; u16 p_u16: 6; u32 p_u32: 7; i8 p_i8: 1; i16 p_i16: 2; i64 p_i64: 8; u64 p_u64: 9; bln p_bln: true; f32 p_f32: 0.5; f64 p_f64: 1.25; str p_text: 'given'; ptr<u8> p_ptr: 0; ptr<int> p_words: 0;"
        return own, params, body, gives, end, k


def lines_of(body, tabs, out, where, path=()):
    for i, s in enumerate(body):
        at = path + (i,)
        for j, x in enumerate(s):
            if isinstance(x, str):
                out.append("\t" * tabs + x)
                where.append(at)
            else: lines_of(x, tabs + 1, out, where, at + (j,))


def used(lines, declared):
    text = "\n".join(lines)
    keep, names = [], set(re.findall(r"\b[vpc]_\w+", text))
    for d in reversed(declared):        # (one declared from another needs that too)
        n = re.search(r"\bv_\w+", d).group(0)
        if n in names:
            keep.append(d)
            names |= set(re.findall(r"\bv_\w+", d))
    return keep[::-1]


def text_of(methods):
    out, where = HEAD.rstrip("\n").split("\n"), []
    out += ["phi.Made:Program", "{"] + ["\t" + (d % (t, "c")) for d, t in DECLARED] + [
        "\tint c_many[];", "\tc_many++ 9 8 7 6 5;", "\tu8 c_bytes[16];", "\tint c_ints: 4 3 2 1;", "\ti16 c_shorts[20];", "\ti64 c_longs[20];", "\tf32 c_floats[20];", "\tstr c_text: 'class text';", "\tSpot c_spot;",
        "\tSpot c_spots[3];", "\tnew Node c_node;", "\tlock c_lock;", "\tvec<int> c_vec: 5 6 7 8;", ""] + '''	[Add: int a: 0; int b: 0; : int]
	[end: a + b]
	[Wide: i64 a: 0; i64 b: 0; : i64]
	[end: a * b - 1]
	[Small: u8 a: 0; : int]
	[end: a]
	[Half: f64 a: 0.0; : f64]
	[end: a / 2.0]
	[Named: int n: 0; : str]
	[end: ('n' n)]
	[Measure: Square s; : int]
	[end: s.side]
	[Total: int all[]; : int]
		int sum: 0;
		while each n in all
			sum++ n;
		;;
	[end: sum]
	[Many: int a: 0; i64 b: 0; f64 c: 0.0; str d: ''; u8 e: 0; f32 f: 0.0; int g: 0; : int]
	[end: a + e + g + d.len]
	[Risky: int n: 0; : int]
		if n > 10
			throw 'too many: ' n;
		;;
	[end: n]
	[Fails: int n: 0;]
		if n > 0
			throw 'fails';
		;;
	[end]
	[Nothing: int n: 0; str t: '';]
	[end]
	[Change: ptr<int> n; str t; Spot s;]
		s.x++ 1;
		t++ 'x';
	[end]
	[Fill: int all[];]
		all:0 is 1;
	[end]
	[Take: int all[];]
	[end]'''.split("\n")
    where = [None] * len(out)
    for own, params, body, gives, end, k in methods:
        lines, at = [], []
        lines_of(body, 2, lines, at)
        head = [f"\t[Go{k}: {params}{' : ' + gives if gives else ''}]"]
        own = used(lines + [end], own)
        out += head + own + lines + [f"\t[end{': ' + end if gives else ''}]"]
        where += [None] * (len(head) + len(own)) + [(k, p) for p in at] + [(k, None)]
    out += [f"\tcall Go{m[5]};" for m in methods] + ["\tlog 'done\\n';", "}", ""]
    where += [None] * (len(methods) + 3)
    return "\n".join(out), where


ERROR = re.compile(r"^error \S+ -?\d+--?\d+ (\d+):\d+", re.M)
SAFE = {"": "", "int": "0", "i64": "0", "f64": "0.0", "bln": "true", "str": "''", "u32": "0"}


def make(path, seed, port, count=8):
    maker = Maker(seed)
    methods = [maker.method(k) for k in range(count)]
    for turn in range(60):
        text, where = text_of(methods)
        with open(path, "w") as f:
            f.write(text)
        said = subprocess.run([port, path, "macos", "all"], capture_output=True).stdout.decode(errors="replace")
        wrong = {int(n) for n in ERROR.findall(said)} if not said.startswith("program") else set()
        if not wrong: return path if said.startswith("program") else None
        gone = {where[n - 1] for n in wrong if n - 1 < len(where) and where[n - 1]}
        if not gone:        # (what every program has is wrong)
            print(path, 'has mistakes outside its statements:', re.findall(r'^error .*', said, re.M)[:3])
            return None
        for k, p in sorted(gone, key=lambda g: (g[0], g[1] or ()), reverse=True):
            if p is None:
                own, params, body, gives, end, _ = methods[k]
                methods[k] = (own, params, body, gives, SAFE[gives], k)
                continue
            inside = methods[k][2]
            for step in p[:-1]:
                inside = inside[step] if step < len(inside) else []
            if p[-1] < len(inside): del inside[p[-1]]
    return None


def code(folder, count, seed, port):
    os.makedirs(folder, exist_ok=True)
    with ThreadPoolExecutor(6) as at_once:
        made = list(at_once.map(lambda i: make(os.path.join(folder, f"{i}.phi"), seed * 100003 + i, port), range(count)))
    return [m for m in made if m]
