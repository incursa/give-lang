# Give Developer Preview brief

Start with the [print shop walkthrough](Experiments/DeveloperPreview/README.md)
to see how Give builds and runs a program. The same source can supply
a command-line calculator or a service. To check a change, pick an
example whose result depends on the behavior you're changing.

## Check a change

1. Run the [Freight example](examples/learn/Freight.gv) and its saved cases
   from the repository root. The [quick start](README.md) lists the tools.
2. Compare the result with the [language rules](Experiments/DeveloperPreview/Language.md).
   For a calculation that can fail, try a case that needs it and one that
   leaves it unused. Check which failure appears first.
3. For changes to the compiler or runtime, follow the relevant example in
   [the verification notes](GIVE_PROGRESS.md). Include a case that would
   fail if the old behavior returned.
4. Run the [architecture checks](Experiments/Architecture/check.sh) for
   integration coverage. Use the [release guide](Experiments/DeveloperPreview/Release.md)
   to check a clean copy, the desktop editor and packaged outputs.

```sh
printf 5 | ./give run examples/learn/Freight.gv -
./give test examples/learn/Freight.gv
```

The first command should print `"23"`. One parcel costs 7 and the next
four cost 4 each. With a single parcel, the extra rate is never needed.

## Development environment stability

Run one build at a time in a checkout. Reuse restored dependencies for
incremental checks until project inputs change. If a test edits a library
or replaces a module, work in a fresh copy so the next test starts with
the original files. Keep the command, tool versions and first failure
when investigating a regression.

The [release script](Experiments/DeveloperPreview/release.sh) uses
disposable editor profiles. Its desktop checks require a local VS Code
installation. You can run the architecture suite on its own when the
desktop or native toolchain is unavailable. Record which checks ran.

## December 19 checkpoints

The [Console library lesson](examples/learn/ConsoleLibrary/README.md)
separates the program that reads and writes from the pure calculation it
imports. Compare the editable library with a pinned copy. Edit the library
and rerun both callers to see when the change takes effect.

The [temperature example](examples/learn/Temperature/README.md) takes the
same idea into the debugger. Check the caller's input as well as the
conversion inside the library. A saved trace only explains the source
and inputs that produced it.

## Required build-time computation

The [language design](LANGUAGE_DESIGN.md#required-build-time-computation)
describes the guarantee made by `const`. The
[collection experiment](Experiments/ConstantCollections/README.md)
shows how to test closed computations and limits. Check the successful
value and a computation that exceeds a limit. A required constant must
produce a build diagnostic if evaluation can't finish.

## Formal verification ownership

The compiler chooses a transformation. The
[independent checker](Experiments/TranslationChecks/README.md)
reads the two emitted packages and compares the selected entries. Keep
both packages and the report together so the comparison can be repeated.
Include a deliberately incorrect transformation to check that the
comparison can distinguish the two programs.

[Source safety checks](Experiments/SafetyChecks/README.md) answer a
different question. They examine the paths that demand an operation and
the conditions under which it can fail. Replay a reported input through
the checked evaluator, including any earlier failure.

## Library proofs and model rewrites

The [library theorem example](Experiments/LibraryProofChecks/README.md)
uses a column that stores its own row numbers. Proving the contents tells
you what a successful read returns. Replacing the read with its index
also requires proof that the index is in bounds whenever the read is
needed. Otherwise the replacement could hide a failure.

Compare the explicit derivation, the inferred derivation and the model
produced by JavaScript. The [verification notes](GIVE_PROGRESS.md#plan-and-package-limits)
explain why even a valid rewrite can leave the original plan in place.
