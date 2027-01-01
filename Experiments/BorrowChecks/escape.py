# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify that C# callers cannot return, capture, mutate or box borrowed bytes."""
from pathlib import Path
import subprocess
import tempfile

here = Path(__file__).resolve().parent
# Keep intentionally invalid source outside the SDK project's compile glob.
scratch = here.parents[1] / "tmp"
scratch.mkdir(exist_ok=True)
with tempfile.TemporaryDirectory(dir=scratch) as folder:
    case = Path(folder)
    (case / "Escape.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><ProjectReference Include="../../Experiments/Runtime/Monad.Runtime.csproj" /></ItemGroup>
</Project>
""")
    (case / "Escape.cs").write_text("""using System;
using Monad.Runtime;
class Attempts
{
    static BorrowedBytes Return() => BorrowedBytes.With("xx"u8, b => b.Slice(0, 1));
    static Func<byte> Capture() => BorrowedBytes.With<Func<byte>>("xx"u8, b => () => b[0]);
    static int Mutate() => BorrowedBytes.With("xx"u8, b => { b[0] = 1; return 0; });
    static object Box() => BorrowedBytes.With<object>("xx"u8, b => b);
}
""")
    result = subprocess.run(["dotnet", "build", "-c", "Release", "-m:2"], cwd=case,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=90)
    if result.returncode == 0 or any(code not in result.stdout for code in
                                     ("CS9244", "CS9108", "CS0200", "CS0029")):
        raise RuntimeError(result.stdout)
print("PASS C# rejects returning, capturing, mutating and boxing borrowed views")
