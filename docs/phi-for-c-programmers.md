# PHI for C programmers

PHI looks different from C, but most of it maps across directly. This page covers the
differences that catch people out: the ones that compile without complaint and then do the
wrong thing, or that give an error you might not expect. The full rules are in the
[language reference](language.md). What's here that can run is part of
[tests/c_programmers.phi](../tests/c_programmers.phi), which `phi test` runs, so it stays true.

## Syntax

| C | PHI | Notes |
|---|---|---|
| `x = 5;` | `x is 5;` | As a statement, `is` assigns. |
| `if (x == 5)` | `if x is 5` | In a condition, `is` compares. `==` works too. |
| `{ ... }` | `... ;;` | `if`, `while`, `else` and `unsafe` blocks end with `;;`. |
| `int a[] = {1, -2};` | `int a: 1 -2;` | Values are separated by spaces, not commas. |
| `f(a, b);` | `call f: a b;` | A call on its own is a statement. |
| `x = f(a) * 2;` | `x is (f: a) * 2;` | A call used as a value goes in parentheses, with a space after `:`. |
| `g()` as a value | `(g)` | A call with no arguments. |
| `return v;` | `return v;` | The method's normal result is the `[end: v]` at its end. |
| `Node *make(int v)` | `[Make: int v: 0; : ptr<Node>]` | What it returns can go after a second `:`; without it, it's worked out from `[end: v]`, and `[end: 0]` makes it an `int`. |
| `break;`, `continue;` | `break;`, `continue;` | Only in `while` loops. |
| `if (!ok) return 0;` | `if not ok return 0;` | One line, no `;;`, for `return`, `break`, `continue`, `call` and `exit`. |
| `for (int x : list)` (C++) | `while each x in list` | `x` is a copy, or for structs and objects the element itself. |
| `switch (k) { case 'q': case 27: ...; break; default: ... }` | `when k` / `is 'q' 27` ... `;;` / `else` ... `;;` / `;;` | No fall-through and no `break`; works on text too. |
| `enum Tool { PENCIL, BRUSH = 5 };` | `enum.Tool { PENCIL  BRUSH: 5 }` (one a line) | A type of its own: only `Tool.` values go into a `Tool`, and comparing it with another enum is an error. |
| `"\xED"` | `'\xED'` | Strings use single quotes; `\x` takes exactly two hex digits. |
| `"caf\u00E9"`, `"\U0001F600"` | `'caf\u00E9'`, `'\U0001F600'` | The same escapes, and the same bytes: text is UTF-8, a `chr` is one byte, and `'café'` can be typed as it is. A whole character is an `int` (`'é'` is 233); `user.utf8` walks text by them. |
| `&x` | `addr x` | |
| `int (*f)(int, int)` | `method<int int: int> f` | Set with `f is addr Add;`, call with `(f: 1 2)`. |
| C++ `c.add(3)` | `call c.Add: 3;` | Methods written inside a struct; `self` is the pointer to it. |
| C++ `auto p = std::make_unique<Point>(1, 2)` | `new Point p: 1 2;` | An object: PHI frees it when its owner goes away. There's no `delete`. |
| C++ `*a = *b` (deep, for owned members) | `a is b;` | Copies values, including the objects `a` owns. Addresses are never shared. |
| C++ `a = std::move(b)` | `a takes b;` | Hands the object over and leaves `b` empty. |
| `p == NULL` for an object | `p is empty` | |
| `Node *parent;` to an object something else owns | `ref Node parent;` | Set with `parent is root as ref;`, used like the object (`parent.tag`). It knows when the object is freed: `parent exists` is false then, and using it is an error at that line. |
| C++ `std::weak_ptr<Node>` | `ref Node` | The nearest thing in C++: but nothing is counted, and what it refers to is owned by one thing, not shared. |
| `sizeof(T)` | `sizeof T` | Works with types, structs and variables. |
| `char c = 'h';` | `chr c: 'h';` | `chr` prints as a character; `u8` prints as a number. `text++ key as chr;` adds a character to text. |
| `int64_t`, `uint64_t` | `i64`, `u64` | 32-bit kernels and programs. Narrowing to 32 bits needs `as`, as any narrowing does (below). |
| `double`, `float`, `_Float16` | `f64`, `f32`, `f16` | 32-bit kernels and programs. To a whole number only with `as` (toward zero); `sqrt(x)` is `(Float.Sqrt: x)`. |
| `(T)x` | `x as T` | A cast. Binds tighter than math: `(a + b) as u8`. |
| `p[i]`, `s.f` | `p:i`, `p:i.f` | The index after `:` is a number, a name, or `( )`. |
| `p->f` | `p.f` | `.` reaches a field through a pointer to a struct too (one pointer per `.`). |

