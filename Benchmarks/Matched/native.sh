#!/bin/sh
set -eu
out="$PWD/tmp/matched/$1"
src="$PWD/Benchmarks/Matched"
domain=$(printf "%s" "$1" | tr '[:lower:]' '[:upper:]')
clang -std=gnu17 -Wall -Wextra -Werror -O3 "-D$domain" "$src/Reference/control.c" "$src/Host/main.c" -o "$out/native"
clang -std=gnu17 -O3 "-D$domain" --target=wasm32 -mmultivalue -Xclang -target-abi -Xclang experimental-mv \
      -ffreestanding -c "$src/Reference/control.c" -o "$out/control.o"
"$WASM_LD" --no-entry --export=run --strip-all "$out/control.o" -o "$out/control.wasm"
