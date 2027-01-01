# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run after a Release build of Experiments/Library. The host calls one fixed
# Give method directly, so trimming has no reflective entry points to preserve.
param([switch]$JitOnly, [string]$OtherDotNet, [string]$NativeRid)

$ErrorActionPreference = 'Stop'
if ($JitOnly -and $NativeRid) { throw 'A native target requires the Native AOT run.' }
$tool = Join-Path $PSScriptRoot '../../Library/bin/Release/net10.0/Monad.Library.dll'
$bcl = Join-Path $PSScriptRoot '../../TypesBcl/Binary'
$binary = 'BitOperations', 'Endian', 'TypedEndian', 'Reinterpret' |
    ForEach-Object { Join-Path $bcl "$_.gv" }
$project = Join-Path $PSScriptRoot 'Portability.csproj'
$utf8 = [Text.UTF8Encoding]::new($false)

function Invoke-CheckedProgram([string]$program) {
    & $program @args
    if ($LASTEXITCODE -ne 0) { throw "$program exited with $LASTEXITCODE." }
}

function Get-Digest([string]$path) {
    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
}

$previous = $env:DOTNET_EnableHWIntrinsic
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = (New-Item -ItemType Directory -Path (Join-Path $temp "give-cpu-$([guid]::NewGuid())")).FullName
try {
    $model = Join-Path $work 'packet.json'
    $package = Invoke-CheckedProgram dotnet $tool package --entry Packet.main "$PSScriptRoot/Packet.gv" @binary
    [IO.File]::WriteAllText($model, ($package -join "`n"), $utf8)
    $plan = Get-Digest $model

    # The same model must also work with only an incompatible ISA in the catalog.
    $foreign = if ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -eq 'Arm64') { 'x64' } else { 'arm64' }
    $feature = if ($foreign -eq 'x64') { 'ssse3' } else { 'advsimd' }
    $catalog = Join-Path $work 'foreign.json'
    $target = @{ architecture = $foreign; features = @('vector128', $feature)
                 minimumBytes = 64; wordVectors = 4; maxElementNodes = 12 }
    $json = @{ schema = 'give.cpu.v1'; targets = @($target) } | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText($catalog, $json, $utf8)

    foreach ($profile in 'default', $foreign) {
        $dir = Join-Path $work $profile
        $kernel = Join-Path $dir 'kernel'
        $options = @()
        if ($profile -eq $foreign) { $options = @('--cpu-catalog', $catalog) }
        Invoke-CheckedProgram dotnet $tool build-arrays $model $kernel @options
        $api = Get-Content -LiteralPath "$kernel/api.json" -Raw | ConvertFrom-Json
        $image = Get-Digest "$kernel/GiveArrays.dll"
        if ($api.planSha256 -ne $plan -or $api.assemblySha256 -ne $image -or $api.columns.Count -ne 2) {
            throw 'Unexpected model or CIL identity.'
        }
        $expected = if ($profile -eq 'default') { 'arm64,x64' } else { $foreign }
        foreach ($column in $api.columns) {
            if (!$column.fused -or ($column.vectorPaths.architecture -join ',') -ne $expected) {
                throw "Unexpected vector paths for $profile."
            }
        }

        # Build-machine features must have no effect on the generated CIL.
        $env:DOTNET_EnableHWIntrinsic = '0'
        Invoke-CheckedProgram dotnet $tool build-arrays $model "$dir/disabled" @options
        $env:DOTNET_EnableHWIntrinsic = $previous
        if ((Get-Digest "$dir/disabled/GiveArrays.dll") -ne $image) { throw 'Build host changed the CIL.' }

        $build = @('publish', $project, '-c', 'Release', '-m:1', "-p:KernelDir=$kernel",
                   '--artifacts-path', "$dir/obj", '-v:minimal')
        Invoke-CheckedProgram dotnet @build --no-self-contained '-p:UseAppHost=false' -o "$dir/jit"
        if ((Get-Digest "$dir/jit/GiveArrays.dll") -ne $image) { throw 'Wrong JIT input.' }
        $managed = "$dir/jit/Portability.dll"
        Invoke-CheckedProgram dotnet $managed jit $profile
        $env:DOTNET_EnableHWIntrinsic = '0'
        Invoke-CheckedProgram dotnet $managed disabled $profile
        $env:DOTNET_EnableHWIntrinsic = $previous
        if ($OtherDotNet) {
            Invoke-CheckedProgram $OtherDotNet $tool build-arrays $model "$dir/other" @options
            if ((Get-Digest "$dir/other/GiveArrays.dll") -ne $image) { throw 'Other runtime changed the CIL.' }
            Invoke-CheckedProgram $OtherDotNet $managed jit $profile
        }

        if (!$JitOnly) {
            # Use the SDK's target baseline. Never specialize for the build host.
            $targetOptions = @('--use-current-runtime')
            $expectedRid = @()
            if ($NativeRid) {
                $targetOptions = @('-r', $NativeRid)
                $expectedRid = @($NativeRid)
            }
            Invoke-CheckedProgram dotnet @build @targetOptions '-p:PublishAot=true' '-p:IlcInstructionSet=' -o "$dir/native"
            if ((Get-Digest "$kernel/GiveArrays.dll") -ne $image -or (Test-Path "$dir/native/GiveArrays.dll")) {
                throw 'Unexpected Native AOT kernel input or output.'
            }
            $exe = if ($env:OS -eq 'Windows_NT') { 'Portability.exe' } else { 'Portability' }
            Invoke-CheckedProgram "$dir/native/$exe" aot $profile @expectedRid
        }
        Write-Output "Verified $profile CIL $image for plan $plan"
    }
}
finally {
    $env:DOTNET_EnableHWIntrinsic = $previous
    if ((Resolve-Path -LiteralPath $work).ProviderPath -eq $work -and
        [IO.Path]::GetDirectoryName($work) -eq $temp.TrimEnd([IO.Path]::DirectorySeparatorChar)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
