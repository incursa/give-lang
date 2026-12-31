# Offline views experiment

From the repository root with Bash and the .NET 10 SDK, supply the absolute path of a built CLI.

```sh
dotnet build -c Release
cli="$PWD/bin/Release/net10.0/Monad.dll"
bash Experiments/SpecAttest/Views/run.sh "$cli" --self-test
mkdir -p tmp
bash Experiments/SpecAttest/Views/run.sh "$cli" > tmp/views.evidence.json
```

The self-test exercises the CLI on scalar control programs and checks the oracle against corrupted outputs. It emits no conformance evidence. The full run writes temporary UTF-8 programs under ignored `tmp/`, invokes both `check` and `run` for each, and removes the temporary directory. Each command has a 15-second limit. Build and case messages go to stderr.

Success requires 16 passing cases. The seven positive cases compare both the CLI's reference and graph observations with a literal scalar and empty effect, failure and world collections. Nine negatives require exit 1, empty stdout and binding diagnostics (MS3xxx) from both commands. A syntax failure cannot satisfy a negative case. The pre-views baseline is expected to exit 1 with failed observations. Usage errors return 2. Treat any missing snapshot as an incomplete run.

The JSON snapshot uses one distinct observation kind per case and records source, CLI and available compiler hashes. The draft SPEC and planned VER files under `records/` provide the reciprocal IDs for offline checks against SpecAttest 0.1.0-rc.1. Place them under `examples/monadsharp/` in a disposable validator tree, keeping evidence outside the artifact directory. The runner requires no SpecAttest service or validator. The cases cover scalar fields and parameter compatibility only. No live publication or adoption is implied.
