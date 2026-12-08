#!/usr/bin/env python3
"""Times each part of relay for each build named (folders under build/ holding a `relay`),
running them in turn (one of each build, round after round) and keeping each one's best: two
runs one after the other drift on a Mac, so alternating is fairer. The best of 15 unless
--runs says. Prints milliseconds, a part to a line, then each build's over the first's.

    python3 time.py asm c phi
"""
import os, subprocess, sys, time

here = os.path.dirname(os.path.abspath(__file__))
args = sys.argv[1:]
runs = 15
if args[:1] == ["--runs"]:
    runs, args = int(args[1]), args[2:]
names = ["pack", "unpack", "sessions", "world", "text"]
best = {(b, p): float("inf") for b in args for p in range(1, 6)}
for p in range(1, 6):
    for _ in range(runs):
        for b in args:
            start = time.perf_counter()
            subprocess.run([os.path.join(here, "build", b, "relay"), str(p)], stdout=subprocess.DEVNULL, check=True)
            best[b, p] = min(best[b, p], time.perf_counter() - start)
print(f"{'ms':<12}" + "".join(f"{b:>10}" for b in args))
for p in range(1, 6):
    print(f"{p} {names[p - 1]:<10}" + "".join(f"{best[b, p] * 1000:10.1f}" for b in args))
total = {b: sum(best[b, p] for p in range(1, 6)) for b in args}
print(f"{'together':<12}" + "".join(f"{total[b] * 1000:10.1f}" for b in args))
print()
print(f"{'over ' + args[0]:<12}" + "".join(f"{b:>10}" for b in args[1:]))
for p in range(1, 6):
    print(f"{p} {names[p - 1]:<10}" + "".join(f"{best[b, p] / best[args[0], p]:10.2f}" for b in args[1:]))
print(f"{'together':<12}" + "".join(f"{total[b] / total[args[0]]:10.2f}" for b in args[1:]))
