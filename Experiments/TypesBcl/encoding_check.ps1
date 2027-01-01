# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run from the checkout after building Library and RequestHost in Release.
[CmdletBinding()]
param([ValidateSet('All', 'Words', 'Text', 'Writers', 'Applications', 'Portable', 'Sequences')][string]$Group = 'All')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$library = Join-Path $root 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll'
$requestHost = Join-Path $root 'Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$work = Join-Path ([IO.Path]::GetTempPath()) ('give-encoding-' + [Guid]::NewGuid().ToString('N'))
$rows = [Collections.Generic.List[object]]::new()
$modules = [Collections.Generic.List[object]]::new()

function Invoke-CheckedProcess($Tool, [string[]]$Arguments, [string]$Payload = '', $Reject = '') {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Tool
    $start.WorkingDirectory = $root
    $start.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $utf8
    $start.StandardErrorEncoding = $utf8
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errorText = $process.StandardError.ReadToEndAsync()
        $bytes = $utf8.GetBytes($Payload)
        $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
        $process.StandardInput.Close()
        if (!$process.WaitForExit(300000)) {
            $process.Kill()
            throw "Timeout running $Tool $($Arguments[0])"
        }
        if ($Reject) {
            if ($process.ExitCode -ne 1 -or $output.Result -or !$errorText.Result.Contains($Reject)) {
                throw "Expected $Reject. Received $($errorText.Result)"
            }
        } elseif ($process.ExitCode -ne 0) {
            throw "$Tool exited with $($process.ExitCode). $($errorText.Result)"
        }
        return $output.Result
    } finally {
        $process.Dispose()
    }
}

