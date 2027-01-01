# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

[CmdletBinding()]
param(
    [ValidateSet('StandardLibrary', 'Records', 'Generics', IgnoreCase = $false)]
    [string]$Comparison,
    [switch]$NoBuild,
    [switch]$Standalone,
    [string]$Source,
    [string]$OutFile,
    [string]$Page,
    [string]$BrowserBackend,
    [string]$ArtifactsPath
)

$ErrorActionPreference = 'Stop'
if ([bool]$Source -ne [bool]$OutFile) { throw 'Supply both -Source and -OutFile.' }
if ($Page -and $Source) { throw 'Use -Page for the offline demo or -Source and -OutFile for a single program.' }
if ($Page -and (Test-Path -LiteralPath $Page)) { throw "Output already exists: $Page" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$library = Join-Path $root 'Experiments/Library'
if (!$BrowserBackend -and (Test-Path -LiteralPath (Join-Path $library 'BrowserWasm.cs'))) {
    $BrowserBackend = $library
}
if ($Standalone -and ($Source -or !$BrowserBackend)) {
    throw 'Use -Standalone with the BrowserWasm backend to generate the compiler, without -Source or -OutFile.'
}
if ($BrowserBackend) {
    $BrowserBackend = (Resolve-Path -LiteralPath $BrowserBackend).Path
    $required = @('BrowserWasm.cs','BrowserWasm.mjs','WasmEncoding.cs')
    if ($Standalone) { $required += @('BrowserWasm.Standalone.cs','BrowserWasm.Standalone.mjs') }
    foreach ($file in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $BrowserBackend $file) -PathType Leaf)) { throw "Missing browser backend file $file" }
    }
}
$name = 'give-wasm-' + [Guid]::NewGuid().ToString('N')
$work = Join-Path ([IO.Path]::GetTempPath()) $name
$build = $work
if ($ArtifactsPath) {
    $work = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
    if (Test-Path -LiteralPath $work) { throw "Artifact directory already exists: $work" }
    # The artifact directory can be on a share that doesn't allow .NET assembly loading.
    $build = Join-Path $PSScriptRoot "bin/Release/$name"
    [void][IO.Directory]::CreateDirectory($build)
    Write-Output "Evidence $work"
}
[void][IO.Directory]::CreateDirectory($work)
if (!$env:DOTNET_PROCESSOR_COUNT) { $env:DOTNET_PROCESSOR_COUNT = '2' }
$resolvedWork = (Resolve-Path -LiteralPath $work).Path

