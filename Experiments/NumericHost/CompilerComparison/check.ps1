# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

[CmdletBinding()]
param(
    [string]$FixtureRoot,
    [string]$BrowserBackend,
    [switch]$Standalone,
    [switch]$ControlFlow,
    [switch]$TextLiterals,
    [switch]$TailCalls,
    [switch]$NestedRecords,
    [string]$NativeAotVersion
)

$ErrorActionPreference = 'Stop'
if ($PSBoundParameters.ContainsKey('NativeAotVersion')) {
    if ($NativeAotVersion -cnotmatch '^10\.0\.(0|[1-9][0-9]*)$') {
        throw 'Specify a .NET 10 pack version, for example 10.0.16.'
    }
    if ($env:OS -ne 'Windows_NT' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
        throw 'The offline Native AOT comparison requires a Windows x64 host.'
    }
    $packRoot = $env:NUGET_PACKAGES
    if (!$packRoot) { $packRoot = Join-Path $HOME '.nuget/packages' }
    $required = @(
        "microsoft.dotnet.ilcompiler/$NativeAotVersion/build/Microsoft.NETCore.Native.targets",
        "microsoft.net.illink.tasks/$NativeAotVersion/build/Microsoft.NET.ILLink.targets",
        "runtime.win-x64.microsoft.dotnet.ilcompiler/$NativeAotVersion/tools/ilc.exe",
        "microsoft.netcore.app.runtime.nativeaot.win-x64/$NativeAotVersion/runtimes/win-x64"
    )
    foreach ($item in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $packRoot $item))) {
            throw "Missing Native AOT input $item. Supply the matching cached packs."
        }
    }
    $packRoot = (Resolve-Path -LiteralPath $packRoot).Path
}
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
if (!$FixtureRoot) { $FixtureRoot = $root }
if (!$BrowserBackend) { $BrowserBackend = Join-Path $root 'Experiments/Library' }
$fixture = (Resolve-Path -LiteralPath $FixtureRoot).Path
$backend = (Resolve-Path -LiteralPath $BrowserBackend).Path
$frontend = Join-Path $fixture 'Experiments/SelfHosting/WasmCompiler'
$bin = Join-Path $root 'Experiments/Library/bin/Release/net10.0'
$config = Join-Path $bin 'Monad.Library.runtimeconfig.json'
if (!(Test-Path -LiteralPath $config -PathType Leaf)) { throw 'Build the Release Library first.' }
foreach ($file in 'host.mjs','Example.gv','Compiler.gv','Browser.gv','Digit.gv','DigitProbe.gv','Wasm.gv') {
    if (!(Test-Path -LiteralPath (Join-Path $frontend $file) -PathType Leaf)) {
        throw "Missing $file in $frontend. Supply -FixtureRoot with the Give browser compiler."
    }
}
foreach ($file in 'BrowserWasm.cs','BrowserWasm.mjs','WasmEncoding.cs') {
    if (!(Test-Path -LiteralPath (Join-Path $backend $file) -PathType Leaf)) {
        throw "Missing $file in $backend. Supply -BrowserBackend with the browser Wasm emitter."
    }
}

if ($Standalone) {
    foreach ($file in 'BrowserWasm.Standalone.cs','BrowserWasm.Standalone.mjs') {
        if (!(Test-Path -LiteralPath (Join-Path $backend $file) -PathType Leaf)) {
            throw "Missing $file in $backend. Supply the standalone Wasm backend."
        }
    }
}

# Keep assemblies on an executable filesystem. The model, Wasm modules
# and negative controls only need a writable temporary directory.
$id = [Guid]::NewGuid().ToString('N')
$work = Join-Path ([IO.Path]::GetTempPath()) "give-compiler-$id"
$build = Join-Path $PSScriptRoot "bin/Release/$id"
$app = Join-Path $build 'app'
[void][IO.Directory]::CreateDirectory($work)
[void][IO.Directory]::CreateDirectory($app)
Write-Output "Artifacts $work"
Write-Output "Assemblies $build"

# Use the installed SDK without restoring packages or compiling the solution.
$version = (dotnet --version).Trim()
$entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
if (!$entry) { throw 'A .NET SDK is required.' }
$sdk = $entry.Substring($entry.IndexOf('[') + 1).TrimEnd(']')
$csc = Join-Path $sdk "$version/Roslyn/bincore/csc.dll"
$pack = Join-Path (Split-Path -Parent $sdk) 'packs/Microsoft.NETCore.App.Ref'
$framework = Get-ChildItem -LiteralPath $pack -Directory -Filter '10.0.*' |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$framework) { throw 'Install the .NET 10 targeting pack.' }
$options = @('-nologo','-noconfig','-nostdlib+','-parallel-','-optimize+','-nullable:enable','-warnaserror+','-deterministic+')
$options += @(Get-ChildItem (Join-Path $framework.FullName 'ref/net10.0/*.dll') | ForEach-Object { "-r:$($_.FullName)" })
$dependencies = Get-ChildItem -LiteralPath $bin -File -Filter 'Monad.*.dll'
$references = @($dependencies | ForEach-Object { "-r:$($_.FullName)" })
foreach ($assembly in $dependencies) { Copy-Item -LiteralPath $assembly.FullName -Destination $build }
foreach ($name in 'Seed','Emit','BrowserTarget') {
    Copy-Item -LiteralPath $config -Destination (Join-Path $build "$name.runtimeconfig.json")
}

