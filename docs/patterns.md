# Common patterns

PHI has no classes in the object-oriented sense. This page shows how the things they
usually do are written in PHI: tables of handlers, callbacks, building text, returning
text from a method, and sets of states. The full rules are in
the [language reference](language.md).

Every example here is part of [tests/patterns.phi](../tests/patterns.phi), which `phi test`
runs, so they work as written.

## A table of handlers

A struct can hold methods (`method<...>` fields). Fill in one struct per thing, each with
its own methods, and code that knows nothing about them can call them. This is how a
window manager can run apps it has never heard of; it does the job of a virtual method
table in C++.

```phi
struct.App
{
    u8 title[16];
    method<int: int> key;               # handles a key; 1 if it used it
    method<: int> closing;              # 1 if the app may close now (none: always)
}

const int NOTES: 0;
const int CLOCK: 1;
App apps[2];

call Text.Copy: apps:NOTES.title 'Notes' 16;
apps:NOTES.key is addr NotesKey;
apps:NOTES.closing is addr NotesClosing;
call Text.Copy: apps:CLOCK.title 'Clock' 16;
apps:CLOCK.key is addr ClockKey;        # no closing handler

while int i: 0; i < apps.len; i++;
    if (apps:i.key: 'q') is 1
        debug 'used q, ';
    ;;
    if apps:i.closing is 0              # none set
        debug 'closes\n';
    ;;
    elif (apps:i.closing) is 1          # called: it takes no arguments
        debug 'closes\n';
    ;;
;;
```

- `(apps:i.key: 'q')` calls the method in the field and gives its result.
- `(apps:i.closing)` calls one that takes no arguments, like `(Name)` for an ordinary method.
  Without the parentheses, `apps:i.closing` is the method itself: `is 0` checks that one is
  set. Calling an empty one stops the program.
- A handler can't take parameters with defaults; it gets exactly the arguments its type
  says. For a method of a struct, pass the struct: `method<ptr<Shape>: int> area;` called
  as `(shapes:i.area: addr shapes:i)`.

## A table that fills up

For records that come and go (accounts, open windows, entries read from a file), use an
`atmost` array instead of an array plus a count kept by hand. `.len` is always right, and
reading a slot nothing was put in is an index error instead of stale data:

```phi
struct.Account
{
    u8 name[12];
    int score;
}

Account list[atmost 8];

[Add: ptr<u8> name: 0;]
    if list.len is list.max return false;
    list++;                                     # an Account of zeros at the end
    call Text.Copy: list:(list.len - 1).name name sizeof list:0.name;
[end: true]
```

## Callbacks

Pass `addr Method` to a method that takes a `method<...>`, and it can call you back:

```phi
call Ask: 'name?' addr Greet;

[Ask: ptr<u8> question: 0; method<ptr<u8>> done: 0;]
    debug question ' ';
    call done: 'Ada';
[end]

[Greet: ptr<u8> name: 0;]
    debug 'hello ' name '\n';
[end]
```

To call back later, when an answer arrives, keep the method in a variable and clear it
once it's used:

```phi
method<ptr<u8>> on_answer: addr Greet;

[Answer: ptr<u8> name: 0;]
    if on_answer is 0 return;
    call on_answer: name;
    on_answer is 0;                     # answered once
[end]
```

## Building text

A `str` takes several values, written in one after another, the way `log` writes them.
`++` adds to the end:

```phi
str status: [40];
status is 'Ln ' line + 1 ', Col ' column + 1;
status++ ' (saved)';                    # Ln 5, Col 12 (saved)
status++ key as chr;                    # a typed key, as its character
```

For text in a `u8` array, or reached through a `ptr<u8>`, `user.text` has the same
operations. Each takes the size of the buffer in bytes, so nothing is written past the
end. That's `sizeof` of the buffer, for a `u8` array and a `str` alike:

```phi
use user.text;

u8 label[24];
call Text.Copy: label 'Size: ' sizeof label;
call Text.AppendSize: label 12800 sizeof label;   # Size: 13 KB
debug addr label '\n';                  # addr: print the text, not the array

str info: [24];
info is '';
call Text.AppendSize: info 12800 sizeof info;     # not info.len: that's 0 here
```

Text longer than a `str` is an error. Make it big enough for the longest text it will hold (a
path, a line of a file), or, where losing the rest is fine, say so with `Cut.Into` (from
`user.cut`).

## A callback with data of its own