function New-PinnedModule($Name, $Sources, $Dependencies = @()) {
    $copies = foreach ($source in $Sources) {
        $file = [IO.Path]::GetFileName($source)
        $copy = Join-Path $work $file
        [IO.File]::Copy($source, $copy)
        $manifest = ConvertTo-Json -Compress -InputObject @{schema='give.project.v3'; source=$file}
        [IO.File]::WriteAllText("$copy.json", $manifest, $utf8)
        $copy
    }
    $path = Join-Path $work "$Name.module"
    $data = Invoke-CheckedProcess dotnet (@($library, 'pack') + $Dependencies + $Name + $copies)
    [IO.File]::WriteAllBytes($path, $utf8.GetBytes($data))
    return @('--module', $path, (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant())
}

function ConvertTo-Wire($Value) {
    if ($Value -is [byte[]]) { return [Convert]::ToBase64String($Value) }
    if ($null -eq $Value -or $Value -is [bool] -or $Value -is [Collections.IDictionary]) { return $Value }
    return [string]$Value
}

function New-Result($Type, $Fields) {
    $values = [ordered]@{}
    foreach ($key in $Fields.Keys) { $values[$key] = ConvertTo-Wire $Fields[$key] }
    return [ordered]@{type=$Type; fields=$values}
}

function Add-Example($Entry, [object[]]$Values, $Expected, $Failure = $null) {
    $arguments = @(foreach ($v in $Values) { ConvertTo-Wire $v })
    $request = [ordered]@{id=[string]$rows.Count; entry=$Entry; args=$arguments}
    $rows.Add(@{request=$request; expected=(ConvertTo-Wire $Expected); failure=$Failure})
}

function Add-Rejection($Entry, [object[]]$Values, $Failure = 'Contract') {
    Add-Example $Entry $Values $null $Failure
}

function Test-Replies($Plan, $Cases, $Options) {
    $pending = @{}
    $requests = foreach ($row in $Cases) {
        $pending[$row.request.id] = $row
        ConvertTo-Json -Compress -Depth 5 -InputObject $row.request
    }
    $body = ($requests -join "`n") + "`n"
    $result = Invoke-CheckedProcess dotnet (@($requestHost, '--serve', $Plan) + $Options) $body
    foreach ($line in ($result -split '[\r\n]+')) {
        if (!$line) { continue }
        $reply = ConvertFrom-Json -InputObject $line
        $row = $pending[$reply.id]
        if ($null -eq $row) { throw "Unexpected reply $($reply.id)" }
        $pending.Remove($reply.id)
        if ($row.request.entry -like 'ConstantModule.*' -and !$row.failure -and $Options -contains '--checked') {
            $modules.Add(@{name=$row.request.args[0]; value=$row.request.args[1]
                           wide=($row.request.entry -eq 'ConstantModule.Int64'); data=$reply.value})
        }
        [string]$expected = ConvertTo-Json -InputObject $row.expected -Depth 6 -Compress
        [string]$actual = ConvertTo-Json -InputObject $reply.value -Depth 6 -Compress
        if (![string]::Equals($expected, $actual, [StringComparison]::Ordinal) -or $reply.failure -cne $row.failure -or
                $reply.calls.Count -ne 0 -or $null -ne $reply.publication) {
            $request = ConvertTo-Json -InputObject $row.request -Depth 5 -Compress
            $summary = $request.Substring(0,[Math]::Min(180,$request.Length))
            $wanted = $expected.Substring(0,[Math]::Min(160,$expected.Length))
            $received = $line.Substring(0,[Math]::Min(240,$line.Length))
            throw "Request $summary expected $($row.failure) $wanted received $received"
        }
    }
    if ($pending.Count -gt 0) { throw "Missing $($pending.Count) replies" }
}

# Determine the smallest signed or unsigned interval containing the input,
# then extract its seven-bit groups using arbitrary-precision arithmetic.
function ConvertTo-Leb([bigint]$Value, [bool]$Signed, [int]$Width = 0) {
    if (!$Width) {
        $Width = 1
        $limit = if ($Signed) { [bigint]64 } else { [bigint]128 }
        while ($Value -ge $limit -or $Value -lt -$limit) {
            $limit *= 128
            $Width++
        }
    }
    $data = [byte[]]::new($Width)
    for ($i = 0; $i -lt $Width; $i++) {
        $data[$i] = [byte](($Value -shr (7 * $i)) -band 127)
        if ($i + 1 -lt $Width) { $data[$i] = $data[$i] -bor 128 }
    }
    return ,$data
}

function Add-WordExamples {
    $random = [Random]::new(1988)
    foreach ($bits in 32,64) {
        $width = if ($bits -eq 32) { 5 } else { 10 }
        foreach ($signed in $true,$false) {
            $kind = if ($signed) { "Signed$bits" } else { "Unsigned$bits" }
            $type = if ($signed) { "Signed" } else { "Unsigned" }
            $read = "WordUse.$kind"
            $emit = "WordUse.Emit$kind"
            $limit = [bigint]::Pow(2, $bits - [int]$signed)
            $minimum = if ($signed) { -$limit } else { [bigint]0 }
            $samples = [Collections.Generic.HashSet[bigint]]::new()
            foreach ($edge in @($minimum, ($limit - 1), 0, 1, 624485)) {
                [void]$samples.Add($edge)
            }
            for ($i = 1; $i -lt $width; $i++) {
                $boundary = [bigint]::Pow(2, 7 * $i - [int]$signed)
                foreach ($delta in -1,0,1) {
                    [void]$samples.Add($boundary + $delta)
                    if ($signed) { [void]$samples.Add(-$boundary + $delta) }
                }
            }
            $digits = [byte[]]::new($bits / 8)
            for ($i = 0; $i -lt 48; $i++) {
                $random.NextBytes($digits)
                $n = [bigint]::new($digits)
                if (!$signed -and $n -lt 0) { $n += $limit }
                [void]$samples.Add($n)
            }
            foreach ($n in $samples) {
                $word = ConvertTo-Leb $n $signed
                Add-Example $emit @($n,$false,0) $word
                Add-Example $emit @($n,$true,$word.Length) $word
                Add-Rejection $emit @($n,$true,($word.Length - 1))
                foreach ($size in @($word.Length,$width) | Select-Object -Unique) {
                    $padded = ConvertTo-Leb $n $signed $size
                    if ($size -gt $word.Length) { Add-Example $emit @($n,$true,$size) $padded }
                    $field = [byte[]](@(255,0) + $padded + 128)
                    Add-Example $read @($field,2) (New-Result $type ([ordered]@{value=$n; next=(2+$size)}))
                }
            }
            foreach ($badWidth in @([int]::MinValue,-1,0,($width + 1),[int]::MaxValue)) {
                Add-Rejection $emit @(0,$true,$badWidth)
            }
            foreach ($offset in @([int]::MinValue,-1,1,[int]::MaxValue)) {
                Add-Rejection $read @([byte[]](0),$offset)
            }
            for ($i = 0; $i -le $width; $i++) {
                Add-Rejection $read @([byte[]](@(128) * $i),0)
            }
            # Exhaust all possible last bytes, including continued groups
            # followed by a valid zero that must not rescue an overlong word.
            for ($tail = 0; $tail -le 255; $tail++) {
                $data = [byte[]](@(128) * ($width - 1) + $tail + 0)
                $top = if ($signed -and $tail -ge 64) { $tail - 128 } else { $tail }
                $value = [bigint]$top -shl (7 * ($width - 1))
                if ($tail -lt 128 -and $value -ge $minimum -and $value -lt $limit) {
                    Add-Example $read @($data,0) (New-Result $type ([ordered]@{value=$value; next=$width}))
                    Add-Example WriterUse.Next @($data,0,($bits -eq 64),$signed) $width
                } else {
                    Add-Rejection $read @($data,0)
                    Add-Rejection WriterUse.Next @($data,0,($bits -eq 64),$signed)
                }
            }
        }
    }
    Add-Rejection WriterUse.Value @([byte[]](128),0)
    Add-Rejection WordUse.Canonical (,[byte[]](128,0))
    Add-Example WordUse.ZigZag (,[byte[]](127)) -64
    Add-Example WordUse.Signed32 @([byte[]](127),0) (New-Result Signed ([ordered]@{value=-1; next=1}))
}

function Add-TextExamples {
    $wide = [char]::ConvertFromUtf32(0x1f3b8)
    $mark = [char]0x301
    $texts = @('', 'a', "$wide`r`n", "a`r`nb`nc`r", "`r`r`n", "`0$wide$mark", "`t$([char]0xa0)$wide`n",
               "`r`n`n`r", "$([char]0x85)a$([char]0x2028)b$([char]0xfeff)", "e$mark$wide$wide", '  ::x')
    foreach ($text in $texts) {
        # Derive scalar boundaries from the original UTF-16 string.
        $offsets = [Collections.Generic.List[int]]::new()
        for ($i = 0; $i -lt $text.Length; $i++) {
            if (![char]::IsLowSurrogate($text[$i])) { $offsets.Add($i) }
        }
        $offsets.Add($text.Length)
        $encoded = [Collections.Generic.List[int]]::new()
        foreach ($unit in $offsets) { $encoded.Add($utf8.GetByteCount($text, 0, $unit)) }
        $end = $offsets.Count - 1
        for ($p = 0; $p -le $end; $p++) {
            $at = $offsets[$p]
            $tail = $text.Substring($at)
            if (!$tail.Length) {
                Add-Rejection NavigationUse.Line @($text,$p)
                Add-Rejection NavigationUse.Next @($text,$p)
            } else {
                $break = [regex]::Match($tail, '\r\n?|\n')
                $length = if ($break.Success) { $break.Index } else { $tail.Length }
                $after = $at + $length + $break.Length
                $value = New-Result Row ([ordered]@{text=$tail.Substring(0,$length); next=$offsets.IndexOf($after); units=$after})
                Add-Example NavigationUse.Line @($text,$p) $value
            }
            foreach ($n in @(-1) + (0..($text.Length + 1)) + [int]::MaxValue) {
                if ($n -lt 0) { Add-Rejection NavigationUse.Available @($text,$p,$n) }
                else { Add-Example NavigationUse.Available @($text,$p,$n) ($n -le $end - $p) }
                if ($n -ge 0 -and $n -lt $end - $p) {
                    $character = $text.Substring($offsets[$p+$n], ($offsets[$p+$n+1] - $offsets[$p+$n]))
                    Add-Example NavigationUse.Ahead @($text,$p,$n) $character
                } else { Add-Rejection NavigationUse.Ahead @($text,$p,$n) }
                if ($n -ge 0 -and $n -le $p) { Add-Example NavigationUse.Back @($text,$p,$n) ($p-$n) }
                else { Add-Rejection NavigationUse.Back @($text,$p,$n) }
                foreach ($back in $true,$false) {
                    $unit = if ($back) { $at - $n } else { $at + $n }
                    if ($n -ge 0 -and $unit -ge 0 -and $unit -le $text.Length -and $offsets.Contains($unit)) {
                        Add-Example NavigationUse.Move @($text,$p,$n,$back) $offsets.IndexOf($unit)
                    } else { Add-Rejection NavigationUse.Move @($text,$p,$n,$back) }
                }
            }
            foreach ($n in @([int]::MinValue,-1) + (0..($encoded[$end] + 1)) + [int]::MaxValue) {
                foreach ($back in $true,$false) {
                    $target = if ($back) { $encoded[$p] - $n } else { $encoded[$p] + $n }
                    if ($n -ge 0 -and $target -ge 0 -and $target -le $encoded[$end] -and $encoded.Contains($target)) {
                        Add-Example NavigationUse.MoveBytes @($text,$p,$n,$back) $encoded.IndexOf($target)
                    } else { Add-Rejection NavigationUse.MoveBytes @($text,$p,$n,$back) }
                }
            }
            foreach ($limit in 0..$end) {
                if ($limit -lt $p) { Add-Rejection NavigationUse.Between @($text,$p,$text,$limit) }
                else { Add-Example NavigationUse.Between @($text,$p,$text,$limit) $text.Substring($at, ($offsets[$limit]-$at)) }
            }
            $rest = $tail.TrimStart()
            $first = $text.Length - $rest.Length
            foreach ($prefix in @($wide,'::','a','x',"e$mark",[string][char]0xfeff)) {
                $matched = if ($rest.StartsWith($prefix, [StringComparison]::Ordinal)) { $prefix } else { '' }
                $value = New-Result Match ([ordered]@{
                    first=$offsets.IndexOf($first); limit=$offsets.IndexOf($first + $matched.Length); text=$matched
                })
                Add-Example NavigationUse.Prefix @($text,$p,$prefix) $value
            }
            Add-Rejection NavigationUse.Prefix @($text,$p,'')
        }
        Add-Rejection NavigationUse.Between @($text,0,($text + '!'),0)
        foreach ($bad in @([int]::MinValue,-1,($end+1),[int]::MaxValue)) {
            Add-Rejection NavigationUse.Move @($text,$bad,0,$false)
            Add-Rejection NavigationUse.Available @($text,$bad,0)
            Add-Rejection NavigationUse.Next @($text,$bad)
        }
    }
}

function Add-WriterExamples {
    $empty = [byte[]]::new(0)
    $prefix = [byte[]](0,1,2,3,4)
    foreach ($capacity in @([int]::MinValue,-1,0,4,1048577,[int]::MaxValue)) {
        Add-Rejection WriterUse.Space @($prefix,$capacity)
    }
    foreach ($capacity in 5,6,1048576) {
        Add-Example WriterUse.Space @($prefix,$capacity) ($capacity - $prefix.Length)
    }
    foreach ($count in 0,1,2,3,7,8,15,16,31,32,127,128,257,1024,8191) {
        $maximum = $prefix.Length + $count
        $bytes = [byte[]]($prefix + (@(171) * $count))
        Add-Example WriterUse.Pad @($prefix,$maximum,$count,171,$false) $bytes
        Add-Rejection WriterUse.Pad @($prefix,($maximum-1),$count,171,$false)
        if ($count -gt 0) {
            $padding = ($count - ($prefix.Length % $count)) % $count
            Add-Example WriterUse.Pad @($prefix,$maximum,$count,0,$true) ([byte[]]($prefix + [byte[]]::new($padding)))
            Add-Example WriterUse.Pad @($empty,0,$count,0,$true) $empty
        }
    }
    foreach ($bad in @([int]::MinValue,-1,[int]::MaxValue)) {
        Add-Rejection WriterUse.Pad @($prefix,10,$bad,0,$false)
        Add-Rejection WriterUse.Pad @($prefix,10,$bad,0,$true)
    }
    Add-Rejection WriterUse.Pad @($prefix,10,0,0,$true)
    Add-Rejection WriterUse.Pad @($prefix,7,8,0,$true)
    foreach ($octet in @([int]::MinValue,-1,256,[int]::MaxValue)) {
        Add-Rejection WriterUse.Pad @($prefix,10,0,$octet,$false)
        Add-Rejection WriterUse.Frame @($prefix,20,$octet,$empty)
    }
    for ($width = 0; $width -le 6; $width++) {
        $value = [byte[]](@(255) * $width)
        foreach ($offset in @([int]::MinValue,-1,0,1,2,3,4,5,6,[int]::MaxValue)) {
            $values = @($prefix,12,$offset,$value)
            if ($offset -lt 0 -or $offset -gt $prefix.Length - $width) {
                Add-Rejection WriterUse.Patch $values
            } else {
                $changed = $prefix.Clone()
                $value.CopyTo($changed,$offset)
                Add-Example WriterUse.Patch $values (New-Result Versions ([ordered]@{
                    before=$prefix; after=$changed; available=7
                }))
            }
        }
    }
    foreach ($length in 0,1,126,127,128,255,16383,16384) {
        $data = [byte[]]::new($length)
        $frame = [byte[]]($prefix + 255 + (ConvertTo-Leb $length $false) + $data)
        Add-Example WriterUse.Frame @($prefix,$frame.Length,255,$data) $frame
        Add-Rejection WriterUse.Frame @($prefix,($frame.Length - 1),255,$data)
    }
    Add-Example WriterUse.Pad @($empty,1048576,1048576,255,$false) ([byte[]](@(255) * 1048576))
    Add-Rejection WriterUse.Pad @($empty,1048576,1048577,0,$false)
}

function New-ConstantBytes($Bits, $Name, $Value, $Reserve) {
    $symbol = $utf8.GetBytes($Name)
    $export = [byte[]](@(1) + (ConvertTo-Leb $symbol.Length $false) + $symbol + @(0,0))
    $kind = if ($Bits -eq 32) { 127 } else { 126 }
    $opcode = if ($Bits -eq 32) { 65 } else { 66 }
    $body = [byte[]](@(0,$opcode) + (ConvertTo-Leb $Value $true) + 11)
    $code = [byte[]](@(1,$body.Length) + $body)
    $width = if ($Reserve) { 5 } else { 0 }
    $header = @(0,97,115,109,1,0,0,0,1,5,1,96,0,1,$kind,3,2,1,0,7)
    return ,([byte[]]($header + (ConvertTo-Leb $export.Length $false) + $export +
                      10 + (ConvertTo-Leb $code.Length $false $width) + $code))
}

function Add-ApplicationExamples {
    $wide = [char]::ConvertFromUtf32(0x1f3b8)
    foreach ($bits in 32,64) {
        $limit = [bigint]::Pow(2, $bits-1)
        $names = @('run','',('x' * 128),"`0$wide",('n' * 123),('n' * 124))
        $i = 0
        foreach ($value in @(-$limit,-624485,-8193,-8192,-65,-64,-1,0,1,63,64,8191,8192,624485,($limit-1))) {
            $name = $names[$i % $names.Count]
            $i++
            foreach ($reserve in $true,$false) {
                $data = New-ConstantBytes $bits $name $value $reserve
                Add-Example "ConstantModule.Int$bits" @($name,$value,$reserve,$data.Length) $data
                Add-Rejection "ConstantModule.Int$bits" @($name,$value,$reserve,($data.Length - 1))
            }
        }
    }
    Add-Rejection ConstantModule.Int32 @('run',1,$false,0)
    Add-Rejection ConstantModule.Int64 @('run',1,$true,1048577)
    foreach ($text in @('',"`n","`r`n`r","a`rb`nc`r`n","`0$wide`r`nx`n`nlast",('x' * 128),($wide * 32))) {
        $lines = [regex]::Split($text, '\r\n?|\n')
        $count = $lines.Length
        if ($lines[-1] -eq '') { $count-- }
        foreach ($change in @([long]::MinValue,-65,-1,0,64,[long]::MaxValue)) {
            $packet = ConvertTo-Leb $change $true
            $log = ''
            $longest = 0
            for ($i = 0; $i -lt $count; $i++) {
                $data = $utf8.GetBytes($lines[$i])
                $longest = [Math]::Max($longest,$data.Length)
                $packet = [byte[]]($packet + (ConvertTo-Leb $data.Length $false) + $data)
                $log += $lines[$i] + "`n"
            }
            Add-Example DeltaLog.WriteLog @($change,$text,$packet.Length) $packet
            Add-Rejection DeltaLog.WriteLog @($change,$text,($packet.Length - 1))
            $value = New-Result Reading ([ordered]@{change=$change; log=$log; lines=$count})
            Add-Example DeltaLog.ReadLog @($packet,$longest) $value
            Add-Rejection DeltaLog.ReadLog @($packet,($longest - 1))
        }
    }
    Add-Rejection DeltaLog.ReadLog @([byte[]]::new(0),10)
    Add-Rejection DeltaLog.ReadLog @([byte[]](128),10)
    Add-Rejection DeltaLog.ReadLog @([byte[]](0,128),10)
    Add-Rejection DeltaLog.ReadLog @([byte[]](0,128,0),10)
    Add-Rejection DeltaLog.ReadLog @([byte[]](0,3,65,66),10)
    Add-Rejection DeltaLog.ReadLog @([byte[]](0,1,128),10) InvalidValue
    Add-Rejection DeltaLog.ReadLog @([byte[]](0,3,237,160,128),10) InvalidValue
}

function Test-Exports {
    # Pass the actual Give output to an independent execution engine.
    $file = Join-Path $work 'exports.mjs'
    $source = @"
import { readFileSync } from 'node:fs';
const cases = JSON.parse(readFileSync(0, 'utf8'));
for (const {name, value, wide, data} of cases) {
    const bytes = Buffer.from(data, 'base64');
    if (WebAssembly.validate(bytes.subarray(0, bytes.length - 1))) throw Error('Accepted truncated code');
    const {instance} = await WebAssembly.instantiate(bytes);
    const expected = wide ? BigInt(value) : Number(value);
    if (instance.exports[name]() !== expected) throw Error('Incorrect constant ' + value);
}
"@
    [IO.File]::WriteAllText($file, $source, $utf8)
    if ($modules.Count -ne 60) { throw "Expected 60 modules, found $($modules.Count)" }
    $payload = ConvertTo-Json -InputObject $modules.ToArray() -Compress -Depth 5
    [void](Invoke-CheckedProcess node @($file) $payload)
    Write-Output "PASS $($modules.Count) Wasm exports and $($modules.Count) truncated module refusals"
}

function Test-InvalidCalls($Pins) {
    $file = Join-Path $work 'Invalid.gv'
    $probes = @(
        @('VarInt32 Call(bytes b) { return ReadSignedLeb32(b, 0); }', 'GV4011'),
        @('long Call(bytes b) { return ReadSignedLeb64(Slice(b, 0, 0), 0).value; }', 'expects bytes, got view'),
        @('bytes Call(string s) { return PutBytes(BeginBytes(8), s).data; }', 'expects bytes, got text'),
        @('LineRead Call(string s) { return ReadLine(StartCursor(s)); }', 'GV4011')
    )
    foreach ($probe in $probes) {
        $source = 'namespace Invalid; import Give.Binary; import Give.Text; public ' + $probe[0]
        [IO.File]::WriteAllText($file, $source, $utf8)
        $options = @($library,'package','--entry','Invalid.Call') + $Pins + $file
        [void](Invoke-CheckedProcess dotnet $options -Reject $probe[1])
    }
    Write-Output "PASS $($probes.Count) rejected source programs"
}


function Test-Group($Name, $Sources, $Pins, $Clients, $Options = @()) {
    $entries = @{}
    $negative = 0
    foreach ($row in $rows) {
        if ($row.failure) { $negative++ }
        $entry = $row.request.entry
        if ($row.expected -is [Collections.IDictionary]) { $entries[$entry] = '--record-entry' }
        elseif (!$entries.ContainsKey($entry)) { $entries[$entry] = '--entry' }
    }
    $arguments = @($library, 'package')
    foreach ($entry in ($entries.Keys | Sort-Object)) { $arguments += @($entries[$entry], $entry) }
    $direct = Invoke-CheckedProcess dotnet ($arguments + $Sources + $Clients)
    $pinned = Invoke-CheckedProcess dotnet ($arguments + $Pins + $Clients)
    if (!$direct.Equals($pinned)) { throw "Source and pinned $Name packages differ" }
    $plan = Join-Path $work "$Name.json"
    [IO.File]::WriteAllBytes($plan, $utf8.GetBytes($pinned))
    foreach ($mode in @(@('--checked'), @('--workers', '2'))) {
        for ($i = 0; $i -lt $rows.Count; $i += 512) {
            $batch = $rows.GetRange($i, [Math]::Min(512, $rows.Count - $i))
            Test-Replies $plan $batch ($mode + $Options)
        }
        Write-Output "PASS $Name $mode $($rows.Count) replies including $negative expected failures"
    }
    $rows.Clear()
    if ($Name -eq 'Text') {
        $wide = [char]::ConvertFromUtf32(0x1f3b8)
        $line = ('p' * 8192) + $wide + ('q' * 8192)
        Add-Example NavigationUse.MoveBytes @($line,8192,4,$false) 8193
        Add-Example NavigationUse.MoveBytes @($line,8193,4,$true) 8192
        Add-Example NavigationUse.Move @($line,8192,2,$false) 8193
        Add-Rejection NavigationUse.MoveBytes @($line,8192,3,$false)
        Add-Rejection NavigationUse.MoveBytes @($line,8192,5,$false) IterationLimit
        Add-Rejection NavigationUse.Move @($line,8193,3,$true) IterationLimit
        Add-Example NavigationUse.Next @("`r`n$line",0) 2
        foreach ($mode in @(@('--checked'), @('--workers', '2'))) {
            Test-Replies $plan $rows ($mode + @('--iteration-limit','1'))
            Write-Output "PASS single-visit $mode $($rows.Count) replies including 3 expected failures"
        }
        $rows.Clear()
    }
}

function Test-Libraries {
    if ($Group -in 'All','Portable','Sequences') {
        . (Join-Path $PSScriptRoot 'portable_cases.ps1')
        if ($Group -in 'All','Portable') { Test-PortableFields }
        if ($Group -in 'All','Sequences') { Test-ByteSequences }
        if ($Group -ne 'All') { return }
    }
    $binary = @('VarInt','Reinterpret','ByteFields','Leb128','Buffer','ByteWriter','Frames') |
        ForEach-Object { Join-Path $PSScriptRoot "Binary/$_.gv" }
    $chars = @(Join-Path $PSScriptRoot 'Characters/Characters.gv')
    $text = @('Cursor','Positions','Units','Navigation') | ForEach-Object { Join-Path $PSScriptRoot "ScalarText/$_.gv" }
    $writer = @(Join-Path $PSScriptRoot 'Binary/checks/WriterUse.gv')
    $words = @(Join-Path $PSScriptRoot 'Binary/checks/WordUse.gv')
    $navigation = @(Join-Path $PSScriptRoot 'ScalarText/checks/NavigationUse.gv')
    $applications = @('DeltaLog','ConstantModule') | ForEach-Object { Join-Path $PSScriptRoot "Binary/checks/$_.gv" }
    if ($Group -ne 'Text') { $binaryPin = New-PinnedModule Give.Binary $binary }
    if ($Group -in 'All','Text','Applications') {
        $charPin = New-PinnedModule Give.Characters $chars
        $textPin = New-PinnedModule Give.Text $text $charPin
    }
    if ($Group -in 'All','Applications') { Test-InvalidCalls ($binaryPin + $textPin + $charPin) }
    if ($Group -in 'All','Words') {
        Add-WordExamples
        Test-Group Words $binary $binaryPin ($words + $writer)
    }
    if ($Group -in 'All','Text') {
        Add-TextExamples
        Test-Group Text ($chars + $text) ($textPin + $charPin) $navigation
    }
    if ($Group -in 'All','Writers') {
        Add-WriterExamples
        Test-Group Writers $binary $binaryPin $writer @('--frame-bytes','4194304','--iteration-limit','21')
    }
    if ($Group -in 'All','Applications') {
        Add-ApplicationExamples
        Test-Group Applications ($binary + $chars + $text) ($binaryPin + $textPin + $charPin) $applications
        Test-Exports
    }
}

[void][IO.Directory]::CreateDirectory($work)
try {
    Test-Libraries
} finally {
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ([IO.Path]::GetDirectoryName($work) -eq $temp -and [IO.Path]::GetFileName($work) -match '^give-encoding-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
