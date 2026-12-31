# Slicing text by encoded offsets

[EncodedSlices.gv](EncodedSlices.gv) and [Units.gv](Units.gv) build together
as Give.Text. [Extract.gv](checks/Extract.gv) is a complete caller for
both the scalar linker and retained packages.

`SliceUtf16(text, start, end)` counts UTF-16 code units. `SliceUtf8(text, start, end)`
counts UTF-8 bytes, without a preamble. Both start at zero, include the start
and exclude the end. Both return the original scalar sequence in that range.

| Expression | Result |
| --- | --- |
| `SliceUtf16("A🎸e\u0301", 1, 3)` | `"🎸"` |
| `SliceUtf8("A🎸e\u0301", 1, 5)` | `"🎸"` |
| `SliceUtf8("A🎸e\u0301", 6, 8)` | `"\u0301"` |
| `SliceUtf16("A🎸e\u0301", 5, 5)` | `""` |
| `SliceUtf16("A🎸e\u0301", 2, 2)` | Contract |
| `SliceUtf8("A🎸e\u0301", 1, 4)` | Contract |

Negative, reversed and past-end ranges fail with `Contract`. Both endpoints
must be scalar boundaries, even for an empty range. An endpoint may separate
a combining mark from its base. No normalization or grapheme segmentation
takes place.

The pure helpers use `serial` so a bad start fails before any loop visits
are spent on the end. They convert each distinct endpoint once, stopping
the corresponding scan at the boundary or the first overshoot. A valid
range starting at scalar position i and ending at j costs i + j explicit
loop visits, or i visits if the endpoints coincide. The built-in scalar
slice also traverses the prefix through j and may copy the selected text.
It consumes no explicit loop visits. No encoded copy of the input is needed.

The preview accepts up to 1,048,576 UTF-16 units per text value. Valid UTF-8
positions can therefore exceed the 1 MiB limit for an intermediate Give
byte array. RequestHost defaults to a 1 MiB UTF-8 JSON frame including the
request envelope and escapes, excluding the terminating LF. The large test
uses raw UTF-8 and `--frame-bytes 4194304` to extract one character from
byte range [1,048,577, 1,048,580).

Run the focused checks from the repository root with .NET 10 and Python 3.9+.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/ScalarText/encoded_slices_check.py
```

The script creates temporary project manifests. It checks the existing
Units.gv pin, builds a separate module with both sources, and compares the
source and pinned packages byte for byte. It also runs the combined text
library and a scalar link. Python's strict UTF-16LE and UTF-8 decoders check
each prefix independently, including empty ranges inside multibyte scalars.