A method value is only a method, so it can't remember which object it's for. An
[interface](language.md#interfaces) can: the object is the data, and only something that has the
method can be passed. As in [tests/callback_data_program.phi](../tests/callback_data_program.phi):

```phi
interface.Doer
{
    [Do: int times;]
}

struct.Adder has Doer
{
    int total;
    int step;

    [Do: int times;]
        total is total + step * times;
    [end]
}

new Adder fives: 0 5;
new Adder tens: 0 10;
call Twice: fives;              # each keeps its own total
call Twice: tens;

[Twice: Doer d;]
    call d.Do: 1;
    call d.Do: 1;
[end]
```

For a thread, `Threads.StartWith: addr Fill addr job` hands it a pointer to its data.

## A kernel watching its stack

PHI doesn't check a kernel's stack, since how much to check, and where, is the kernel's to
decide. It has what that takes, as in [tests/kernel32_stack_check.phi](../tests/kernel32_stack_check.phi):

```phi
asm.StackPointer
{
    mov eax, esp
    ret
}

[CheckStack]                    # called where the calls can go deep
    u32 sp: 0;
    call sp is StackPointer;
    if sp < STACK_END + ROOM    # 0x90000, or wherever this kernel put its stack
        throw 'the stack is nearly out';
    ;;
[end]
```

## A heap of your own

`new`, `free`, objects and text that grows all go through a class `Heap` with `Alloc` and `Free`,
and `use` looks beside the program first. So a program with its own `memory/program_heap.phi`
beside it runs on that, with no other change. That's how a project chooses what checks it wants on
its pointers: [samples/own_heap](../samples/own_heap/memory/program_heap.phi) is one for finding
bugs, where running off the end of a block, or using it after `free`, stops at that line as
an error that can be caught.

That heap is also how to look for such bugs in code that already has tests, on Linux, macOS or
Windows: put its folder beside them for a run, and a test that passed and now stops (or
gives another answer, where the code catches its own errors) has one.

```
cp -r samples/own_heap/memory tests/memory
phi test --target linux64
rm -r tests/memory
```

The standard heap leaves a freed block's memory readable, so reading it after `free` often
goes unnoticed for a long time. Run this way, PHI's own tests and the Code Library's found
one such read in each: a method that freed an array of objects' storage before the objects,
and a stylesheet's `@import ... supports(...)` that read the tokens of an earlier condition.

## A tree whose nodes know their parent

An object has one owner, so a node can't hold its parent as an object: the parent owns the
node, not the other way round. What it holds is a `ref`, which refers to an object something
else owns and knows when that object has gone ([References](language.md#references-ref)).

The shape that works for a tree, a document, a scene: one thing owns every node, in a chain,
and all the links between nodes are refs. Nodes can then be moved about the tree freely,
since no link owns anything, and they all go when their owner does.

```phi
struct.Node
{
    int tag;
    new Node made_before;       # the document's chain: each node owns the one made before it
    ref Node parent;
    ref Node first;             # its first child
    ref Node after;             # the next of its parent's children
}

struct.Document
{
    new Node newest;            # owns every node
    int count;

    # a new node, which the document owns; found is set to refer to it
    [Make: int tag; ref Node found;]
        new Node made;
        made.tag is tag;
        made.made_before takes newest;      # the chain so far goes under the new node
        newest takes made;                  # and the document owns the new node
        count++;
        found is newest as ref;
    [end]
}

new Document page;
ref Node root;
ref Node a;
call page.Make: 1 root;
call page.Make: 2 a;
call Tree.Append: root a;

log a.parent.tag;               # 1
ref Node walk: root.first;      # the children of the root, one after another
while walk exists
    log ' ' walk.tag;
    walk is walk.after;
;;

page is empty;                  # every node is freed with it
log (root exists);              # 0: the refs know
```

`Append` takes refs, since it keeps them:

```phi
[Append: ref Node parent; ref Node child;]
    child.parent is parent;
    if not parent.first exists
        parent.first is child;
        return;
    ;;
    ref Node last: parent.first;
    while last.after exists
        last is last.after;
    ;;
    last.after is child;
[end]
```

Nothing here is freed by hand, and a ref kept past its node's life is found out where
it's used, not somewhere else later. `tests/patterns_refs.phi` is this, run.

## Returning text from a method

A method whose `[end: ...]` is a `ptr<u8>` gives back text. That can be a place inside
text it was given, or a string literal:

```phi
[AfterSlash: ptr<u8> text: 0;]
    int pos: (Text.Length: text);
    while pos > 0 and text:(pos - 1) is not '/'
        pos--;
    ;;
[end: text + pos]                       # (AfterSlash: 'docs/notes.txt') is notes.txt
```

Don't return a pointer to the method's own `str` or `u8` array: those are gone once it
returns. To build new text, return a `str`: in a 32-bit kernel or program it can be as long as a
`str` can grow. A `str` result lasts until the end of the statement that called the
method, so the caller stores it in a `str` of its own; keeping it in a `ptr<u8>` is an
error.

## A set of states

Use an enum, one name per state, and `when` to act on it:

```phi
enum.Game
{
    READY
    PLAYING
    OVER
}

Game state: Game.READY;

[StateName: Game s: Game.READY;]
    ptr<u8> name: 'ready';
    when s
        is Game.PLAYING
            name is 'playing';
        ;;
        is Game.OVER
            name is 'game over';
        ;;
        is Game.READY
        ;;
    ;;
[end: name]
```

Only `Game.` values go into a `Game`, so a state of one set can't be given where another
set goes. A `when` on it that leaves a state out (with no `else`) gets a warning, so a
state added later shows every place that has to handle it.

For a table indexed by name, like `apps:NOTES.key`, a constant in capitals is simpler:
`const int NOTES: 0;`. An enum works as an index too.

## One-line guards

Code that checks a lot (key handling, validation) reads better with its early exits on
one line each:

```phi
[NotesKey: int key: 0;]
    if key is 'q' return 1;
[end: 0]
```

`return`, `break`, `continue`, `call` and `exit` can follow a condition on the same line,
with no `;;`. Anything longer, or with an `else`, is a block.
