# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Build an import-free numeric example for the playground's prebuilt backend.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $Destination
)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$compiler = Join-Path $PSScriptRoot '../Library/bin/Release/net10.0/Monad.Library.dll'

function Write-GivePlan([string] $File, [string] $Plan) {
    # Windows PowerShell redirects text as UTF-16. Preserve stdout byte for
    # byte because the compiler records the hash of this exact plan.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = 'dotnet'
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    if ($start.PSObject.Properties['ArgumentList']) {
        foreach ($argument in @($compiler, 'project-plan', $File)) {
            $start.ArgumentList.Add($argument)
        }
    } else {
        # Windows filenames cannot include a double quote.
        $start.Arguments = '"{0}" project-plan "{1}"' -f $compiler, $File
    }
    $stream = [IO.File]::Open($Plan, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try {
        $process = [Diagnostics.Process]::Start($start)
        try {
            $process.StandardOutput.BaseStream.CopyTo($stream)
            $process.WaitForExit()
            if ($process.ExitCode -ne 0) { throw 'Give project compilation failed.' }
        } finally { $process.Dispose() }
    } finally { $stream.Dispose() }
}

$sourcePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Source)
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $output) { throw "Destination already exists. Choose a new directory. $output" }
$parent = [IO.Path]::GetDirectoryName($output)
if (![IO.Directory]::Exists($parent)) { throw "Missing destination parent. $parent" }
if (![IO.File]::Exists($compiler)) { throw 'Build Experiments/Library in Release first.' }
if (![IO.File]::Exists($sourcePath)) { throw "Missing Give source. $sourcePath" }
if (![IO.File]::Exists("$sourcePath.json")) { throw "Missing Give project. $sourcePath.json" }

$id = [Guid]::NewGuid().ToString('N')
$scratch = Join-Path ([IO.Path]::GetTempPath()) "give-example-$id"
$stage = Join-Path $parent ".give-playground-$id"
try {
    # The displayed text and the model must come from the same saved bytes.
    [void][IO.Directory]::CreateDirectory($scratch)
    $saved = Join-Path $scratch ([IO.Path]::GetFileName($sourcePath))
    [IO.File]::Copy($sourcePath, $saved)
    [IO.File]::Copy("$sourcePath.json", "$saved.json")
    $project = [IO.File]::ReadAllText("$saved.json", $utf8) | ConvertFrom-Json
    if ($project.schema -cne 'give.project.v3' -or $project.source -cne [IO.Path]::GetFileName($saved)) {
        throw 'Expected a give.project.v3 manifest naming the selected source.'
    }
    $plan = Join-Path $scratch 'plan.json'
    Write-GivePlan $saved $plan
    [void][IO.Directory]::CreateDirectory($stage)
    $image = Join-Path $stage 'image'
    & dotnet $compiler compile-plan --target wasm $plan $image
    if ($LASTEXITCODE -ne 0) { throw 'Give WebAssembly compilation failed.' }
    $api = [IO.File]::ReadAllText((Join-Path $image 'api.json'), $utf8) | ConvertFrom-Json
    if ($api.program -cne 'numeric' -or $api.input -cne 'int' -or $api.output -cne 'int') {
        throw 'The playground requires a numeric int main(int) program.'
    }
    $digest = (Get-FileHash -LiteralPath (Join-Path $image 'GiveNumeric.wasm') -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.Directory]::Move($image, (Join-Path $stage $digest))
    $program = [ordered]@{
        url = "./$digest/GiveNumeric.wasm"
        source = [IO.File]::ReadAllText($saved, $utf8)
    }
    $json = ConvertTo-Json -InputObject $program -Compress
    [IO.File]::WriteAllText((Join-Path $stage 'program.json'), $json, $utf8)
    & node (Join-Path $PSScriptRoot 'check.cjs') $stage $saved $plan
    if ($LASTEXITCODE -ne 0) { throw 'Playground package check failed.' }
    [IO.Directory]::Move($stage, $output)
    Write-Output (Join-Path $output 'program.json')
} finally {
    # Only this invocation's private scratch and unpublished staging tree.
    foreach ($dir in @($scratch, $stage)) {
        if ([IO.Directory]::Exists($dir)) { [IO.Directory]::Delete($dir, $true) }
    }
}
