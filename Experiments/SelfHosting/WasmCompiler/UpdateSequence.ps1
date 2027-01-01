# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Assemble with WABT 1.0.39 and pass the resulting module as -Image.
param([Parameter(Mandatory)][string]$Image)
$ErrorActionPreference = 'Stop'
$data = [IO.File]::ReadAllBytes((Resolve-Path $Image))
$script:position = 8
function Read-Length {
    $n = 0
    $shift = 0
    do {
        $b = $data[$script:position++]
        $n = $n -bor (($b -band 127) -shl $shift)
        $shift += 7
    } while ($b -ge 128)
    return $n
}
while ($position -lt $data.Length) {
    $section = $data[$position++]
    $length = Read-Length
    if ($section -eq 10) { break }
    $position += $length
}
if ($section -ne 10 -or (Read-Length) -ne 1) { throw 'Expected one runtime function.' }
$length = Read-Length
$end = $position + $length - 1
if ((Read-Length) -ne 1) { throw 'Expected one local group.' }
$locals = Read-Length
if ($data[$position++] -ne 127 -or $data[$end] -ne 11) { throw 'Expected i32 locals and a final end.' }
$hex = [BitConverter]::ToString($data,$position,$end-$position).Replace('-','').ToLowerInvariant()
$file = Join-Path $PSScriptRoot Wasm.gv
$source = [IO.File]::ReadAllText($file)
$body = "return Body(4,-$locals,1,Unhex(""" + $hex + """));"
$pattern = 'return Body\(4,-\d+,1,Unhex\("[0-9a-f]*"\)\);'
if ([regex]::Matches($source,$pattern).Count -ne 1) { throw 'Expected one embedded sequence function.' }
$source = $source -replace $pattern,$body
[IO.File]::WriteAllText($file,$source)
