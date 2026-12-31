# Local checks for embedded text

Open [Cards.gv](../../examples/learn/Cards.gv) with the [Give development extension](../Editor/) from this tree. Run with `10`. The result is a string containing a loyalty card. Its next score is 11 and the reward has been earned.

```csharp
// give.syntax details json
string Card(string details) {
    return "{\"card\":" + details + "}";
}
```

1. In `main` add a comma immediately after `{{points >= 10}}`. The editor underlines just that comma. Save and run. Give still returns the string. A JSON consumer would reject its trailing comma.
2. Choose **Quick Fix** and remove the trailing comma. Save and run again.
3. Change `json` in the comment to `my.unknown.dialect`. Repeat the first edit. The local checker has no matching service, so the annotation has no effect. Restore the file.

The same check can be switched off under **Give › Embedded Languages: Enabled** (`monadsharp.embeddedLanguages.enabled`). It is enabled by default for annotated parameters only. The shipped local registration is `json`. No network, schema download, database connection, file discovery or command runs as a result of the annotation.

## How the editor decides

The comment is optional library metadata. Put `// give.syntax parameter identifier` on its own line immediately above a function or concrete member. Keep adjacent comment lines together. Match the parameter name and identifier exactly, including case. Two annotations for the same parameter disable the hint. The declaration must be in the current source snapshot. An imported source declaration can supply the metadata in an open Give package. Executable-only imports carry no advice.

The [binder](../../Compiler/DataCompiler.TextArguments.cs) records a direct string argument's resolved function or owner and member, formal position including any receiver, and interpolation types before formatting. It handles parentheses. A name like `Read` in a different class cannot borrow the annotation. The [service host](LanguageServices.cs) checks the current declaration at that position. A caller can keep its compiled body when a library changes only a comment or formal parameter name. Its editor warnings still update. A failed binding clears the previous advice.

The checker sees only decoded fragments and opaque typed holes. It never calls the function, evaluates an expression or demands a provider. A variable, concatenation or other computed argument gets no syntax check, even if an optimizer could fold it. Calls inside a local function can use an annotated named declaration. Attaching metadata to a lambda or treating a string as a proof of validated content is outside this trial.

## JSON rules and fixes

The [JSON service](JsonLanguage.cs) checks one document with strict JSON punctuation. A literal needs no special quoting rules beyond [Give strings](../../examples/learn/Text.md). Interpolated `int`, `long` and `bool` each stand for **one complete value**. A stand-in token must occupy exactly the same byte interval as the JSON token. Its spelling has no runtime meaning.

| Code | What to check |
| --- | --- |
| `JSON001` | Check the reported delimiter, quote, missing value or end of input. |
| `JSON002` | A string hole can supply arbitrary text. Use a serializer for data that needs quoting or escaping. |
| `JSON003` | Removing one trailing comma makes the whole document valid. The editor offers that exact deletion. |
| `JSON004` | Put the numeric or Boolean hole in a complete value position. A quoted fragment or part of a number does not meet that condition. |

An advisory concerns syntax in the current snapshot. It cannot guarantee schema conformance, safe serialization or the runtime success of a hole. In Cards, the addition still overflows for `2147483647`.

The JSON reader locates an error using a line and a UTF-8 byte offset. The adapter converts to a UTF-16 range within one decoded fragment. The [compiler's source map](../../Compiler/DataCompiler.Interpolation.cs) handles indentation, escaped braces, quotes, Unicode escapes and line endings. For example, a comma written as `\u002c` maps to all six source characters. An issue on a hole covers the interpolation, including its braces. A missing closing token after a hole maps to an insertion after it. Fixes use the current document version. An old edit must be requested again after a source change.

## Add another local service

Implement `IEmbeddedLanguage` and register the trusted implementation at the [editor composition point](../Editor/server/Embedded.cs). The identifier comes from the implementation. Give has no list of dialects. A service receives immutable fragments and may return the first issue in one fragment or on a whole hole. Coordinates count UTF-16 units. A provider failure, an invalid span or a request to split a supplementary character produces no edit. Providers run in process and must be trusted, local and bounded. The example registry does not load plugins from a workspace.

Keep values separate in query APIs. For example, `Query("SELECT total WHERE id = $1", orderId)` supplies a string and a typed integer. [The offline fixture](../EmbeddedChecks/Program.cs) changes an in-memory set of column names, then checks the same literal again. Changing the integer argument to `true` fails Give binding even with the tool absent. No SQL provider or execution is included. Any required validation belongs in an explicit, reproducible build or runtime step.

## Reproduce

Run these checks from the repository root with .NET 10, Python 3.10+ and the [editor prerequisites](../Editor/).

```sh
./give test examples/learn/Cards.gv
printf 10 | ./give run examples/learn/Cards.gv -
dotnet run -c Release --project Experiments/EmbeddedChecks
dotnet build Experiments/Library -c Release
dotnet build Experiments/RequestHost -c Release
dotnet build Experiments/ModelLanguage/Tool -c Release
python3 -B Experiments/ExpressionChecks/embedded.py
sh Experiments/Editor/build.sh
sh Experiments/Editor/tests/preview.sh
```

The [portable replay](../ExpressionChecks/embedded.py) compares project plans and entry packages byte for byte after changing or removing the comment. Good and malformed JSON both round-trip through the existing [text profile](../ModelLanguage/Text.md) in readable and compact form. The [protocol checks](../Editor/tests/embedded.cjs) cover disabling, edits across files and permission to run. The [desktop test](../Editor/tests/preview.cjs) applies the fix and runs the program before and after it. Source files and archives containing them still reflect actual edits, including comments.
