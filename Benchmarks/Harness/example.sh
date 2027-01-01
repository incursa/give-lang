#!/bin/sh
# Isolated, generated host-only controls. Run from the repository root.
set -eu
out=tmp/harness-example
mkdir -p "$out"
python3 - "$out" <<'PY'
import gzip
import sys
from pathlib import Path

folder = Path(sys.argv[1])
pattern = bytes(range(256)) * 32768
(folder / "pattern.bin").write_bytes(pattern)
(folder / "pattern.gz").write_bytes(gzip.compress(pattern, mtime=0))
PY

# Track A. Known CRC32 of the uncompressed 8 MiB pattern, read and checked once per launch.
python3 Benchmarks/Harness/run.py --name crc32 --variant python-zlib --track A \
    --source harness-example-v1 --input generated-pattern-v1 --input-file "$out/pattern.bin" \
    --units 8388608 --unit bytes --expect-text 2982403146 --version-cmd 'python3 --version' \
    --version-cmd 'python3 -c "import zlib; print(zlib.ZLIB_RUNTIME_VERSION)"' \
    --out "$out/baseline.json" -- python3 -c \
    'import sys,zlib; print(zlib.crc32(open(sys.argv[1],"rb").read()))' "$out/pattern.bin"

# Track B. Complete gzip CLI invocation, checking the actual decompressed file each time.
python3 Benchmarks/Harness/run.py --name decompress --variant python-gzip --track B \
    --source harness-example-v1 --input generated-pattern-v1 --input-file "$out/pattern.gz" \
    --units 8388608 --unit output-bytes --expect-file "$out/pattern" \
    --expect-sha256 7d212b9c884f5c77896de960ae17cc341cda43b14d6a971f34ca29ebd4badf7f \
    --version-cmd 'python3 --version' \
    --version-cmd 'python3 -c "import zlib; print(zlib.ZLIB_RUNTIME_VERSION)"' \
    --out "$out/application.json" -- python3 -m gzip -d "$out/pattern.gz"
