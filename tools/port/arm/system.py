# system.py: writes Compiler/phi/assemble/system.phi, the names of ARM's system registers and of what dc, ic, at and tlbi do,
# from every number there can be, as Apple's disassembler writes it and clang takes it back
import subprocess, re, os
R = os.path.abspath(__file__).rsplit('/tools/', 1)[0]; S = R + '/build/port/arm/'; os.makedirs(S, exist_ok=True)
D = '/Library/Developer/CommandLineTools/usr/bin/llvm-objdump'
CC = ['clang', '-arch', 'arm64', '-c', '-ferror-limit=0']

def text(words, name):
    open(S + name + '.s', 'w').write('\n'.join('.long 0x%08x' % w for w in words) + '\n')
    subprocess.run(CC + [S + name + '.s', '-o', S + name + '.o'])
    out = subprocess.run([D, '-d', '--no-show-raw-insn', S + name + '.o'], capture_output=True, text=True).stdout
    for l in out.split('\n'):
        m = re.match(r'\s*([0-9a-f]+):\s+(\S+)\s*(.*)', l)
        if m: yield int(m[1], 16) // 4, m[2], m[3]

def taken(lines):
    open(S + 'try.s', 'w').write('\n'.join(lines) + '\n')
    r = subprocess.run(CC + [S + 'try.s', '-o', S + 'try.o'], capture_output=True, text=True)
    bad = {int(m) for m in re.findall(r'try\.s:(\d+):\d+: error', r.stderr)}
    return [i for i in range(len(lines)) if i + 1 not in bad]

registers = {}
for base, name in ((0xd5300000, 'mrs'), (0xd5100000, 'msr')):
    for i, op, rest in text((base | i << 5 for i in range(1 << 15)), name):
        if op != name: continue
        parts = [x.strip() for x in rest.split(',')]
        n = parts[1] if name == 'mrs' else parts[0]
        if not re.match(r'S\d_', n): registers.setdefault(n, (i | 0x8000, name))
names = sorted(registers)
ok = taken([('mrs x0, %s' if registers[n][1] == 'mrs' else 'msr %s, x0') % n for n in names])
rows1 = ['%s=%X' % (names[i].lower(), registers[names[i]][0]) for i in ok]

operations = {}
for i, op, rest in text((w for i in range(1 << 14) for w in (0xd5080000 | i << 5 | 31, 0xd5080000 | i << 5)), 'operations'):
    if op in ('ic', 'dc', 'at', 'tlbi', 'cfp', 'dvp', 'cpp') and (i % 2 == 1) == (',' in rest):
        operations[op + ' ' + rest.split(',')[0].strip()] = (i // 2, i % 2)
names = sorted(operations)
ok = taken([n + (', x0' if operations[n][1] else '') for n in names])
rows2 = ['%s=%X' % (names[i].lower().replace(' ', '_'), operations[names[i]][0] | operations[names[i]][1] << 15) for i in ok]

def lines(items):
    out, line = [], ''
    for t in items:
        if len(line) + len(t) + 1 > 118: out.append(line); line = ''
        line += (' ' if line else '') + t
    return '\n'.join("\t\t'%s'" % l for l in out + [line])

open(R + '/Compiler/phi/assemble/system.phi', 'w').write('''# The names of ARM's system registers (mrs, msr) and of what dc, ic, at and tlbi do, as Apple's clang knows them. Made from its
# disassembler (tools/port/arm/system.py), a list of name=number: a register's op0, op1, CRn, CRm and op2 as they're in the
# instruction, and an operation's without its op0, with 8000 added when it's given an address.

phi.ArmSystem:Library
{
	str registers:
%s;

	str operations:
%s;
}
''' % (lines(rows1), lines(rows2)))
