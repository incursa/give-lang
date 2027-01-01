# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Frontend,
    [Parameter(Mandatory)][string]$BrowserBackend,
    [string]$OutputDirectory,
    [switch]$UseBuiltDependencies
)

$ErrorActionPreference = 'Stop'
$frontendPath = (Resolve-Path -LiteralPath $Frontend).Path
$backend = (Resolve-Path -LiteralPath $BrowserBackend).Path
foreach ($name in 'Browser.gv', 'Compiler.gv', 'Digit.gv', 'Wasm.gv') {
    if (!(Test-Path -LiteralPath (Join-Path $frontendPath $name) -PathType Leaf)) {
        throw "Missing browser compiler source $name"
    }
}
foreach ($name in 'BrowserWasm.cs', 'BrowserWasm.Standalone.cs', 'BrowserWasm.Standalone.mjs', 'WasmEncoding.cs') {
    if (!(Test-Path -LiteralPath (Join-Path $backend $name) -PathType Leaf)) {
        throw "Missing standalone target source $name"
    }
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ("give-binding-" + [Guid]::NewGuid().ToString('N'))
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Use a new output directory, $output already exists." }

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
Push-Location -LiteralPath $root
try {
    $project = Join-Path $PSScriptRoot 'BinderChecks.csproj'
    $build = @('build', $project, '-c', 'Release', '-m:1', '--no-restore', '-nr:false',
        '-p:UseSharedCompilation=false', "-p:BrowserBackend=$backend")
    if ($UseBuiltDependencies) { $build += '-p:BuildProjectReferences=false' }
    dotnet @build
    if ($LASTEXITCODE) { throw 'Binding test build failed' }
    $driver = Join-Path $PSScriptRoot 'bin/Release/net10.0/BinderChecks.dll'
    dotnet $driver --filter browser $frontendPath $output
    if ($LASTEXITCODE) { throw 'Binding or emitter image generation failed' }
    node (Join-Path $PSScriptRoot 'check-browser.mjs') $output $backend
    if ($LASTEXITCODE) { throw 'Standalone binding and emission checks failed' }
    Write-Output "Checked images and reference inputs are in $output"
}
finally {
    Pop-Location
}
