#!/usr/bin/env python3
"""Writes the tests of PHI's rule for a whole number going into another whole-number type
(Plan.md, "Whole numbers: a number never changes on its way into another type"):

  tests/number_conversions.phi           a 32-bit kernel
  tests/number_conversions_program.phi   the same as a program (every system)
  tests/number_conversions.expected      what both must print, worked out here from the rule
  tests/number_conversions_program.expected
  tests/number_conversion_errors.phi     what's refused when building, and what isn't

Every whole-number type goes into every other the rule lets in without `as`: each at its type's
edges, through a declaration, an assignment, a parameter, a result, a struct's field, an array's
element and a method value. Where every value fits, each comes out as itself. Where only the sign
can change it (u32 and int, u64 and i64, i8 into u8, a signed one into any wider unsigned one), a
value that doesn't fit is the error `if call ... throws` catches, and one that fits is itself;
inside `unsafe` it keeps the same bits. The expected output isn't a run's: it's the rule's, so a
run that differs on any system or from either code generator is a bug in PHI, not a new answer.

The errors test (number_conversion_errors.phi) has its .errors written from a run and read
through by hand: each narrowing refused, and none for what the compiler can see fits.

python3 tools/widths/conversions.py, then phi test -f number_conversion.
"""
import os

TYPES = [("i8", 8, True), ("u8", 8, False), ("i16", 16, True), ("u16", 16, False),
         ("int", 32, True), ("u32", 32, False), ("i64", 64, True), ("u64", 64, False)]
BITS = {n: b for n, b, s in TYPES}
SIGNED = {n: s for n, b, s in TYPES}

def rng(name):
    b, s = BITS[name], SIGNED[name]
    return (-(1 << (b - 1)), (1 << (b - 1)) - 1) if s else (0, (1 << b) - 1)

