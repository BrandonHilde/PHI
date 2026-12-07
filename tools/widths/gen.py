#!/usr/bin/env python3
"""Writes tests/number_widths.phi and tests/number_widths_program.phi: every whole-number type
(i8 to u64) against itself through every operator, each type made every other with `as`, and
each through a parameter, a result, a struct's field, an array and a method value, over the
values at each type's edges. The numbers are in variables, so the work is done as the program
runs; one section does the same with numbers written in place, which the compiler works out.

What it must print isn't worked out here: it's what PHI prints, which has to be the same on
every system and from both of its code generators (python3 tools/widths/gen.py, then
phi test tests -f number_widths on each; the .expected files are a run's output, kept once the
runs agree). A line that differs between two systems is a bug in one of them.
"""
import os

TYPES = [("i8", 8, True), ("u8", 8, False), ("i16", 16, True), ("u16", 16, False),
         ("int", 32, True), ("u32", 32, False), ("i64", 64, True), ("u64", 64, False)]

def values(bits, signed):
    top = (1 << (bits - 1)) - 1 if signed else (1 << bits) - 1
    low = -(1 << (bits - 1)) if signed else 0
    mid = 0x5A5A5A5A5A5A5A5A & ((1 << (bits - 1)) - 1)
    found = [0, 1, 2, 7, mid, top - 1, top]
    if signed: found += [-1, -2, low + 1, low]
    else: found += [top // 2 + 1, top // 2]
    return found

def literal(v, bits, signed):
    """A number as PHI reads it where a value goes: a negative one is (0 - n), and the least of all is one more below."""
    if v >= 0: return f"0x{v:X}" if v > 0x7FFFFFFF else str(v)
    if v == -(1 << (bits - 1)): return f"(0 - {-(v + 1)} - 1)"
    return f"(0 - {-v})"

def gives(name, bits, signed):
    """What a method that works on this type gives back: a whole number of under 32 bits comes back as an int or a u32."""
    return name if bits >= 32 else "int" if signed else "u32"

def fit(expr, name, bits):
    """A value going into an 8- or 16-bit r_: arithmetic on those is an int's, kept to the type's width
    on purpose here (the low bits are what's being tested), which PHI asks to be said with `as`."""
    return expr if bits >= 32 else f"({expr}) as {name}"

def program(kind):
    out = []
    w = out.append
    w("# Made by tools/widths/gen.py: every whole-number type through every operator, `as`, parameters,")
    w("# results, fields, arrays and method values, at each type's edges. What it prints has to be the")
    w("# same on every system and from both code generators (see the script).")
    w("struct.Mixed")
    w("{")
    for name, bits, signed in TYPES: w(f"\t{name} f_{name};")
    w("\tu8 pad;")
    for name, bits, signed in reversed(TYPES): w(f"\t{name} g_{name};")
    w("}")
    w("")
    w(f"phi.{'NumberWidths:Program' if kind == 'program' else 'Test:Kernel'}")
    w("{")
    w("\tMixed mixed;")
    w("\tint counts: 0 1 3 7;")
    for name, bits, signed in TYPES:
        vals = values(bits, signed)
        w(f"\t{name} v_{name}: {' '.join(literal(v, bits, signed) for v in vals)};")
        w(f"\t{name} a_{name}: 0;")
        w(f"\t{name} b_{name}: 0;")
        w(f"\t{name} r_{name}: 0;")
        w(f"\t{name} kept_{name}[4];")
        w(f"\tmethod<{name} {name}: {gives(name, bits, signed)}> mv_{name}: addr Pass_{name};")
    w("")

    # ---- each type against itself
    for name, bits, signed in TYPES:
        n = len(values(bits, signed))
        w(f"\tlog '== {name}\\n';")
        w(f"\twhile int i_{name}: 0; i_{name} < {n}; i_{name}++;")
        w(f"\t\ta_{name} is v_{name}:i_{name};")
        w(f"\t\twhile int j_{name}: 0; j_{name} < {n}; j_{name}++;")
        w(f"\t\t\tb_{name} is v_{name}:j_{name};")
        w(f"\t\t\tlog '{name} ' i_{name} ' ' j_{name} ':';")
        for op in ["+", "-", "*", "&", "|", "^"]:
            w(f"\t\t\tr_{name} is " + fit(f"a_{name} {op} b_{name}", name, bits) + ";")
            w(f"\t\t\tlog ' ' r_{name};")
        # (dividing by 0 stops a program, and the least number over -1 has no answer)
        guard = f"b_{name} is not 0" + (f" and not (a_{name} is v_{name}:{n - 1} and b_{name} is v_{name}:7)" if signed else "")
        w(f"\t\t\tif {guard}")
        w(f"\t\t\t\tr_{name} is " + fit(f"a_{name} / b_{name}", name, bits) + ";")
        w(f"\t\t\t\tlog ' ' r_{name};")
        w(f"\t\t\t\tr_{name} is " + fit(f"a_{name} % b_{name}", name, bits) + ";")
        w(f"\t\t\t\tlog ' ' r_{name};")
        w("\t\t\t;;")
        for op in ["<", "<=", ">", ">=", "is", "is not"]:
            w(f"\t\t\tlog ' ' (a_{name} {op} b_{name});")
        w("\t\t\tlog '\\n';")
        w("\t\t;;")
        # shifts by a count that's a variable, and the count's last for this width
        w(f"\t\twhile int s_{name}: 0; s_{name} < 4; s_{name}++;")
        w(f"\t\t\tint c_{name}: counts:s_{name};")
        w(f"\t\t\tr_{name} is " + fit(f"a_{name} << c_{name}", name, bits) + ";")
        w(f"\t\t\tlog ' <<' c_{name} ' ' r_{name};")
        w(f"\t\t\tr_{name} is " + fit(f"a_{name} >> c_{name}", name, bits) + ";")
        w(f"\t\t\tlog ' >>' c_{name} ' ' r_{name};")
        w("\t\t;;")
        if bits >= 32:
            w(f"\t\tint last_{name}: {bits - 1};")
            w(f"\t\tr_{name} is " + fit(f"a_{name} << last_{name}", name, bits) + ";")
            w(f"\t\tlog ' <<last ' r_{name};")
            w(f"\t\tr_{name} is " + fit(f"a_{name} >> last_{name}", name, bits) + ";")
            w(f"\t\tlog ' >>last ' r_{name};")
        w(f"\t\tr_{name} is " + fit(f"~a_{name}", name, bits) + ";")
        w(f"\t\tlog ' ~' r_{name};")
        w(f"\t\tr_{name} is " + fit(f"0 - a_{name}", name, bits) + ";")
        w(f"\t\tlog ' neg ' r_{name} '\\n';")
        # as every other type
        w(f"\t\tlog '{name} ' i_{name} ' as';")
        for other, obits, osigned in TYPES:
            if other == name: continue
            w(f"\t\tr_{other} is a_{name} as {other};")
            w(f"\t\tlog ' ' r_{other};")
        w(f"\t\tf64 wide_{name}: a_{name} as f64;")
        w(f"\t\tlog ' ' wide_{name} '\\n';")
        # through a method (a parameter and a result), a method value, a struct's fields, an array
        w(f"\t\tr_{name} is " + fit(f"(Pass_{name}: a_{name} v_{name}:1)", name, bits) + ";")
        w(f"\t\tlog '{name} ' i_{name} ' through ' r_{name};")
        w(f"\t\tr_{name} is " + fit(f"(mv_{name}: a_{name} v_{name}:2)", name, bits) + ";")
        w(f"\t\tlog ' ' r_{name};")
        w(f"\t\tmixed.f_{name} is a_{name};")
        w(f"\t\tmixed.g_{name} is a_{name};")
        w(f"\t\tmixed.pad is 0xA5;")
        w(f"\t\tlog ' ' mixed.f_{name} ' ' mixed.g_{name} ' ' mixed.pad;")
        w(f"\t\tkept_{name}:(i_{name} & 3) is a_{name};")
        w(f"\t\tlog ' ' kept_{name}:(i_{name} & 3) '\\n';")
        w("\t;;")
        w("")

    # ---- numbers written in place: what the compiler works out when it builds
    w("\tlog '== written\\n';")
    for name, bits, signed in TYPES:
        vals = values(bits, signed)
        picks = [(vals[5], vals[1]), (vals[6], vals[2]), (vals[4], vals[3])]
        if signed: picks += [(vals[10], vals[1]), (vals[7], vals[4])]
        for a, b in picks:
            la, lb = literal(a, bits, signed), literal(b, bits, signed)
            w(f"\ta_{name} is {la};")
            w(f"\tb_{name} is {lb};")
            w(f"\tlog '{name}';")
            for op in ["+", "-", "*", "&", "|", "^", "/", "%"]:
                w(f"\tr_{name} is " + fit(f"({la} as {name}) {op} ({lb} as {name})", name, bits) + ";")
                w(f"\tlog ' ' r_{name};")
                w(f"\tr_{name} is " + fit(f"a_{name} {op} b_{name}", name, bits) + ";")
                w(f"\tlog ' ' r_{name};")
            w("\tlog '\\n';")
    w("")
    if kind == "program": w("\texit 0;")
    w("")
    for name, bits, signed in TYPES:
        w(f"\t[Pass_{name}: {name} first: 0; {name} second: 0; : {gives(name, bits, signed)}]")
        w(f"\t\t{name} sum: " + fit("first + second", name, bits) + ";")
        w(f"\t[end: sum]")
        w("")
    out[-1] = "}"
    return "\n".join(out) + "\n"

here = os.path.dirname(os.path.abspath(__file__))
tests = os.path.join(here, "..", "..", "tests")
open(os.path.join(tests, "number_widths.phi"), "w").write(program("kernel"))
open(os.path.join(tests, "number_widths_program.phi"), "w").write(program("program"))
print("wrote tests/number_widths.phi and tests/number_widths_program.phi")
