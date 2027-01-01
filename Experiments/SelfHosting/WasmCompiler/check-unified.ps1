# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run after the shared and StandardLibrary standalone checks. Require the same
# compiler and adapters before using the shared image for both larger corpora.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Shared,
    [Parameter(Mandatory)][string] $StandardLibrary,
    [switch] $NodeOnly
)

$ErrorActionPreference = 'Stop'
$sharedPath = (Resolve-Path -LiteralPath $Shared).Path
$libraryPath = (Resolve-Path -LiteralPath $StandardLibrary).Path
if ($sharedPath -eq $libraryPath) { throw 'Supply two independent evidence directories.' }
foreach ($file in 'give-compiler.wasm','BrowserWasm.Standalone.mjs','playground.mjs','compiler.wasm','offset.wasm','compiler.mjs','BrowserWasm.mjs') {
    $sharedHash = (Get-FileHash -LiteralPath (Join-Path $sharedPath $file) -Algorithm SHA256).Hash
    $libraryHash = (Get-FileHash -LiteralPath (Join-Path $libraryPath $file) -Algorithm SHA256).Hash
    if ($sharedHash -ne $libraryHash) { throw "Different compiler builds for $file" }
    Write-Output "$file $sharedHash"
}
foreach ($path in $sharedPath,$libraryPath) {
    $options = @('--browser','--standalone')
    $expected = 'union-generic-text.wasm'
    if ($path -eq $libraryPath) {
        $expected = 'constant-byte-window.wasm'
        $options += '--standard-library'
    }
    if (!(Test-Path -LiteralPath (Join-Path $path $expected))) { throw "Missing $expected in $path" }
    node (Join-Path $PSScriptRoot 'check.mjs') $path @options
    if ($LASTEXITCODE) { throw "Compiler replay failed for $path" }
}
$verification = Join-Path $PSScriptRoot '../../BrowserCompilerVerification'
$consoleOptions = @()
if (!$NodeOnly) { $consoleOptions += '--browser' }
node (Join-Path $PSScriptRoot 'console-check.mjs') $sharedPath @consoleOptions
if ($LASTEXITCODE) { throw 'Console verification failed.' }
$options = @()
if ($NodeOnly) { $options += '--node-only' }
node (Join-Path $verification 'RecordsOptionals/check.mjs') --compiler (Join-Path $sharedPath 'give-compiler.wasm') @options
if ($LASTEXITCODE) { throw 'Record and optional verification failed.' }
node (Join-Path $verification 'RecursionGenerics/check.mjs') $sharedPath @options
if ($LASTEXITCODE) { throw 'Recursion and generics verification failed.' }
