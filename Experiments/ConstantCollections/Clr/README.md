# Checked constants in a CLR build

From the checkout root with Python 3.10+, a POSIX shell and .NET 10, run

```sh
python3 Experiments/ConstantCollections/Clr/check.py
python3 Experiments/ConstantCollections/Clr/check.py --aot
```

The second command also publishes a native caller for each DLL. It requires
the host linker and cached platform, runtime and ILCompiler packs. Set
`GIVE_RUNTIME_VERSION` to the matching cached .NET 10 patch version if it
differs from the SDK default. Restore uses an empty local source and the
NuGet cache. Missing prerequisites fail the requested run. The public
`give compile --target cil,wasm` launcher builds its usual Release tools in the checkout.
All fixtures, outputs and caller projects use fresh temporary directories.

The FastId case copies [the decoder](../../../examples/fastid/scalars/built/Alphabet.gv)
and appends the encoder's alphabet declaration and a one-line entry.
Independent expected bytes cover all 26 letters. The runner checks ASCII,
selected Unicode boundaries, repeated reads of eight bytes and guarded
empty reads. Each mode makes 177 calls including malformed arrays and
out-of-domain cells. The JIT check also verifies the loaded DLL hash,
sole public method, lack of helper methods or external member references,
and exact private field data. Native AOT exercises the same inputs and
expected results. This checks neither native layout nor allocation counts.

Always check the build exit code before using output. A failed initializer
leaves an older DLL and matching manifest intact. A successful hash check
alone cannot establish freshness. Check the first [numeric ABI](../../NumericHost/README.md)
result before displaying the payload. Status 5 with payload zero can mean
malformed input or a valid call whose direct `ByteAt` failed. A bracket
miss returns 3. Only status 0 makes the payload a value, including 0 and -1.
