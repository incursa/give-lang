# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$CompilerRevision,
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$BackendRevision,
    [ValidateSet('standalone', 'wasm', 'package', 'both', 'all')]
    [string]$Engine = 'standalone',
    [ValidateSet('all', 'shared', 'execution', 'diagnostics', 'reserved', 'deployment', 'language', 'offsets', 'records', 'recursion', 'generics', 'collections', 'integers', 'outcomes',
        'parity', 'edits', 'forwarding', 'optionals', 'wrappers', 'composition', 'layouts')]
    [string]$Filter = 'all',
    [string]$Browser,
    [switch]$InterceptPage,
    [switch]$NodeOnly,
    [switch]$RequireParity,
    [switch]$NoBuild,
    [string]$ArtifactsPath
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $PSScriptRoot 'BrowserCompilerVerification.csproj'
$execute = $Filter -ne 'deployment'
if ($NodeOnly -and $Browser) { throw 'Select either -Browser or -NodeOnly.' }
if ($InterceptPage -and ($NodeOnly -or !$execute)) { throw '-InterceptPage requires a browser check.' }
if ($execute -and !$NodeOnly) {
    if (!$Browser) { throw 'Supply -Browser chromium, webkit, both or a Chromium executable path, or select -NodeOnly.' }
    if ($Browser -in 'chromium', 'webkit', 'both') {
        $Browser = $Browser.ToLowerInvariant()
    } else {
        $Browser = (Resolve-Path -LiteralPath $Browser).Path
    }
}

# Resolve HEAD once so both snapshots use the same commit by default.
if (!$CompilerRevision -or !$BackendRevision) {
    $head = git -C $root rev-parse --verify 'HEAD^{commit}'
    if ($LASTEXITCODE -or $head -notmatch '^[0-9a-fA-F]{40}$') {
        throw 'Run the checks from a Git checkout with a committed HEAD.'
    }
    if (!$CompilerRevision) { $CompilerRevision = $head }
    if (!$BackendRevision) { $BackendRevision = $head }
}

# Give every run fresh input and output directories.
$work = Join-Path ([IO.Path]::GetTempPath()) ('give-browser-' + [guid]::NewGuid().ToString('N'))
$inputRoot = Join-Path $work 'input'
$output = Join-Path $work 'results'
[void][IO.Directory]::CreateDirectory($inputRoot)
[void][IO.Directory]::CreateDirectory($output)
Write-Output "Compiler $CompilerRevision"
Write-Output "Evidence $work"
$archive = Join-Path $work 'input.tar'
$inputs = @(
    'examples/collections/Stack.gv',
    'Experiments/TypesBcl/ScalarText/Positions.gv',
    'Experiments/SelfHosting/Lexer.gv',
    'Experiments/SelfHosting/Assemble.gv',
    'Experiments/SelfHosting/Parser.gv',
    'Experiments/SelfHosting/WasmCompiler/Browser.gv',
    'Experiments/SelfHosting/WasmCompiler/Compiler.gv',
    'Experiments/SelfHosting/WasmCompiler/Digit.gv',
    'Experiments/SelfHosting/WasmCompiler/Wasm.gv',
    'Experiments/SelfHosting/WasmCompiler/DigitProbe.gv',
    'Experiments/SelfHosting/WasmCompiler/page.html',
    'Experiments/SelfHosting/WasmCompiler/host.mjs',
    'Experiments/SelfHosting/WasmCompiler/playground.mjs'
)
if ($execute -and $Engine -ne 'package') {
    $inputs += 'Experiments/SelfHosting/WasmCompiler/BrowserTarget.cs', 'Experiments/SelfHosting/WasmCompiler/compiler.mjs'
}
git -C $root -c core.autocrlf=false archive --format=tar "--output=$archive" $CompilerRevision -- @inputs
if ($LASTEXITCODE) { throw "Fetch the compiler revision and check its source files: $CompilerRevision" }
tar -xf $archive -C $inputRoot
if ($LASTEXITCODE) { throw 'Compiler source extraction failed.' }