$seed = Join-Path $build 'Seed.dll'
dotnet $csc @options @references "-out:$seed" (Join-Path $PSScriptRoot 'Seed.cs') (Join-Path $root 'Experiments/PlanWasm/Wasm.cs')
if ($LASTEXITCODE) { throw 'Compiler fixture build failed.' }
dotnet $seed build $fixture $work
if ($LASTEXITCODE) { throw 'Building the Give compiler package failed.' }

# Both backends reopen the same saved package. The CIL emitter needs
# the verifier and private primitive library, never the checked runner.
$support = Join-Path $app 'CompilerSupport.dll'
$image = Join-Path $app 'CompilerImage.dll'
$emit = Join-Path $build 'Emit.dll'
dotnet $csc @options -target:library "-out:$support" (Join-Path $PSScriptRoot 'Operations.cs')
if ($LASTEXITCODE) { throw 'Compiler support build failed.' }
Copy-Item -LiteralPath $support -Destination $build
$computation = Join-Path $bin 'Monad.Computation.dll'
dotnet $csc @options "-r:$computation" "-r:$support" "-out:$emit" (Join-Path $PSScriptRoot 'Emitter.cs') (Join-Path $PSScriptRoot 'EmitProgram.cs')
if ($LASTEXITCODE) { throw 'CIL emitter build failed.' }
dotnet $emit (Join-Path $work 'browser.json') $image
if ($LASTEXITCODE) { throw 'Compiler CIL emission failed.' }

# Build the unmodified Wasm backend separately so its source can come
# from another checkout without introducing a second Library reference.
$browserRefs = @($references | Where-Object { $_ -notlike '*Monad.Library.dll' })
$files = @((Get-ChildItem -LiteralPath $backend -File -Filter 'BrowserWasm*.cs').FullName)
$files += @((Join-Path $backend 'WasmEncoding.cs'), (Join-Path $PSScriptRoot 'WasmTarget.cs'))
if ($Standalone) { $options += '-define:STANDALONE' }
$target = Join-Path $build 'BrowserTarget.dll'
dotnet $csc @options @browserRefs "-out:$target" @files
if ($LASTEXITCODE) { throw 'Browser Wasm emitter build failed.' }
dotnet $target $work
if ($LASTEXITCODE) { throw 'Browser Wasm emission failed.' }

# Compile the C# consumer without any compiler or model dependencies.
$client = Join-Path $app 'Compare.dll'
dotnet $csc @options "-r:$support" "-r:$image" "-out:$client" (Join-Path $PSScriptRoot 'Compare.cs')
if ($LASTEXITCODE) { throw 'Standalone C# client build failed.' }
Copy-Item -LiteralPath $config -Destination (Join-Path $app 'Compare.runtimeconfig.json')
$arguments = @($fixture, $backend, $work, $build, $app, $Standalone.IsPresent, $ControlFlow.IsPresent, $TextLiterals.IsPresent)
if ($NativeAotVersion) {
    # The SDK links the JIT inputs in the temporary directory. The native
    # client runs in a fresh executable directory without any managed files.
    $link = Join-Path $work 'link'
    [void][IO.Directory]::CreateDirectory($link)
    $project = Join-Path $link 'Compare.csproj'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NativeAot.proj.in') -Destination $project
    $inputs = @($client, $image, $support)
    $before = @(Get-FileHash -LiteralPath $inputs -Algorithm SHA256)
    dotnet build $project -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false `
        -p:PublishAot=true -p:RuntimeIdentifier=win-x64 -t:LinkNative "-p:PackRoot=$packRoot" `
        "-p:PackVersion=$NativeAotVersion" "-p:ClientDir=$app"
    if ($LASTEXITCODE) { throw 'Native AOT compiler link failed.' }
    foreach ($inputFile in $before) {
        if ((Get-FileHash -LiteralPath $inputFile.Path).Hash -ne $inputFile.Hash) {
            throw "Native AOT input changed during linking: $($inputFile.Path)"
        }
    }
    $native = Join-Path $build 'native'
    [void][IO.Directory]::CreateDirectory($native)
    Copy-Item -LiteralPath (Join-Path $link 'bin/native/Compare.exe') -Destination $native
    $arguments += $native
}
if ($TailCalls) { $arguments += '--tail-calls' }
if ($NestedRecords) { $arguments += '--nested-records' }
node (Join-Path $PSScriptRoot 'check.mjs') @arguments
if ($LASTEXITCODE) { throw 'Compiler comparison failed.' }
