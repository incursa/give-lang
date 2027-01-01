# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Assemble ConsoleText.wat with WABT 1.0.39 and supply the module as -Image.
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
if ($section -ne 10 -or (Read-Length) -ne 1) { throw 'Expected one scan function.' }
$length = Read-Length
$body = [BitConverter]::ToString($data,$position,$length).Replace('-','').ToLowerInvariant()
$ranges = Get-Content (Join-Path $PSScriptRoot '../../ConsolePortable/unicode17.json') -Raw | ConvertFrom-Json
$buffer = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($buffer)
foreach ($value in $ranges) { $writer.Write([int]$value) }
$table = [BitConverter]::ToString($buffer.ToArray()).Replace('-','').ToLowerInvariant()
$writer.Dispose()
$file = Join-Path $PSScriptRoot Wasm.gv
$source = [IO.File]::ReadAllText($file)
foreach ($name in 'ClusterBody','ClusterData') {
    $pattern = 'bytes ' + $name + '\(\) \{ return Unhex\("[0-9a-f]*"\); \}'
    if ([regex]::Matches($source,$pattern).Count -ne 1) { throw "Expected one $name." }
    $hex = if ($name -eq 'ClusterBody') { $body } else { $table }
    $source = $source -replace $pattern,('bytes ' + $name + '() { return Unhex("' + $hex + '"); }')
}
[IO.File]::WriteAllText($file,$source)
