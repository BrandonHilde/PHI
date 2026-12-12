# PHI beside C and C#

Measured 2026-12-12 by `phi compare` on the benchmarks in `bench`, on Intel(R) Core(TM) Ultra 9 185H (Fedora Linux 42 (Workstation Edition)).

```
Seconds, the best of 7 runs of each program, from being started to having ended:

              PHI 64-bit  PHI 32-bit     gcc -O2     gcc -O0          C#
startup            0.000       0.000       0.000       0.000       0.014
collatz            0.290       0.864       0.239       0.518       0.299
crc                0.232       0.232       0.231       0.264       0.248
fib                0.300       0.334       0.096       0.527       0.333
interp             0.325       0.728       0.601       1.097       0.649
lists              0.226       0.236       0.206       0.242       0.157
mandelbrot         0.106       0.118       0.094       0.217       0.114
maps               0.119       0.208       0.162       0.275       0.307
matrix             0.051       0.120       0.047       0.355       0.142
pixels             0.036           -       0.094       1.198       0.457
sieve              0.318       0.317       0.299       0.593       0.345
sort               0.264       0.349       0.248       0.401       0.360
strings            0.173       0.379       0.327       0.275       0.336

PHI 64-bit's time over each of the others' (1.50: PHI took half as long again; 0.50: half as long):

              PHI 32-bit     gcc -O2     gcc -O0          C#
collatz             0.34        1.21        0.56        0.97
crc                 1.00        1.00        0.88        0.93
fib                 0.90        3.11        0.57        0.90
interp              0.45        0.54        0.30        0.50
lists               0.96        1.09        0.93        1.44
mandelbrot          0.90        1.12        0.49        0.93
maps                0.57        0.73        0.43        0.39
matrix              0.42        1.09        0.14        0.36
pixels                 -        0.38        0.03        0.08
sieve               1.00        1.06        0.54        0.92
sort                0.76        1.06        0.66        0.73
strings             0.46        0.53        0.63        0.52
together            0.66        0.94        0.40        0.60

(together: the geometric mean of the rows above it)
(startup: under 10 ms in PHI, which is starting and not work, so not in this table)

C: gcc (GCC) 15.2.1 20260123 (Red Hat 15.2.1-7)
C#: .NET 10.0.108, a Release build, started as any program is (its time has the runtime starting and the JIT in it)
```
