# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Take the dedicated worker from a trusted Give compiler build, unchanged.
[CmdletBinding(DefaultParameterSetName = 'Directory')]
param(
    [Parameter(Mandatory)] [string] $Page,
    [ValidateNotNullOrEmpty()] [string] $BrowserArtifacts,
    [Parameter(Mandatory, ParameterSetName = 'Directory')] [string] $Destination,
    [Parameter(Mandatory, ParameterSetName = 'Archive')] [string] $Archive
)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$inputFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Page)
$toZip = $PSCmdlet.ParameterSetName -eq 'Archive'
$target = if ($toZip) { $Archive } else { $Destination }
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($target)
if ($toZip -and [IO.Path]::GetExtension($output) -ne '.zip') { throw 'Expected a .zip archive name.' }
if (Test-Path -LiteralPath $output) { throw "Destination already exists. $output" }
$parent = [IO.Path]::GetDirectoryName($output)
if (![IO.Directory]::Exists($parent)) { throw "Missing destination parent. $parent" }
if (![IO.File]::Exists($inputFile)) { throw "Missing compiler page. $inputFile" }

function Get-GiveDigest([byte[]] $Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

# Match only the producer's inert script. Never copy the UI or evaluate the page.
$bytes = [IO.File]::ReadAllBytes($inputFile)
$html = $utf8.GetString($bytes)
$opening = '<script id="worker" type="text/plain">'
$start = $html.IndexOf($opening, [StringComparison]::Ordinal)
if ($start -lt 0 -or $html.LastIndexOf($opening, [StringComparison]::Ordinal) -ne $start) {
    throw 'Expected exactly one Give worker script in the offline page.'
}
$start += $opening.Length
$end = $html.IndexOf('</script>', $start, [StringComparison]::Ordinal)
if ($end -le $start) { throw 'Incomplete Give worker script.' }
$worker = $html.Substring($start, $end - $start)
if ($worker -cmatch 'GIVE_(RUNTIME|PACKAGE|DIGIT|INTEGERS)') { throw 'Unbuilt Give page template.' }

$client = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'compiler.mjs'), $utf8).Replace([string][char]13, '')
$clientHash = Get-GiveDigest $utf8.GetBytes($client)
$workerHash = Get-GiveDigest $utf8.GetBytes($worker)
$assets = [ordered]@{}
$identity = $clientHash + $workerHash
if ($BrowserArtifacts) {
    # A build can contain both targets. Follow the page's entry point and
    # hash only its runtime files in ordinal filename order.
    $standalone = $worker.Contains('return createStandaloneCompiler(')
    $pair = $worker.Contains('return createWasmCompiler(')
    if ($standalone -eq $pair) { throw 'Expected exactly one BrowserWasm compiler entry in the page.' }
    if ($standalone) {
        $runtime = 'standaloneWasm'
        $names = @('BrowserWasm.Standalone.mjs', 'give-compiler.wasm', 'playground.mjs')
    } else {
        $runtime = 'browserWasm'
        $names = @('BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'offset.wasm', 'playground.mjs')
    }
    $source = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BrowserArtifacts)
    foreach ($name in $names) {
        $file = Join-Path $source $name
        if (![IO.File]::Exists($file)) { throw "Missing browser artifact. $name" }
        $assets[$name] = Get-GiveDigest ([IO.File]::ReadAllBytes($file))
        $identity += $assets[$name]
    }
}
$version = Get-GiveDigest $utf8.GetBytes($identity)
$manifest = [ordered]@{
    schema = 'give.playground.compiler.v1'
    module = "./$version/compiler.mjs"
    worker = "./$version/compiler.worker.js"
    moduleSha256 = $clientHash
    workerSha256 = $workerHash
    pageSha256 = Get-GiveDigest $bytes
}

$stage = Join-Path $parent ('.give-compiler-' + [guid]::NewGuid().ToString('N'))
try {
    $files = Join-Path $stage $version
    [void][IO.Directory]::CreateDirectory($files)
    [IO.File]::WriteAllText((Join-Path $files 'compiler.worker.js'), $worker, $utf8)
    [IO.File]::WriteAllText((Join-Path $files 'compiler.mjs'), $client, $utf8)
    $entries = @('compiler.json', "$version/compiler.mjs", "$version/compiler.worker.js")
    # Notices travel with each package, independently of the executable cache key.
    foreach ($path in '../../LICENSE', '../../NOTICE', '../ConsolePortable/Unicode-LICENSE.txt') {
        $name = [IO.Path]::GetFileName($path)
        [IO.File]::Copy((Join-Path $PSScriptRoot $path), (Join-Path $stage $name))
        $entries += $name
    }
    if ($BrowserArtifacts) {
        $folder = Join-Path $files 'wasm'
        [void][IO.Directory]::CreateDirectory($folder)
        foreach ($name in $assets.Keys) {
            [IO.File]::Copy((Join-Path $source $name), (Join-Path $folder $name))
            $entries += "$version/wasm/$name"
        }
        $manifest[$runtime] = [ordered]@{ url = "./$version/wasm/"; sha256 = $assets }
    }
    $json = ConvertTo-Json -InputObject $manifest -Depth 4 -Compress
    [IO.File]::WriteAllText((Join-Path $stage 'compiler.json'), $json, $utf8)
    & node (Join-Path $PSScriptRoot 'check-compiler.mjs') $stage $inputFile
    if ($LASTEXITCODE) { throw 'Give compiler check failed.' }
    if ($toZip) {
        Add-Type -AssemblyName System.IO.Compression
        $zipPath = Join-Path $stage 'compiler.zip'
        # Finish the central directory before writing to a mapped drive.
        $buffer = [IO.MemoryStream]::new()
        try {
            $zip = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
            try {
                # Fixed order, forward slashes and the first representable ZIP date.
                foreach ($name in $entries) {
                    $entry = $zip.CreateEntry($name)
                    $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                    $content = [IO.File]::ReadAllBytes((Join-Path $stage $name))
                    $stream = $entry.Open()
                    try { $stream.Write($content, 0, $content.Length) } finally { $stream.Dispose() }
                }
            } finally { $zip.Dispose() }
            [IO.File]::WriteAllBytes($zipPath, $buffer.ToArray())
        } finally { $buffer.Dispose() }
        [IO.File]::Move($zipPath, $output)
        Write-Output $output
    } else {
        [IO.Directory]::Move($stage, $output)
        Write-Output (Join-Path $output 'compiler.json')
    }
} finally {
    if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $true) }
}
