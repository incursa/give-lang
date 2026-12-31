# Run a computation without its source

This .NET 10 reference host depends only on Monad.Computation. It can also create a plan directly. From the repository root run

```sh
mkdir -p tmp
dotnet build -c Release Experiments/PlanRunner
runner=Experiments/PlanRunner/bin/Release/net10.0/PlanRunner.dll
dotnet "$runner" author > tmp/pause.json
printf 'one line\n' | dotnet "$runner" run tmp/pause.json Pause 'Press enter' stdin 'Resumed'
dotnet "$runner" test
```

To inspect an independently authored string, use the same shell.

```sh
dotnet "$runner" author-text > tmp/words.json
dotnet "$runner" run tmp/words.json Words | od -An -tx1
python3 -B Experiments/PlanViewer/build.py tmp/words.json -o tmp/words.html
```

The write contains a light bulb, `e`, a combining acute accent, a NUL and the host newline. On a Unix terminal the bytes are `f0 9f 92 a1 65 cc 81 00 0a`. The unused message remains dormant. The empty result waits for the write to succeed. This is a bare `monad.computation.v3` document. The checked [entry package](../ModelLanguage/examples/Words.gasm) has its own import and arithmetic contracts.

The authored plan and [compiled Pause](../Dialogue/Rules/Conversation.msf) agree on two completion obligations. The constant result is available immediately. The final write also needs to finish. Its predecessor is the read, even though no operation uses the text. A failed input blocks the confirmation.

To produce a second plan document using the source compiler, run

```sh
dotnet build -c Release Experiments/Library
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan Experiments/Dialogue/Rules/Dialogue.msproj.json > tmp/dialogue.json
printf 'Ada\nBath\n' | dotnet "$runner" run tmp/dialogue.json Meet 'What is your name?' 'Which city are you in?' stdin en ' from '
python3 Experiments/PlanChecks/check.py
```

The CLI accepts text arguments and prints the result type to stderr. Terminal writes go to stdout. End of input returns exit code 2. Invalid arguments or unsupported plans return 1. The interpreter checks the entire selected export against its bindings before starting any effect. The host supports text and int values, a constant, choices, Concat, and three terminal demo bindings. See [Program.cs](Program.cs) for the contracts. Use trusted inputs and providers.

The [model](../Computation/Boundaries.md) gives each ordered activity a previous slot on the same resource. Each invocation shares one task per demanded activity. Different resources can overlap. The host flushes output before acknowledging the write and supplies a separate read for the greeting. A real host must coordinate streams shared across invocations.
