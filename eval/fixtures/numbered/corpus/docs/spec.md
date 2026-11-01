# Language specification

This specification describes the language as it stands. Where an earlier draft said otherwise, the rulings below
replace it.

## 1 Overview

Programs are made of modules. A module is one source file; its name is the file's name without the extension. A
module states the modules it uses in its manifest, and nothing outside the manifest is visible to it.

## 2 Rulings

Each ruling below is final unless a later one replaces it, and a number is never given to a second ruling.

1. Source files are UTF-8. Decided: a file that opens with a byte order mark is read as if it had none, and a file in
   any other encoding is refused with the offset of the first byte that is not UTF-8.
2. Line endings. Decided: a carriage return before a line feed is dropped, so a file saved on Windows compiles to the
   same bytecode as its copy saved anywhere else; a carriage return alone is an error.
3. Indentation is spaces only. Decided: a tab anywhere in the indentation of a line is refused, with the column it
   stands in, because a tab's width depends on the editor and blocks are read from indentation.
4. Identifiers. Decided: an identifier starts with a letter or an underscore and goes on with letters, digits and
   underscores; letters are any Unicode letters, compared after normalization to NFC.
5. Keywords are reserved everywhere. Decided: no keyword may name a module, a function, a field or a local, not even
   behind a module prefix, so a reader never has to work out which meaning a word has.
6. Integer literals. Decided: a literal may group its digits with underscores, may not start with a zero unless it is
   zero, and is refused when it does not fit the type it is given.
7. Integer arithmetic is checked. Decided: an addition, subtraction or multiplication that overflows stops the program
   with an overflow error that names the operation; wrapping arithmetic is spelled with the wrapping functions.
8. Division by zero. Decided: an integer division or remainder by zero stops the program with its own error; a
   floating point division by zero gives an infinity, as the hardware does.
9. Floating point comparisons. Decided: two floats compare by the IEEE rules, so NaN equals nothing; a map refuses a
   float key, since a key that equals nothing could never be found again.
10. Strings are immutable. Decided: a string is a sequence of Unicode scalar values that never changes once made;
    building one piece by piece goes through a builder, which hands over its text once.
11. String indexing. Decided: a string is indexed by scalar value, never by byte, and indexing past its end stops the
    program; slicing takes a start and an end and copies nothing.
12. Equality is structural. Decided: two records are equal when their fields are, field by field, and two functions
    are never equal; comparing a function with anything is refused at compile time.
13. Null does not exist. Decided: a value that may be missing has an option type, and every use of it must handle the
    missing case, so no call can fail on a missing value it was never told about.
14. Errors are values. Decided: a function that can fail returns a result, the caller must look at it, and an
    unhandled result is a compile error rather than a warning.
15. Panics stop the program. Decided: a panic is reserved for a broken invariant, unwinds no frames and runs no
    handlers; the runtime prints the message and the call chain, then exits with code 101.
16. Shadowing a local. Decided: a local may not take the name of another local in an enclosing block of the same
    function, because the second binding is almost always a mistake when it compiles at all.
17. Unused locals. Decided: a local that is never read is an error unless its name starts with an underscore, which
    says the value is dropped on purpose.
18. Evaluation order. Decided: the arguments of a call are evaluated from left to right, and so are the operands of
    every operator, so a program never depends on what one compiler happened to choose.
19. Closures capture by value. Decided: a closure copies each local it uses when it is made; a closure that must see
    later changes is given a cell, which says so in its type.
20. Recursion depth. Decided: the runtime gives each task a stack of one megabyte, and a call past it stops the task
    with a stack overflow error that names the function; the limit is set per task, never globally.
21. Tasks share nothing. Decided: two tasks talk only through channels, and a value sent on a channel is moved, so
    no memory is ever reachable from two tasks at once.
22. Channel capacity. Decided: a channel is made with a capacity, a send to a full channel waits, and a channel of
    capacity zero hands each value over only when the receiver takes it.
23. Timeouts. Decided: every wait on a channel or a timer takes a deadline from one clock, the runtime's, so a test
    can move time forward without sleeping.
24. Module manifests. Decided: a manifest lists each module a module uses, with a pin, the version it was built
    against; a module that uses something its manifest does not list is refused at compile time.
