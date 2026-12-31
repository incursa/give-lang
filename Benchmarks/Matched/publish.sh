#!/bin/sh
set -eu
src="$PWD/Benchmarks/Matched"
out="$PWD/tmp/matched"
dotnet_lab() {
    dotnet "$@" -c Release -m:2 -nr:false -v:q --source "$out/feed" -p:NuGetAudit=false \
        -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false
}
if [ "$1" = controls ]; then
    dotnet_lab publish "$src/Host" --artifacts-path "$out/build-control" -o "$out/control" \
        -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:ArchiveRoot="$out/src"
    exit
fi
work="$out/$1"
domain=$(printf "%s" "$1" | tr '[:lower:]' '[:upper:]')
dotnet_lab build "$src/Reference" --artifacts-path "$work/build-ref" -o "$work/reference" -p:Domain="$domain"
for program in jit cs-jit aot cs-aot; do
    kernel=kernel
    aot=false
    case "$program" in cs-*) kernel=reference;; esac
    case "$program" in *aot) aot=true;; esac
    dotnet_lab publish "$src/Host" --artifacts-path "$work/build-$program" -o "$work/$program" \
        -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 \
        -p:KernelDir="$work/$kernel" -p:PublishAot="$aot"
done
