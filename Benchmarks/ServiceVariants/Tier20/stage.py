"""Retain the original context assertions and also exercise the new untraced interface."""
from pathlib import Path
import sys

src = Path(sys.argv[1]).read_text()
for name in ("Chain", "CancelBeforeRead"):
    a = src.index("struct " + name + "(")
    b = src.index("\n    }", a)
    start = src.index("        public bool Advance(", a)
    extra = src[start:b].replace("public bool Advance(AsyncSequence call,",
                                 "public bool AdvanceUntraced(CancellationToken ct,")
    extra = extra.replace("call.ReadTwo(", "AsyncSequence.InvokeTwoUntraced(")
    extra = extra.replace("call.ReadOne(", "AsyncSequence.InvokeOneUntraced(")
    for marker in ('index, "Unary"', 'index, "Binary"', '1, "Two"', '1, "One"'):
        extra = extra.replace(marker, "ct")
    if extra.count("AsyncSequence.Invoke") != 2 or "call." in extra:
        raise ValueError("review changed provider sites")
    original = src[a:b].replace(": IAsyncSequence", ": IAsyncSequence, IUntracedSequence")
    src = src[:a] + original + "\n" + extra + src[b:]
if src.count("AsyncSequence.Run(") != 2:
    raise ValueError("review changed entry points")
src = src.replace("AsyncSequence.Run(", "Route.Run(")
src = src.replace("        Counterexamples();", "        Route.Verify();\n        Counterexamples();")
src = src.replace('        Console.WriteLine("PASS provider',
                  '        Route.Validate();\n        Console.WriteLine("PASS provider')
Path(sys.argv[2]).write_text(src)