25. Version ranges. Decided: a pin names one exact version of each module, never a range, so two builds of the
    same source always link the same modules; changing a pin is a change to the manifest, reviewed like code.
26. Cyclic imports. Decided: modules may not use each other in a cycle; the compiler names every module of the cycle
    and the manifest line in each that closes it.
27. Visibility. Decided: a name is private to its module unless it is marked public, and a public function may not
    mention a private type in its signature.
28. Re-exports. Decided: a module may make a name of a module it uses public as its own, and the name keeps the
    documentation and the pin of the module it came from.
29. Name lookup inside a module. Decided: a name is looked up in the block, then the function, then the module, and
    then the modules the manifest lists, in the order it lists them.
30. Two manifest modules with one name. Decided: when two modules a manifest lists both export a name, using that name
    without a module prefix is refused, and the error lists both modules.
31. Generic functions. Decided: a generic function is compiled once for each type it is used with, and its type
    parameters may only be constrained by behaviors, never by concrete types.
32. Behaviors. Decided: a behavior is a named set of functions; a type takes it on by implementing every function,
    and the implementation lives in the module of the type or the module of the behavior, nowhere else.
33. Default implementations. Decided: a behavior may give a function a default body, and a type that takes the
    behavior on may replace it; the default may only call other functions of the same behavior.
34. Behavior coherence. Decided: a type implements a behavior at most once in a whole program, and linking two modules
    that both implement it for the same type is refused with both modules named.
35. A behavior named like a stdlib one. Decided: when a module defines a behavior with the name of one in the stdlib,
    the pin in the module's manifest settles which one a use of that name reaches; the lookup order of
    rule 29 is not consulted for behaviors, and a module that reuses a stdlib name without a pin is refused. The
    pin names the module the behavior comes from, so a reader of the manifest sees which one is meant, and a later
    stdlib release that adds a behavior of the same name changes nothing until the pin does.
36. Operator overloading. Decided: the arithmetic and comparison operators are the functions of the stdlib's numeric
    and ordering behaviors, and a type gets an operator only by implementing the behavior that holds it.
37. Conversions are explicit. Decided: no value changes type without a call that says so, not even an integer into a
    wider integer; the conversion functions that can lose information return a result.
38. Attributes. Decided: an attribute is written before what it applies to, names a function the compiler runs, and
    may not change the meaning of the code it sits on, only check it or generate code beside it.
39. Doc comments. Decided: a comment that starts with three slashes documents the item after it, is part of the
    module's public surface, and is checked for broken links to other items when the module is built.
40. Formatting. Decided: there is one formatting of the language, the formatter's, and the compiler warns about a file
    that the formatter would change, so a review never argues about layout.

## 3 Standard library design

The stdlib is a set of modules every program may use without listing them in its manifest. Each module is small,
named for what it does, and documented in the subsection of its own name below.

### 3.1 Principles

A stdlib function never allocates behind the caller's back, never panics on input a caller can check first, and
takes a deadline wherever it can wait. A function that may fail returns a result.

### 3.2 io

Readers and writers over files, pipes and sockets. Every read and write takes a buffer the caller owns, and every
call that may block takes a deadline.

### 3.9 mem

Functions over raw blocks of memory, for code that manages its own buffers. Each takes its sizes in bytes.

| Function | Arguments, in order | Returns | Behavior |
| --- | --- | --- | --- |
| mem.alloc | size, alignment | a block | the block is zeroed; alignment is a power of two |
| mem.free | block | nothing | freeing a block twice stops the program |
| mem.copy | target, source, size | nothing | the ranges may not overlap; use mem.move when they might |
| mem.move | target, source, size | nothing | handles overlapping ranges, in either order |
| mem.fill | block, byte, size | nothing | writes the byte size times from the block's start |
| mem.compare | left, right, size | an ordering | compares bytes in address order and stops at the first difference |
| mem.search | block, size, pattern | an option of an offset | searches in address order for the first place the pattern starts |

### 3.10 text

Functions over strings: splitting, joining, trimming, case folding by the Unicode rules, and formatting numbers and
dates with an explicit locale, never the machine's.
