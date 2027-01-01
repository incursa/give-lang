# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Exercise the optional self-hosted compiler with the same .NET and Node tools
# as the checkout. CompilerDirectory is a read-only source directory.
[CmdletBinding()]
param(
    [string]$CompilerDirectory,
    [string]$BrowserBackend,
    [switch]$Standalone,
    [switch]$BatchesOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Windows PowerShell sets $PSScriptRoot after binding parameters with -File.
if (!$PSBoundParameters.ContainsKey('CompilerDirectory')) {
    $CompilerDirectory = Join-Path $PSScriptRoot '../SelfHosting/WasmCompiler'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$compiler = (Resolve-Path -LiteralPath $CompilerDirectory).Path
$library = Join-Path $root 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll'
$hostDll = Join-Path $root 'Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll'
$emitter = Join-Path $root 'Experiments/PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll'
$binary = Join-Path $PSScriptRoot 'Binary'
$text = Join-Path $PSScriptRoot 'ScalarText'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
foreach ($file in @($library,$hostDll,$emitter,"$compiler/host.mjs","$compiler/playground.mjs")) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing input $file" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('give-fields-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)

function Write-EntryPackage($Name, $Entries, $Sources) {
    $flags = foreach ($entry in $Entries) { '--entry'; $entry }
    $data = dotnet $library package @flags @Sources
    if ($LASTEXITCODE) { throw "Failed to compile $Name" }
    [IO.File]::WriteAllBytes("$work/$Name.json", $utf8.GetBytes(($data -join "`n")))
}

# Use the same source driver as the compiler checks. Compile the driver in
# the local build directory and leave the supplied source trees untouched.
function Write-BrowserTargets($Names, $Backend, [bool]$Standalone) {
    $build = Join-Path $PSScriptRoot ('bin/fields/' + [IO.Path]::GetFileName($work))
    [void][IO.Directory]::CreateDirectory($build)
    $version = (dotnet --version).Trim()
    $entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
    $sdk = $entry.Substring($entry.IndexOf('[') + 1).TrimEnd(']')
    $csc = Join-Path $sdk "$version/Roslyn/bincore/csc.dll"
    $pack = Join-Path (Split-Path $sdk) 'packs/Microsoft.NETCore.App.Ref'
    $framework = Get-ChildItem $pack -Directory -Filter '10.0.*' | Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
    if (!$framework) { throw 'Install the net10.0 targeting pack.' }
    $bin = Split-Path $library
    $runtime = Join-Path $bin 'Monad.Library.runtimeconfig.json'
    $refs = @((Get-ChildItem (Join-Path $framework.FullName 'ref/net10.0/*.dll')).FullName)
    $assemblies = Get-Item -LiteralPath "$bin/Monad.Computation.dll","$bin/Monad.Runtime.dll"
    foreach ($assembly in $assemblies) {
        $refs += $assembly.FullName
        [IO.File]::WriteAllBytes((Join-Path $build $assembly.Name), [IO.File]::ReadAllBytes($assembly.FullName))
    }
    $options = @('-nologo','-noconfig','-nostdlib+','-parallel-','-nullable:enable','-warnaserror+','-deterministic+')
    $options += @($refs | ForEach-Object { "-r:$_" })
    if ($Standalone) { $options += '-define:STANDALONE' }
    $imports = Join-Path $work 'Imports.cs'
    $usings = 'global using System; global using System.IO; global using System.Collections.Generic; global using System.Linq;'
    [IO.File]::WriteAllBytes($imports, $utf8.GetBytes($usings))
    $files = @((Get-ChildItem -LiteralPath $Backend -File -Filter 'BrowserWasm*.cs').FullName)
    $files += @("$Backend/WasmEncoding.cs","$compiler/BrowserTarget.cs",$imports)
    $target = Join-Path $build 'BrowserTarget.dll'
    dotnet $csc @options "-out:$target" @files
    if ($LASTEXITCODE) { throw 'Browser backend compilation failed' }
    foreach ($name in $Names) {
        $dir = Join-Path $work $name
        [void][IO.Directory]::CreateDirectory($dir)
        [IO.File]::WriteAllBytes("$dir/browser.json", [IO.File]::ReadAllBytes("$work/$name.json"))
        dotnet exec --runtimeconfig $runtime $target $dir
        if ($LASTEXITCODE) { throw "Browser Wasm emission failed for $name" }
    }
}

function Write-IntegerKernels {
    # The adapter asks PlanWasm for the third step of each two-input plan.
    $exports = foreach ($op in 'Add','Sub','Mul','Mod','Less') {
        $steps = foreach ($id in 1,2,3) {
            $a = [ordered]@{id=$id; form='argument'; name='Parameter'; type='int'; inputs=@(); literal=($id-1)
                            effect='pure'; resource=$null; guards=@(); after=@()}
            if ($id -eq 3) { $a.form='apply'; $a.name=$op; $a.inputs=@(1,2); $a.literal=$null }
            @{previous=$null; activity=$a}
        }
        @{name=$op; plan=@{steps=$steps; result=3; roots=@(3)}}
    }
    $doc = @{schema='monad.computation.v1'; exports=$exports}
    $json = ConvertTo-Json -InputObject $doc -Depth 10 -Compress
    [IO.File]::WriteAllBytes("$work/integers.json", $utf8.GetBytes($json))
    dotnet $emitter build "$work/integers.json" "$work/integers.wasm"
    if ($LASTEXITCODE) { throw 'PlanWasm integer compilation failed' }
}

Write-IntegerKernels
Write-EntryPackage 'reference' @('DigitProbe.main') @("$compiler/Digit.gv","$compiler/DigitProbe.gv")
Write-EntryPackage 'digit' @('FieldStep.main') @("$binary/ByteFields.gv","$binary/checks/FieldStep.gv")
foreach ($name in 'reference','digit') {
    dotnet $library compile-plan --target wasm "$work/$name.json" "$work/$name"
    if ($LASTEXITCODE) { throw "Could not emit $name" }
}

$frontend = @("$root/examples/collections/Stack.gv","$text/Positions.gv",
              "$compiler/../Lexer.gv","$compiler/../Assemble.gv","$compiler/../Parser.gv",
              "$compiler/Digit.gv","$compiler/Wasm.gv","$compiler/Compiler.gv")
$entries = @('Browser.main','Playground.ErrorOffset')
$fields = @("$binary/ByteFields.gv","$binary/ByteSequence.gv")
$names = @('batch','bulk')
Write-EntryPackage 'batch' $entries ($frontend + $fields + @("$text/DecimalDigits.gv","$binary/checks/ReadingBatch.gv"))
Write-EntryPackage 'bulk' $entries ($frontend + $fields + @("$binary/ScalarWords.gv","$binary/checks/BulkUse.gv"))
if (!$BatchesOnly) {
    $names += @('original','reply','literal')
    Write-EntryPackage 'original' $entries ($frontend + "$compiler/Browser.gv")
    $client = $fields + @("$text/TextWindow.gv","$binary/checks/SourceReply.gv")
    Write-EntryPackage 'reply' $entries ($frontend + $client)
    Write-EntryPackage 'literal' $entries ($frontend + $fields + @("$binary/ScalarWords.gv","$binary/checks/LiteralUse.gv"))
}
$arguments = @($work,$compiler,$hostDll)
if ($BrowserBackend) {
    $backend = (Resolve-Path -LiteralPath $BrowserBackend).Path
    Write-BrowserTargets $names $backend $Standalone.IsPresent
    $arguments += $backend
    if ($Standalone) { $arguments += '--standalone' }
} elseif ($Standalone) {
    throw 'Specify -BrowserBackend for standalone checks.'
}
if ($BatchesOnly) { $arguments += '--batches' }
node "$binary/checks/browser-check.mjs" @arguments
if ($LASTEXITCODE) { throw 'Browser integration checks failed' }
Write-Output "Verified packages and Wasm files in $work"