try {
    # Reuse the Release compiler and runtime. Compile the small test driver with
    # the installed SDK so it needs no separate project, restore or package feed.
    $bin = Join-Path $root 'Experiments/Library/bin/Release/net10.0'
    $lib = Join-Path $bin 'Monad.Library.dll'
    if (!$NoBuild) {
        dotnet build (Join-Path $root 'Experiments/Library') -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
        if ($LASTEXITCODE) { throw 'Release Library build failed' }
    }
    if (!(Test-Path -LiteralPath $lib)) { throw 'Build the Release Library first.' }
    $version = (dotnet --version).Trim()
    $entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
    $sdk = $entry.Substring($entry.IndexOf('[') + 1).TrimEnd(']')
    $csc = Join-Path $sdk "$version/Roslyn/bincore/csc.dll"
    $pack = Join-Path (Split-Path $sdk) 'packs/Microsoft.NETCore.App.Ref'
    $framework = Get-ChildItem $pack -Directory -Filter '10.0.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$framework) { throw 'Install the net10.0 targeting pack.' }
    $refs = @((Get-ChildItem (Join-Path $framework.FullName 'ref/net10.0/*.dll')).FullName)
    $assemblies = Get-ChildItem $bin -Filter 'Monad.*.dll'
    $refs += @($assemblies.FullName)
    foreach ($assembly in $assemblies) { Copy-Item -LiteralPath $assembly.FullName -Destination $build -Force }
    $options = @('-nologo','-noconfig','-nostdlib+','-parallel-','-nullable:enable','-warnaserror+','-deterministic+')
    $options += @($refs | ForEach-Object { "-r:$_" })
    $runtime = Join-Path $bin 'Monad.Library.runtimeconfig.json'
    $driver = Join-Path $build 'Check.dll'
    $emitter = Join-Path $root 'Experiments/Targets/WasmEmitter.cs'
    $verifier = Join-Path $root 'Simulation/Verifier.cs'
    $selection = @()
    if ($Comparison) { $selection = @('--comparison', $Comparison) }
    $cases = Join-Path $PSScriptRoot 'Comparisons/StandardLibrary/Cases.cs'
    dotnet $csc @options "-out:$driver" $cases $emitter $verifier (Join-Path $PSScriptRoot 'Check.cs')
    if ($LASTEXITCODE) { throw 'Driver compilation failed' }

    if ($Source) {
        $inputPath = (Resolve-Path -LiteralPath $Source).Path
        $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
        if (Test-Path -LiteralPath $destination) { throw "Output already exists: $destination" }
        dotnet exec --runtimeconfig $runtime $driver @selection $root $work $inputPath
        if ($LASTEXITCODE) { throw 'Give refused the source. No file was written.' }
        node (Join-Path $PSScriptRoot 'check.mjs') $work --validate
        if ($LASTEXITCODE) { throw 'Invalid module. No file was written.' }
        [IO.File]::Copy((Join-Path $work 'output.wasm'), $destination, $false)
        Write-Output "Wrote $destination"
    } else {
        # The PlanWasm project is a separate CLI. Compile its two source files
        # unchanged against the same Release dependencies, without restoring it.
        $plan = Join-Path $build 'PlanWasm.dll'
        $implicit = Join-Path $build 'Imports.cs'
        Set-Content -LiteralPath $implicit -Value 'global using System; global using System.IO; global using System.Collections.Generic; global using System.Linq;' -Encoding Ascii
        dotnet $csc @options "-out:$plan" $implicit (Join-Path $root 'Experiments/PlanWasm/Program.cs') (Join-Path $root 'Experiments/PlanWasm/Wasm.cs')
        if ($LASTEXITCODE) { throw 'PlanWasm compilation failed' }
        dotnet exec --runtimeconfig $runtime $driver @selection $root $work
        if ($LASTEXITCODE) { throw 'Give differential or backend probe failed' }
        $checks = Join-Path $PSScriptRoot 'check.mjs'
        $arguments = @($work)
        if ($Comparison -eq 'StandardLibrary') { $arguments += '--standard-library' }
        if ($Page) { $arguments += '--page' }
        if ($BrowserBackend) {
            # Compile the selected unmodified backend sources against the same
            # model and runtime. An explicitly requested target must succeed.
            $browserOptions = @($options | Where-Object { $_ -notlike '*Monad.Library.dll' })
            if ($Standalone) { $browserOptions += '-define:STANDALONE' }
            $files = @((Get-ChildItem -LiteralPath $BrowserBackend -File -Filter 'BrowserWasm*.cs').FullName)
            $files += @((Join-Path $BrowserBackend 'WasmEncoding.cs'), (Join-Path $PSScriptRoot 'BrowserTarget.cs'), $implicit)
            $target = Join-Path $build 'BrowserTarget.dll'
            dotnet $csc @browserOptions "-out:$target" @files
            if ($LASTEXITCODE) { throw 'Browser backend compilation failed' }
            dotnet exec --runtimeconfig $runtime $target $work
            if ($LASTEXITCODE) { throw 'Browser Wasm emission failed' }
            Copy-Item -LiteralPath (Join-Path $BrowserBackend 'BrowserWasm.mjs') -Destination $work
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'compiler.mjs') -Destination $work
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'playground.mjs') -Destination $work
            $arguments += '--browser'
            if ($Standalone) {
                Copy-Item -LiteralPath (Join-Path $BrowserBackend 'BrowserWasm.Standalone.mjs') -Destination $work
                $arguments += '--standalone'
                if (!$Comparison) { $arguments += '--diagnostics' }
            }
        }
        node $checks @arguments
        if ($LASTEXITCODE) { throw 'Node WebAssembly checks failed' }
        if ($Page) {
            $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Page)
            [IO.File]::Copy((Join-Path $work 'playground.html'), $destination, $false)
            Write-Output "Wrote $destination"
        }
    }
} finally {
    # Only flat, test-owned files live here. Don't follow links or descend
    # into an unexpected deployment directory.
    if (!$ArtifactsPath -and (Resolve-Path -LiteralPath $work).Path -eq $resolvedWork -and
        !((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Get-ChildItem -LiteralPath $work -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        if (!(Get-ChildItem -LiteralPath $work -Force)) { Remove-Item -LiteralPath $work }
    }
}
