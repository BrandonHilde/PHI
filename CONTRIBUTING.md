# Contributing to PHI

Thanks for helping! PHI is a language for writing operating systems, and there's plenty to
do at every level: the compiler, the standard library, drivers, the userland, and the docs.

## Set up

Follow [docs/getting-started.md](docs/getting-started.md) to install QEMU and build the compiler,
which is written in PHI (`Compiler/phi/`). The one in C# that it was made from is still in the
repository, and a change to the compiler goes in both, so that each is a check on the other: for
that, install the .NET 10 SDK and NASM as well. Then check everything passes before you change
anything:

```
phi test
phi test docs/examples
dotnet build PHI.sln
dotnet test PHI.sln
```

`phi test` checks the language and the compiler. After a change to the standard library's network,
cryptography, sound, windows or drawing, run `phi test tests/stdlib` too.

The QEMU tests take a few minutes; `phi test -f NAME` runs only the tests whose name
contains `NAME`, and `phi test --target linux` (or `windows`, or `macos` on a Mac) only the
tests that run as that system's programs, without QEMU. On a Mac, Linux programs are x86 and
run in a Linux machine: see [getting started](docs/getting-started.md) for `PHI_LINUX_RUN`.

The tests of the vendor folder's C libraries need the libraries themselves, which aren't in
the repository: `python3 vendor/fetch.py` once, then `phi test tests/vendor --target macos`
(or `linux64`, `windows64`, `windows`). [vendor/MAINTAINING.md](vendor/MAINTAINING.md) says how
a library is added or moved to a new version.

## Find your way around

The table names the C# compiler's files. The PHI compiler has the same parts under the same names
(`Compiler/phi/syntax/parser.phi` for `Syntax/Parser.cs`), and
[the architecture](docs/architecture.md#the-compiler-in-phi) says where each is.

[docs/architecture.md](docs/architecture.md) explains how the compiler, library and build fit
together, and [docs/codebase-map.html](docs/codebase-map.html) draws it: open it in a browser,
click a box for its files, or pick a symptom to see where to look first. Some common changes:

| To... | Change |
|---|---|
| add a statement or operator | `Syntax/Parser.cs` (and `Ast.cs`), `Semantics/Binder.cs`, `CodeGen/X86Generator.cs`, and `CodeGen/Ir/IrBuilder.cs` for the intermediate form, which is all a macOS program is built from |
| change the code a macOS program gets | `CodeGen/A64/` (the ARM back end) and `lib/arm64_macos/` (its runtime, assembly for clang) |
| add a built-in function | an entry in `Semantics/Builtins.cs`, and a routine with that label in the right `lib/<target>/` file |
| add a driver or library | a `.phi` file in `lib/phi/`, used with `use folder.name;` |
| add a system call | `lib/phi/proc/process.phi` (kernel side, numbers 16+) and `lib/x86_32_user/system.asm` (program side) |
| add a shell command | a `.phi` file in `samples/os.rootfs/` (see [tutorial 8](docs/tutorial/08-shell-command.md)) |
| add to what an editor can do | `Compiler/Phi.Cli/LanguageServer.cs`, `Compiler/Phi.Compiler/Language/ProgramIndex.cs` (VS Code's side is in [PHI-VSCODE](https://github.com/BrandonHilde/PHI-VSCODE)) |

## Before you open a pull request

- **Add a test.** For language and library changes, a QEMU test in `tests/`: write the
  program, run `phi test -f NAME`, check `NAME.actual`, and rename it to `NAME.expected`. If it
  works in both 16-bit and 32-bit mode, make its classes `:Library` so it runs in both. For
  compiler errors, a `NAME.errors` test or a unit test.
- **Run everything** (the four commands above) and make sure it all passes. After a change to
  code generation, run `phi fuzz code`, `numbers` and `objects` too, with a `--count` of a
  few hundred: each run writes new programs, and they find what the fixed tests don't. After
  a change to code that reads what others send (DNS, certificates, TLS, HTTP), run `phi fuzz
  parsers`.
- **Test what the program does, not the code it's made of.** A test runs a program and reads
  what it prints, or reads the error it gets. None looks for instructions in the generated
  code, which changes whenever the optimiser gets better.
- **Update the docs** if you changed what PHI accepts or does: [docs/language.md](docs/language.md)
  for the language, the tutorial if an example changes, and [Plan.md](Plan.md) if you finished
  part of the roadmap.

## Style

- **PHI code** uses tabs, `lowerCamelCase` for variables, `PascalCase` for methods and classes,
  and `UPPER_CASE` for constants. In library files, class-level variables use `snake_case` with
  a prefix (`vga_row`, `frame_count`), so they don't clash with names in the programs that use
  them. Comments explain why, not what.
- **C#** follows the code around it: small methods, comments on anything non-obvious.
- **Assembly** files start with the `; provides:` header, then a comment saying what the file is
  for and how to call each routine (arguments, results, registers it changes).
- **Error messages** say what's wrong and, when possible, how to fix it:
  `str can't be used here; use a u8 array (u8 name[16]) or ptr<u8>`.

## What to work on

[Plan.md](Plan.md) lists what's next. [SelfHostPlan.md](SelfHostPlan.md) is how PHI 1.5's compiler
came to be written in PHI, with what comes after it. Until 1.5 is out, nothing is added to the
language or its library: only fixes.

One goal is still **on hold**: C compatibility (linking C object files, and calling C functions
everywhere; a Windows program calls a DLL's functions and a macOS program any library's today).

## Good first contributions

- New shell commands (`rm`, `write`, `sleep`, `top`)
- More tutorial exercises, with their solutions as tested examples
- Running PHI on Windows, and fixing what breaks (it's developed on Linux and a Mac)
- What a macOS program can't do yet: build a program with `--target macos`, and an error
  ending "which macOS programs can't do yet" names the gap
- The items under "Where things stand" in [Plan.md](Plan.md), for something bigger

## License

PHI is licensed under the [Apache License 2.0](LICENSE), and contributions are accepted under the
same license.