def values(name):
    low, high = rng(name)
    found = [0, 1, 2, high - 1, high]
    if SIGNED[name]: found += [-1, -2, low + 1, low]
    else: found += [high // 2, high // 2 + 1]
    return found

def literal(v, name):
    """A number as PHI reads it where a value goes: a negative one is (0 - n), the least of all one more below."""
    if v >= 0: return f"0x{v:X}" if v > 0x7FFFFFFF else str(v)
    if v == rng(name)[0]: return f"(0 - {-(v + 1)} - 1)"
    return f"(0 - {-v})"

def article(name): return ("an " if name[0] == "i" else "a ") + name

def subset(s, t):
    sl, sh = rng(s); tl, th = rng(t)
    return tl <= sl and sh <= th

def sign_only(s, t):
    """Not every value fits, but not narrower: only the sign can change it (checked as it runs)."""
    return not subset(s, t) and BITS[t] >= BITS[s]

def bits_of(v, t):
    """What `unsafe` keeps: the same bits, read as t."""
    b = BITS[t]
    v &= (1 << b) - 1
    return v - (1 << b) if SIGNED[t] and v >> (b - 1) else v

def refusal(s, t, what):
    if not SIGNED[t]: text = f"a negative number can't be {article(t)}"
    elif s == "u32" and t == "int": text = "a u32 of 2 billion or more can't be an int"
    else: text = f"{article(s)} of {1 << (BITS[t] - 1)} or more can't be {article(t)}"
    return f"{text} ({what})"

PATHS = ["declared", "assigned", "parameter", "returned", "field", "element", "method value"]

def what(path, t, s):
    return {
        "declared": "'d'",
        "assigned": f"'c_{t}'",
        "parameter": f"parameter 'p' of Take_{t}",
        "returned": "the returned value",
        "field": f"'holder.f_{t}'",
        "element": f"'kept_{t}'",
        "method value": f"argument 1 of mv_{t}",
    }[path]

def gives(t):
    """What a method that gives back a t says it gives: a whole number of under 32 bits is an int or a u32."""
    return t if BITS[t] >= 32 else "int" if SIGNED[t] else "u32"

def pairs():
    for s, _, _ in TYPES:
        for t, _, _ in TYPES:
            if s != t and (subset(s, t) or sign_only(s, t)): yield s, t

def program(kind):
    out = []
    w = out.append
    w("# Made by tools/widths/conversions.py: every whole-number type into every other that PHI lets")
    w("# in without `as`, at each type's edges, through every place a value goes; the expected output")
    w("# is the rule's, worked out by the script, not a run's.")
    w("struct.Holder")
    w("{")
    for t, _, _ in TYPES: w(f"\t{t} f_{t};")
    w("}")
    w("")
    w(f"phi.{'NumberConversions:Program' if kind == 'program' else 'Test:Kernel'}")
    w("{")
    w("\tHolder holder;")
    for t, _, _ in TYPES:
        w(f"\t{t} v_{t}: {' '.join(literal(v, t) for v in values(t))};")
        w(f"\t{t} c_{t}: 0;")
        w(f"\t{t} kept_{t}[2];")
        w(f"\tmethod<{t}> mv_{t}: addr Echo_{t};")
    w("")
    for s, t in pairs():
        n = len(values(s))
        i = f"i_{s}_{t}"
        w(f"\twhile int {i}: 0; {i} < {n}; {i}++;")
        w(f"\t\tlog '{s}>{t} ' v_{s}:{i} ':';")
        for k, path in enumerate(PATHS):
            w(f"\t\tif call To_{s}_{t}_{k}: v_{s}:{i} throws err")
            w(f"\t\t\tlog ' !' err.text;")
            w("\t\t;;")
        if sign_only(s, t):
            w(f"\t\tlog ' unsafe';")
            w(f"\t\tcall Unsafe_{s}_{t}: v_{s}:{i};")
        w("\t\tlog '\\n';")
        w("\t;;")
    w("\tlog 'done\\n';")
    if kind == "program": w("\texit 0;")
    w("")
    for t, _, _ in TYPES:
        w(f"\t[Take_{t}: {t} p: 0;]")
        w(f"\t\tlog ' ' p;")
        w("\t[end]")
        w(f"\t[Echo_{t}: {t} p: 0;]")
        w(f"\t\tlog ' ' p;")
        w("\t[end]")
    for s, t in pairs():
        body = [
            [f"\t\t{t} d: x;", "\t\tlog ' ' d;"],
            [f"\t\tc_{t} is x;", f"\t\tlog ' ' c_{t};"],
            [f"\t\tcall Take_{t}: x;"],
            None,
            [f"\t\tholder.f_{t} is x;", f"\t\tlog ' ' holder.f_{t};"],
            [f"\t\tkept_{t}:1 is x;", f"\t\tlog ' ' kept_{t}:1;"],
            [f"\t\tcall mv_{t}: x;"],
        ]
        for k, lines in enumerate(body):
            if lines is None:
                # a result: the value goes in as the method gives it back (a method gives a
                # whole number of under 32 bits as an int or a u32)
                w(f"\t[Give_{s}_{t}: {s} x: 0; : {gives(t)}]")
                w("\t[end: x]")
                w(f"\t[To_{s}_{t}_{k}: {s} x: 0;]")
                w(f"\t\t{gives(t)} r: (Give_{s}_{t}: x);")
                w("\t\tlog ' ' r;")
                w("\t[end]")
                continue
            w(f"\t[To_{s}_{t}_{k}: {s} x: 0;]")
            for line in lines: w(line)
            w("\t[end]")
        if sign_only(s, t):
            w(f"\t[Unsafe_{s}_{t}: {s} x: 0;]")
            w(f"\t\t{t} d: 0;")
            w("\t\tunsafe")
            w("\t\t\td is x;")
            w("\t\t;;")
            w("\t\tlog ' ' d;")
            w("\t[end]")
    w("}")
    return "\n".join(out) + "\n"

def expected():
    out = []
    for s, t in pairs():
        for v in values(s):
            line = f"{s}>{t} {v}:"
            for path in PATHS:
                into = gives(t) if path == "returned" else t
                lo, hi = rng(into)
                if lo <= v <= hi: line += f" {v}"
                else: line += " !" + refusal(s, into, what(path, t, s))
            if sign_only(s, t): line += f" unsafe {bits_of(v, t)}"
            out.append(line)
    out.append("done")
    return "\n".join(out) + "\n"

def errors_program():
    """What the rule refuses when building, one to a line, and what it lets in (no error)."""
    out = []
    w = out.append
    w("# Made by tools/widths/conversions.py: each narrowing PHI refuses when building, and what the")
    w("# compiler can see fits is number_conversion_fits. NAME.errors is a run's, read through by hand.")
    w("phi.NumberConversionErrors:Kernel")
    w("{")
    for t, _, _ in TYPES: w(f"\t{t} v_{t}: 1;")
    w("\tchr v_chr: 'a';")
    w("")
    w("\t# narrower: refused")
    for s, _, _ in TYPES:
        for t, _, _ in TYPES:
            if BITS[t] < BITS[s]: w(f"\t{t} n_{s}_{t}: v_{s};")
    w("\tchr n_int_chr: v_int;")
    w("\tchr n_u16_chr: v_u16;")
    w("\t# a written number that doesn't fit: refused, at each end")
    for t, _, _ in TYPES:
        lo, hi = rng(t)
        if t != "u64": w(f"\t{t} k_{t}_over: {hi + 1};")
        # (one below an int's least is worked out in 64 bits: 0 - 2147483649 would be a u32's sum,
        # which wraps; see PHI-Code-Library docs/phi-notes.md, 2026-12-07)
        under = f"(0 as i64) - {-(lo - 1)}" if t == "int" else literal(lo - 1, "i64")
        if t != "i64": w(f"\t{t} k_{t}_under: {under};")
    w("")
    w("\t# just past what fits: refused")
    w("\tu8 x_and: v_u32 & 256;")
    w("\tu8 x_shift: v_u32 >> 23;")
    w("\ti8 x_shift_signed: v_int >> 23;")
    w("\tu8 x_rem: v_int % 10;")
    w("\tu8 x_mul: v_u8 * 2;")
    w("\tu16 x_sum: v_u16 + v_u16;")
    w("\tint x_wide_and: v_i64 & 0xFFFFFFFF;")
    w("\tu8 x_answer: 0;")
    w("\tif call x_answer is Answer throws err")
    w("\t\tlog err;")
    w("\t;;")
    w("")
    w("\t[Answer]")
    w("\t[end: 300]")
    w("}")
    return "\n".join(out) + "\n"

FITS_VALUES = {"i8": -100, "u8": 200, "i16": -30000, "u16": 60000, "int": -123456789, "u32": 0xDEADBEEF,
               "i64": -1234567890123, "u64": 0xFEDCBA9876543210}

def fits_program(kind):
    """What the compiler can see fits goes in without `as`, and comes out as itself: each printed,
    the expected worked out here from the same values."""
    v = FITS_VALUES
    cases = [
        ("u8", "v_u32 & 255", v["u32"] & 255),
        ("u8", "v_int & 0xFF", v["int"] & 0xFF),
        ("u8", "v_u32 >> 24", v["u32"] >> 24),
        ("i8", "v_int >> 24", v["int"] >> 24),
        ("u16", "v_u32 >> 16", v["u32"] >> 16),
        ("u8", "v_u32 % 10", v["u32"] % 10),
        ("u8", "v_u16 / 300", v["u16"] // 300),
        ("u16", "v_u16 | v_u8", v["u16"] | v["u8"]),
        ("u16", "v_u8 ^ v_u16", v["u8"] ^ v["u16"]),
        ("u16", "v_u8 * 200", v["u8"] * 200),
        ("u16", "v_u8 + v_u8", v["u8"] + v["u8"]),
        ("int", "v_i64 & 0x7FFFFFFF", v["i64"] & 0x7FFFFFFF),
        ("u32", "v_u64 >> 32", v["u64"] >> 32),
        ("u8", "v_chr", 97),
        ("u8", "v_int > 3", 0),
        ("u8", "v_u32 as u8", v["u32"] & 255),
    ]
    out = []
    w = out.append
    w("# Made by tools/widths/conversions.py: what the compiler can see fits a narrower type goes in")
    w("# without `as` (a mask, a shift, a remainder, a counted loop's counter), and is itself.")
    w(f"phi.{'NumberConversionFits:Program' if kind == 'program' else 'Test:Kernel'}")
    w("{")
    for t, _, _ in TYPES: w(f"\t{t} v_{t}: {literal(v[t], t)};")
    w("\tchr v_chr: 'a';")
    for k, (t, expr, _) in enumerate(cases):
        w(f"\t{t} m_{k}: {expr};")
        w(f"\tlog '{t} {expr}: ' m_{k} '\\n';")
    for t, _, _ in TYPES:
        lo, hi = rng(t)
        w(f"\t{t} low_{t}: {literal(lo, t)};")
        w(f"\t{t} high_{t}: {literal(hi, t)};")
        w(f"\tlog '{t} ' low_{t} ' ' high_{t} '\\n';")
    w("\twhile u32 i: 1; i <= 3; i++;")
    w("\t\tu8 tens: 10 * i;")
    w("\t\tlog 'counted ' tens '\\n';")
    w("\t;;")
    w("\tlog 'done\\n';")
    if kind == "program": w("\texit 0;")
    w("}")
    want = [f"{t} {expr}: {value}" for t, expr, value in cases]
    want += [f"{t} {rng(t)[0]} {rng(t)[1]}" for t, _, _ in TYPES]
    want += ["counted 10", "counted 20", "counted 30", "done"]
    return "\n".join(out) + "\n", "\n".join(want) + "\n"

here = os.path.dirname(os.path.abspath(__file__))
tests = os.path.join(here, "..", "..", "tests")
def put(name, text): open(os.path.join(tests, name), "w").write(text)
put("number_conversions.phi", program("kernel"))
put("number_conversions_program.phi", program("program"))
put("number_conversions.expected", expected())
put("number_conversions_program.expected", expected())
put("number_conversion_errors.phi", errors_program())
for kind, name in (("kernel", "number_conversion_fits"), ("program", "number_conversion_fits_program")):
    text, want = fits_program(kind)
    put(name + ".phi", text)
    put(name + ".expected", want)
print("wrote tests/number_conversions{,_program}.{phi,expected} and tests/number_conversion_errors.phi")