## Calling C

A PHI program for Windows, macOS or 64-bit Linux calls C libraries, and is called back by
them. Nine come with PHI, each whole from one line
([the vendor folder](../vendor/README.md)): `use vendor.raylib;` and the program calls
`Ray.InitWindow`. Any other is a `use` that names its file and a line for each function
([Outside libraries](language.md#outside-libraries)).

| C | PHI | Notes |
|---|---|---|
| `#include <raylib.h>` and linking with it | `use vendor.raylib;` | The build puts the library's file beside the program. |
| `InitWindow(800, 450, "Hi");` | `call Ray.InitWindow: 800 450 'Hi';` | The library's name, then C's own name for the function. |
| `long`, `unsigned long` | `lng`, `ulng` | 4 bytes on Windows, 8 on macOS and 64-bit Linux, as C's are. |
| `size_t`, `ptrdiff_t`, `intptr_t` | `usz`, `isz` | As wide as an address. |
| `const char *` | text | `'Hi'`, a `str`, or a `ptr<u8>`. |
| `struct Vector2 v = GetMousePosition();` | `Vector2 v: (Ray.GetMousePosition);` | A struct C gives by value goes wherever a value does. |
| `typedef Texture Texture2D;` | `struct.Texture2D is Texture;` | Another name for the same struct. |
| `&x` given to a function | `addr x` | |
| a function pointer for a callback | `addr foreign Name` | `Name` is a PHI method; C calls it on any thread. |
| `(void *)-1` | `-1` where an address goes | All 64 bits of it. |
| `printf("%d", n)` | `C.printf_int: '%d' n` | A function that takes any number of values is declared once for each set it's given. |

## Traps

**Spacing around `-` matters in lists.** Declarations, call arguments, `log` and `out` take
space-separated values. `-` with a space before and none after starts a new value. With
spaces on both sides, or none, it subtracts:

```phi
int steps: 1 -1 2 -2;     # four values
call Move: x -1;          # two arguments: x and -1
call Move: x - 1;         # one argument: x minus 1
```

**A call used as a value needs parentheses and a space after the `:`.** `(Length: text)`
is a call, but `(list:i)` is an element of `list`:

```phi
if (EndsWith: name '.BMP')
    ...
;;
```

**Class variables are globals; method variables are locals.** A method's parameters and
variables are on the stack, as in C, and start at zero on every call. Variables declared in
a class have fixed addresses and are shared by everything, including interrupt handlers.
Two differences from C:
- A variable declared in a block is visible until the method ends, not only until the block
  does, as long as it's the only one of that name. Declaring `int got` in both branches of an
  `if` is fine, and each is its own, but then using `got` after the `if` is an error. Declaring
  it again while the first is still in sight is an error too ("already declared").
- A method's variables can take at most 4096 bytes of stack. Put large buffers in the class.

**Operator precedence differs from C.** The bitwise operators bind tighter than
comparisons, so `flags & 4 is 4` means `(flags & 4) is 4`, which is the opposite of C.
Only one comparison is allowed per expression: write `(a < b) is false`. A binary operator
goes on the same line as its left side, except inside parentheses: a line can always break
after an operator, and inside `( )` before one too.

**Math is signed or unsigned by type, and mixing them doesn't change a number.** Arithmetic is
done in 32 bits. Two `u32`s, or a pointer's, are unsigned. Where C makes `-5 + 3u` 4294967294 and
`-5 < 3u` false, PHI follows C#: an `int` (or `i8`, `i16`) and a `u32` are unsigned only when the `int` can't be
negative (a number written in place, a length, a counter counting up from 0), and otherwise
worked out as an `i64` (-2, and true). `&`, `|` and `^` work on bits, unsigned. An `i64` and a
`u64` that can't be seen to fit each other are refused, as C# refuses them, and so is a sum of
numbers written in place whose type can't hold it (`0 - 2147483649`). Overflow itself still
wraps, as in C and C# (`u - 5` for a `u32` of 3 is 4294967294).

**Nothing narrows a number quietly.** C keeps the low bits of `unsigned char b = total;`
without a word; PHI, as C#, refuses to build `u8 b: total;` when `total` is an `int` that may
not fit, and says the two ways out: keep the `int`, or write `total as u8` for the low bits.
What the compiler can see fits needs no `as`: `total & 0xFF`, a `u32`'s `>> 24`, a number
written in place that the type holds. Sums of `u8`s are `int`s, as in C, so bytes put together
say `as u8` where they go back into a byte. A change of sign alone (`-1` into a `u32`, a `u32` of
2 billion or more into an `int`) is checked when it runs rather than refused, except in `unsafe`.

**A `str` grows up to its most, and longer text is an error, not an overflow.** The most comes
from the declaration: `str s: [40];` holds 40 bytes of text, and a `str` with no size given, like
`str s: 'abc';`, grows while there's memory. `.max` says what it is. Text that doesn't fit is
`ErrorKind.TEXT`, which can be caught, and `call Cut.Into: s long;` (from `user.cut`) keeps what
fits, as `strncpy` is meant to.

**A method's `str` result lasts only for the statement that called it.** It's copied into
a temporary in the caller, so `ptr<u8> name: (Name);` would point at memory reused by the
next call, and the compiler refuses it. Store the result in a `str`
(`s is (Name);` copies the text, as `s is p;` does for a `ptr<u8>`), or have the method
end in a `ptr<u8>`, such as `ptr<u8> text: 'literal';` and `[end: text]`.

**A `str` array is an array of pointers.** Each element points to its own buffer, so the
strings aren't laid out one after another in memory. For a 2D grid of bytes, use a `u8`
array and index it as `rows:(row * width + column)`.

**Arrays work where pointers are expected.** `call Fill: buffer;` and
`ptr<u8> p: windows:0.title;` both pass the array's address, as `addr` would. Any number
also converts to any pointer type without a cast. One kind of pointer becoming another
(`ptr<A>` where `ptr<B>` goes) gives a warning; write `p as ptr<B>`, PHI's cast, when it's
meant.

**Array indexes are checked.** An index outside the array stops the program with
`PHI: index out of range on line N in FILE.phi`, and a constant index is checked at build time. Code
inside an `unsafe` block skips the checks, and a pointer is never checked. To have them checked,
pass `(p as u8[n])` to a method that takes `u8 bytes[]`.

**Some common names are keywords.** These can't be variable names: `end`, `at`, `is`, `in`,
`out`, `addr`, `as`, `sizeof`, `method`, `new`, `free`, `takes`, `empty`, `has`, `break`, `continue`, `return`,
`below`, `above`, `atmost`, `atleast` and `volatile`. The compiler says so and suggests other names
(`'end' is a keyword and can't be a variable name; try 'stop' or 'last'`). The full list is
in [Reserved words](language.md#reserved-words).

**A method's variables are on the stack, as in C, and start at zero.** A program's method
can have up to 1 MB of them (32 KB on PHI OS), and a kernel's 4,096 bytes; a class's
variables are in the program's file. A buffer whose size is only known as it runs comes
from `new`.

**`is` between objects copies; it never makes two names for one object.** After `b is a;`,
changing `b.x` leaves `a.x` alone, and copying a list copies every node. To move an object
without copying, use `takes`. To refer to an object without owning it: pass it to a
method (a struct parameter borrows it for the call), or keep a `ref` to it
(`ref Node parent;`, `parent is root as ref;`), which knows when the object has gone. A
`ptr<T>` taken with `addr` does the same job with nothing checked, as in C: it's only good
while the owner is alive, and it's what's left for memory that isn't an object's.
