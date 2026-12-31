"""Validate the two diagnostic logs without building or launching the service."""
from pathlib import Path
import sys

work = Path(sys.argv[1])
for mode in ("jit", "aot"):
    log = (work / (mode + ".txt")).read_text()
    enabled = mode == "jit"
    if not (log.startswith(f"DynamicCodeCompiled={enabled}\n")
            and "PASS untraced=50, traced=42" in log
            and "PASS provider isolation, reentry, restoration, suspension, error identity and controls" in log
            and log.count("Sequence.AdvanceUntraced(") == 3):
        raise ValueError(mode + " control or stack drift")
    activation = log.count("ProviderActivation.Activation`1.Invoke()")
    unary = log.count("AsyncSequence.AwaitOneUntraced(")
    binary = log.count("AsyncSequence.AwaitTwoUntraced(")
    if (activation, unary, binary) != ((4, 0, 0) if enabled else (0, 3, 1)):
        raise ValueError(mode + " provider route drift")
    print(f"{mode}: 50 untraced and 42 traced, activation {activation}, async unary {unary}, async binary {binary}")