$buildOptions = @()
$bin = Join-Path $PSScriptRoot 'bin/Release/net10.0'
if ($ArtifactsPath) {
    $buildOptions = @('--artifacts-path', $ArtifactsPath)
    $bin = Join-Path $ArtifactsPath 'bin/BrowserCompilerVerification/release'
}
if (!$NoBuild) {
    dotnet build $project -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false @buildOptions
    if ($LASTEXITCODE) { throw 'Verification build failed. Check the restore instructions.' }
}
$driver = Join-Path $bin 'BrowserCompilerVerification.dll'
if (!(Test-Path -LiteralPath $driver)) { throw "Missing verification driver $driver" }
$engines = switch ($Engine) {
    'all'  { 'standalone', 'wasm', 'package' }
    'both' { 'wasm', 'package' }
    default { $Engine.ToLowerInvariant() }
}
$assets = if ($engines -contains 'package') { 'package' } else { 'wasm' }
$policy = @()
if ($RequireParity) { $policy = @('strict') }
dotnet $driver $inputRoot $output $Filter.ToLowerInvariant() $assets @policy
$sourceExit = $LASTEXITCODE
if ($execute -and (Test-Path -LiteralPath (Join-Path $output 'cases.json'))) {
    $adapter = Join-Path $inputRoot 'Experiments/SelfHosting/WasmCompiler'
    if ($Engine -ne 'package') {
        # Compile only the selected backend and the snapshot's entry driver.
        # Do not link the checkout Library in place of the chosen target.
        Write-Output "BrowserWasm $BackendRevision"
        $backend = Join-Path $inputRoot 'Experiments/Library'
        # On Unix, PowerShell can expand a wildcard against the working tree
        # before Git sees it. Enumerate partial classes in the selected tree.
        $targetFiles = @(git -C $root ls-tree -r --name-only $BackendRevision -- Experiments/Library |
            Where-Object { $_ -cmatch '^Experiments/Library/BrowserWasm[^/]*\.cs$' })
        if ($LASTEXITCODE -or !$targetFiles.Count) { throw "Missing BrowserWasm sources at $BackendRevision" }
        $targetFiles += @(
            'Experiments/Library/WasmEncoding.cs'
        )
        if ($engines -contains 'wasm') { $targetFiles += 'Experiments/Library/BrowserWasm.mjs' }
        $options = @()
        $kind = 'BW'
        if ($engines -contains 'standalone') {
            $kind = 'BS'
            $options = @('-define:STANDALONE')
            $targetFiles += 'Experiments/Library/BrowserWasm.Standalone.mjs'
        }
        $targetArchive = Join-Path $work 'backend.tar'
        git -C $root -c core.autocrlf=false archive --format=tar "--output=$targetArchive" $BackendRevision -- @targetFiles
        if ($LASTEXITCODE) { throw "Fetch the selected BrowserWasm revision: $BackendRevision" }
        tar -xf $targetArchive -C $inputRoot
        if ($LASTEXITCODE) { throw 'BrowserWasm source extraction failed.' }

        $target = Join-Path $bin "$kind-$CompilerRevision-$BackendRevision.dll"
        $model = Get-Item -LiteralPath (Join-Path $bin 'Monad.Computation.dll')
        $runtime = Get-Item -LiteralPath (Join-Path $bin 'Monad.Runtime.dll')
        if (!(Test-Path -LiteralPath $target) -or
            (Get-Item -LiteralPath $target).LastWriteTimeUtc -lt $model.LastWriteTimeUtc -or
            (Get-Item -LiteralPath $target).LastWriteTimeUtc -lt $runtime.LastWriteTimeUtc) {
            $version = (dotnet --version).Trim()
            $sdk = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
            if (!$sdk) { throw "Cannot locate SDK $version" }
            $dir = $sdk.Substring($sdk.IndexOf('[') + 1).TrimEnd(']')
            $csc = Join-Path $dir "$version/Roslyn/bincore/csc.dll"
            $packs = Join-Path (Split-Path -Parent $dir) 'packs/Microsoft.NETCore.App.Ref'
            $pack = Get-ChildItem $packs -Directory -Filter '10.0.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
            if (!$pack) { throw 'Install the .NET 10 targeting pack.' }
            $references = @(Get-ChildItem (Join-Path $pack.FullName 'ref/net10.0/*.dll') | ForEach-Object { "-r:$($_.FullName)" })
            $usings = Join-Path $work 'Imports.cs'
            Set-Content -LiteralPath $usings -Encoding ASCII -Value 'global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic;'
            $files = @(Get-ChildItem -LiteralPath $backend -Filter '*.cs' | ForEach-Object { $_.FullName })
            $files += $usings, (Join-Path $adapter 'BrowserTarget.cs')
            dotnet $csc -nologo -noconfig -nostdlib+ -parallel- -optimize+ -nullable:enable -warnaserror+ -deterministic+ "-out:$target" "-r:$($model.FullName)" "-r:$($runtime.FullName)" @options @references @files
            if ($LASTEXITCODE) { throw 'BrowserWasm backend build failed.' }
        }
        dotnet exec --runtimeconfig (Join-Path $bin 'BrowserCompilerVerification.runtimeconfig.json') $target $output
        if ($LASTEXITCODE) { throw 'BrowserWasm compiler emission failed.' }
        foreach ($hostFile in $targetFiles.Where({ $_.EndsWith('.mjs') })) {
            Copy-Item -LiteralPath (Join-Path $inputRoot $hostFile) -Destination $output
        }
    }
    $hosts = @()
    if (!$NodeOnly) { $hosts = @($Browser) }
    if ($InterceptPage) { $hosts += 'intercept' }
    $failed = @()
    foreach ($selected in $engines) {
        node --wasm-num-compilation-tasks=1 (Join-Path $PSScriptRoot 'verify.mjs') $output $adapter $selected @hosts
        if ($LASTEXITCODE) { $failed += $selected }
    }
    if ($failed.Count) { throw "Verification failed for $($failed -join ', '). Source checks exited $sourceExit." }
} elseif ($execute) {
    throw "No browser inputs produced. Source checks exited $sourceExit."
}
if ($sourceExit -eq 2 -and $RequireParity) { throw 'Parity failed. See the mismatched offsets and unsupported sources above.' }
if ($sourceExit) { throw 'Source, reference or deployment verification failed.' }
