# Text units and exact offsets

[Units.gv](Units.gv) adds six pure functions to Give.Text. Positions start
at zero. All four conversions accept the end of the string. A negative offset,
an offset past the end, a position inside a UTF-8 multibyte sequence or
a position inside a UTF-16 surrogate pair fails with `Contract`.

[TextSize.gv](checks/TextSize.gv) is a complete count example.

```give
namespace TextSize;
import Give.Text;

public record Counts { int scalars; int utf16Units; int utf8Bytes; }

public Counts main(string text) {
    return Counts(CodePointCount(text), Utf16CodeUnitCount(text), Utf8ByteCount(text));
}
```

For `"A🎸e\u0301"` the result is 4 scalars, 5 UTF-16 units and 8 UTF-8 bytes.
[TextCursor.gv](checks/TextCursor.gv) demonstrates the UTF-16 conversions.

| Call | Result |
| --- | --- |
| `ScalarToUtf8Offset("A🎸e\u0301", 2)` | 5 |
| `Utf8ToScalarOffset("A🎸e\u0301", 5)` | 2 |
| `Utf8ToScalarOffset("A🎸e\u0301", 3)` | Contract |
| `Utf8ToScalarOffset("A🎸e\u0301", 8)` | 4 |
| `ScalarToUtf16Offset("A🎸e\u0301", 2)` | 3 |
| `Utf16ToScalarOffset("A🎸e\u0301", 3)` | 2 |
| `Utf16ToScalarOffset("A🎸e\u0301", 2)` | Contract |
| `Utf16ToScalarOffset("A🎸e\u0301", 5)` | 4 |

The combining accent has its own scalar position. These functions preserve
the input sequence and leave grapheme segmentation to a future policy.
UTF-8 counts exclude any encoding preamble. An explicit U+FEFF in the
input counts as data.

The UTF-16 count uses Give's existing `Length` semantics. UTF-8 counting
makes one scalar pass with constant additional state. It never builds the
encoded buffer, so the preview's maximum 1,048,576 UTF-16 units can measure
up to 3,145,728 UTF-8 bytes. The offset loops stop at the requested boundary
or the first overshoot. Each consumed scalar costs one loop visit.
The UTF-8 conversions count from the start without encoding the input
or first measuring the entire string. For example, after 262,144 guitars
and one ASCII letter, scalar offset 262,145 maps to byte offset 1,048,577.
The offset remains valid even though the encoded prefix exceeds the
preview's 1 MiB byte-array limit.

Run from the repository root with .NET 10 and Python 3.9+.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/ScalarText/units_check.py
```

The script creates temporary project manifests, verifies the original
Give.Characters and Give.Text pins, and packs Units.gv both independently
and alongside the existing text helpers. Each build with new sources has
its own pin. Python's UTF-16LE and UTF-8 codecs supply the expected values.

To replay the previous four-function module, append `--previous FILE` to
the Python command. Supply the archived module packed from Units.gv alone.
The script checks its SHA-256 pin
`f998dec81c9ca33eb2872b7eb488d4b05d44be7221def689a08a9a02520fe927`
and reruns the original count and UTF-16 offset checks.
