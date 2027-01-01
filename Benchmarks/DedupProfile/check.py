"""Fast offline regression checks. No time or speed thresholds."""
import json
from pathlib import Path
import subprocess
import tempfile

from profile_cases import BIN, WORK, require, validate


def main():
    with tempfile.TemporaryDirectory(dir=WORK) as folder:
        path = Path(folder) / "case.dat"
        for size, schedule in [(0, "owned"), (1, "rolling"), (33, "window"),
                               (65536, "adaptive"), (65536, "cooperative")]:
            data = bytes(size)
            path.write_bytes(data)
            row = json.loads(subprocess.check_output(
                ["dotnet", BIN / "DedupProfile.dll", path, "pthreads", schedule, "1", "1", folder],
                timeout=30))
            m = row["samples"][0]["measured"]
            require(row["verified"] and row["chunks"] == (size + 31) // 32, "Wrong zero cuts")
            require(m["last_literal_chunk"] == min(row["chunks"], 2 if size == 33 else 1), "Last literal")
            require(m["last_literal_end"] == (32 if size == 65536 else size), "Last offset")
            if size == 65536:
                require(m["last_literal_end"] == 32 and m["tail"]["literals"] == 0, "Duplicate tail")
                validate(row, "zeros", "pthreads", data, None)
                m["eighths"][0]["literals"] += 1
                try:
                    validate(row, "zeros", "pthreads", data, None)
                except ValueError as error:
                    require("Literal count" in str(error), "Unexpected rejection")
                else:
                    raise AssertionError("Corrupted interval was accepted")
    print("PASS five profile cases and two corrupted interval controls")


if __name__ == "__main__":
    main()
