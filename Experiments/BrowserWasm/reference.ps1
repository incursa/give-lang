# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Compile only this test driver against an existing Release Library.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ArtifactsPath,
    [Parameter(Mandatory)] [string] $OutputPath,
    [string] $EditorDiagnostics,
    [string] $LibraryPath
)

$ErrorActionPreference = 'Stop'
# Windows PowerShell sets $PSScriptRoot after binding parameters with -File.
if (!$PSBoundParameters.ContainsKey('LibraryPath')) {
    $LibraryPath = Join-Path $PSScriptRoot '../Library/bin/Release/net10.0'
}
$artifacts = (Resolve-Path -LiteralPath $ArtifactsPath).Path
$bin = (Resolve-Path -LiteralPath $LibraryPath).Path
$runtime = Join-Path $bin 'Monad.Library.runtimeconfig.json'
if (!(Test-Path -LiteralPath $runtime -PathType Leaf)) { throw 'Build the Release Library first.' }
if (Test-Path -LiteralPath $OutputPath) { throw 'Choose a new directory for reference outputs.' }
$version = (dotnet --version).Trim()
$sdk = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
if (!$sdk) { throw 'Install the selected .NET SDK.' }
$homePath = $sdk.Substring($sdk.IndexOf('[') + 1).TrimEnd(']')
$csc = Join-Path $homePath "$version/Roslyn/bincore/csc.dll"
$pack = Join-Path (Split-Path $homePath) 'packs/Microsoft.NETCore.App.Ref'
$framework = Get-ChildItem $pack -Directory -Filter '10.0.*' |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$framework) { throw 'Install the net10.0 targeting pack.' }

$out = (New-Item -ItemType Directory -Path $OutputPath).FullName
$assemblies = Get-ChildItem -LiteralPath $bin -Filter 'Monad.*.dll' -File
foreach ($assembly in $assemblies) { Copy-Item -LiteralPath $assembly.FullName -Destination $out }
$references = @((Get-ChildItem (Join-Path $framework.FullName 'ref/net10.0/*.dll')).FullName)
$references += @($assemblies.FullName)
$options = @('-nologo', '-noconfig', '-nostdlib+', '-parallel-', '-nullable:enable', '-warnaserror+', '-deterministic+')
$options += @($references | ForEach-Object { "-r:$_" })
$driver = Join-Path $out 'Reference.dll'
dotnet $csc @options "-out:$driver" (Join-Path $PSScriptRoot 'Reference.cs')
if ($LASTEXITCODE) { throw 'Browser reference driver compilation failed.' }

$points = Join-Path $out 'points.json'
$arguments = @($artifacts)
if ($EditorDiagnostics) { $arguments += (Resolve-Path -LiteralPath $EditorDiagnostics).Path }
node (Join-Path $PSScriptRoot 'positions.mjs') @arguments --points $points
if ($LASTEXITCODE) { throw 'Browser source position comparison failed.' }
dotnet exec --runtimeconfig $runtime $driver $artifacts $points
if ($LASTEXITCODE) { throw 'Browser reference comparison failed.' }
