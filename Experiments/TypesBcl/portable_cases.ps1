# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Additional groups for encoding_check.ps1. Each library uses only its
# small source set, even when the wider binary and text modules are absent.
function Add-WindowCases {
    $wide = [char]::ConvertFromUtf32(0x1f3b8)
    $accent = [char]0x301
    $bad = New-Result Location ([ordered]@{ok=$false; first=-1; limit=-1; line=-1; column=-1; row=''; selection=''})
    $outside = New-Result Coordinates ([ordered]@{
        ok=$false; first=-1; limit=-1; line=-1; column=-1; rowFirst=-1; rowLimit=-1
    })
    $samples = @('',"`n","`r","`r`n","`r`n`n`r","x`ry`r`nz`n",$wide,"$wide`r`n$wide","a$wide`r`ne$accent`n",
                 "`0`t$([char]0x85)$([char]0x2028)`r","$([char]0xfeff)a`n`r$wide`r",($wide+$wide))
    foreach ($text in $samples) {
        $boundaries = @{}
        for ($i = 0; $i -lt $text.Length; $i++) {
            if (![char]::IsLowSurrogate($text[$i])) { $boundaries[$i] = $boundaries.Count }
        }
        $boundaries[$text.Length] = $boundaries.Count
        $starts = @(0) + @([regex]::Matches($text, '\r\n?|\n') | ForEach-Object { $_.Index + $_.Length })
        $indices = @([int]::MinValue, -1) + (0..($text.Length + 1)) + [int]::MaxValue
        foreach ($start in $indices) {
            foreach ($length in $indices) {
                $value = $bad
                $site = $outside
                if ($boundaries.ContainsKey($start) -and $length -ge 0 -and
                        $length -le $text.Length - $start -and $boundaries.ContainsKey($start + $length)) {
                    $line = 0
                    while ($line + 1 -lt $starts.Count -and $starts[$line + 1] -le $start) { $line++ }
                    $row = [regex]::Match($text.Substring($starts[$line]), '^[^\r\n]*').Value
                    $value = New-Result Location ([ordered]@{
                        ok=$true; first=$boundaries[$start]; limit=$boundaries[$start+$length]
                        line=$line; column=($start - $starts[$line]); row=$row; selection=$text.Substring($start,$length)
                    })
                    $site = New-Result Coordinates ([ordered]@{
                        ok=$true; first=$boundaries[$start]; limit=$boundaries[$start+$length]
                        line=$line; column=($start - $starts[$line])
                        rowFirst=$boundaries[$starts[$line]]; rowLimit=$boundaries[$starts[$line]+$row.Length]
                    })
                }
                Add-Example WindowUse.Locate @($text,$start,$length) $site
                Add-Example WindowUse.Window @($text,$start,$length) $value
                # Discarding the spelling cannot hide an invalid end.
                Add-Example WindowUse.First @($text,$start,$length) $value.fields.first
            }
        }
    }
}

function Add-DecimalCases {
    $inputs = @('', '0', '0000', '01', '100000', '2147483646', '2147483647', '2147483648',
                '2147483649', '2147483650', '4294967295', '999999999999', '0002147483648',
                '+1', '-1', ' 1', "10`n", '1_000', '3.4', '1e2', "42`0", "12$([char]0x0661)",
                "74$([char]::ConvertFromUtf32(0x1d7d9))", (('0' * 256) + '1'))
    $random = [Random]::new(73)
    for ($i = 0; $i -lt 64; $i++) {
        $inputs += [string]$random.Next()
        $inputs += [string]([long]$random.Next() + 2147483647L)
    }
    foreach ($negative in $true,$false) {
        $limit = if ($negative) { 2147483648L } else { 2147483647L }
        foreach ($inputText in $inputs) {
            $stop = 0
            $value = 0L
            while ($stop -lt $inputText.Length -and $inputText[$stop] -cmatch '^[0-9]$') {
                $value = $value * 10 + ([int]$inputText[$stop] - 48)
                if ($value -gt $limit) { break }
                $stop++
            }
            $ok = $stop -gt 0 -and $stop -eq $inputText.Length
            if (!$ok) { $value = 0L } elseif ($negative) { $value = -$value }
            Add-Example WindowUse.Digits @($inputText,$negative) (New-Result Number ([ordered]@{
                ok=$ok; value=$value; stop=$stop
            }))
        }
    }
}

function Add-FieldCases {
    foreach ($number in @([int]::MinValue,-8193,-8192,-65,-64,-1,0,1,63,64,127,128,8191,8192,
                          16383,16384,2097151,2097152,268435455,268435456,[int]::MaxValue)) {
        $word = ConvertTo-Leb $number $true
        Add-Example FieldUse.Step @($number) $word[0]
        Add-Example FieldUse.Signed @($number) $word
        if ($number -ge 0) { Add-Example FieldUse.Size @($number) (ConvertTo-Leb $number $false) }
        else { Add-Rejection FieldUse.Size @($number) }
    }
    foreach ($length in 0,1,2,31,127,128,255,16383,16384) {
        $bytes = [byte[]]::new($length)
        if ($length) { $bytes[-1] = 255 }
        $field = [byte[]]((ConvertTo-Leb $length $false) + $bytes)
        Add-Example FieldUse.Payload (,$bytes) $field
        foreach ($tag in 0,255) { Add-Example FieldUse.Tagged @($tag,$bytes) ([byte[]](@($tag) + $field)) }
        Add-Example FieldUse.Block @(127,$length) ([byte[]](@(127) * $length))
    }
    foreach ($invalid in @([int]::MinValue,-1,256,[int]::MaxValue)) {
        Add-Rejection FieldUse.Tagged @($invalid,[byte[]]::new(0))
        Add-Rejection FieldUse.Block @($invalid,0)
    }
    foreach ($length in @([int]::MinValue,-1,1048577,[int]::MaxValue)) {
        Add-Rejection FieldUse.Block @(0,$length)
    }
    $wide = [char]::ConvertFromUtf32(0x1f3b8)
    foreach ($label in @('',"`0$wide","e$([char]0x301)",('x' * 127),($wide * 32),($wide * 4096))) {
        $encoded = $utf8.GetBytes($label)
        $field = [byte[]]((ConvertTo-Leb $encoded.Length $false) + $encoded)
        Add-Example FieldUse.Text @($label) $field
        foreach ($change in @([int]::MinValue,-65,0,64,[int]::MaxValue)) {
            $body = [byte[]]((ConvertTo-Leb $change $true) + $field)
            $packet = [byte[]](@(42) + (ConvertTo-Leb $body.Length $false) + $body)
            Add-Example FieldUse.Sample @([string][math]::Abs([long]$change),($change -lt 0),$label) $packet
        }
    }
    Add-Example FieldUse.Sample @('2147483648',$false,'x') ([byte[]]::new(0))
    Add-Example FieldUse.Sample @('1.5',$true,'x') ([byte[]]::new(0))
    Add-Rejection FieldUse.Payload (,[byte[]]::new(1048574))
    Add-Rejection FieldUse.Tagged @(0,[byte[]]::new(1048573))
}

function Add-ProgressCases {
    $empty = [byte[]]::new(0)
    $head = [byte[]]@(0,255,0)
    foreach ($prefix in @($empty,$head)) {
        foreach ($part in @($empty,$head,([byte[]]@(5)))) {
            for ($extra=0; $extra -le $part.Length + 1; $extra++) {
                $fits = $extra -ge $part.Length
                $count = [int]($prefix.Length -gt 0) + [int]($fits -and $part.Length -gt 0)
                $output = $prefix
                if ($fits) { $output = [byte[]]($prefix + $part) }
                $result = New-Result Admission ([ordered]@{ok=$fits; output=$output; count=$count})
                Add-Example SequenceUse.TryPart @(($prefix.Length + $extra),$prefix,$part) $result
            }
        }
    }
    Add-Rejection SequenceUse.TryPart @(2,$head,$empty)
    $guitar = [char]::ConvertFromUtf32(0x1f3b8)
    $last = [char]::ConvertFromUtf32(0x10ffff)
    $encoder = [Text.UTF32Encoding]::new($false,$false,$true)
    foreach ($source in @('',"a$guitar","$last$guitar","e$([char]0x301)`0`r`n","$guitar`t$last`0")) {
        $bytes = $encoder.GetBytes($source)
        $n = $bytes.Length -shr 2
        foreach ($first in 0..$n) {
            foreach ($budget in 0..($bytes.Length + 3)) {
                $amount = [Math]::Min($budget -shr 2,$n - $first)
                $next = $first + $amount
                $output = [byte[]]::new($head.Length + 4 * $amount)
                $head.CopyTo($output,0)
                [Array]::Copy($bytes,4 * $first,$output,$head.Length,4 * $amount)
                $result = New-Result Progress ([ordered]@{data=$output; next=$next; complete=($next -eq $n)})
                Add-Example SequenceUse.Prefix @($head,($head.Length + $budget),$source,$first) $result
                if ($first -eq 0) { Add-Example SequenceUse.Resume @($source,$budget) $bytes }
            }
        }
        foreach ($bad in @(-1,($n+1),[int]::MinValue,[int]::MaxValue)) {
            Add-Rejection SequenceUse.Prefix @($head,3,$source,$bad)
        }
    }
    Add-Rejection SequenceUse.Prefix @($head,2,'',0)
}

function Add-BulkCases {
    $encoder = [Text.UTF32Encoding]::new($false,$false,$true)
    $wide = [char]::ConvertFromUtf32(0x1f3b8)
    foreach ($text in @('',"`0","a$wide`r`n",($wide * 257),('0' * 1024),('x' * 4096),("a$wide" * 2049))) {
        $words = $encoder.GetBytes($text)
        $header = ConvertTo-Leb $words.Length $false
        $single = [byte[]]($header + $words)
        $nested = [byte[]](@(3) + (ConvertTo-Leb $single.Length $false) + $single)
        $first = [Math]::Min(1024,$words.Length)
        $split = [byte[]]((ConvertTo-Leb $first $false) + $words)
        Add-Example Browser.main @("R$text") $words
        Add-Example Browser.main @("F$text") $single
        Add-Example Browser.main @("N$text") $nested
        Add-Example Browser.main @("P$text") ([byte[]](@(85) + $words))
        Add-Example Browser.main @("M$text") $header
        Add-Example Browser.main @("S$text") $split
    }
    foreach ($symbol in @(0,127,128,8191,65536,0x10ffff)) {
        $text = [char]::ConvertFromUtf32($symbol) * 1024
        $codes = [byte[]]((ConvertTo-Leb $symbol $false) * 1024)
        Add-Example Browser.main @("C$text") ([byte[]](@(4) + (ConvertTo-Leb $codes.Length $false) + $codes))
    }
    Add-Rejection Browser.main @('')
    Add-Rejection Browser.main @('?')
    Add-Rejection Browser.main @(('F' + 'x' * 262145))
}

function Test-ByteSequences {
    $work = Join-Path $work 'sequences'
    [void][IO.Directory]::CreateDirectory($work)
    $fields = @('ByteFields','ByteSequence','ScalarWords') | ForEach-Object { Join-Path $PSScriptRoot "Binary/$_.gv" }
    $clients = @((Join-Path $PSScriptRoot 'Binary/checks/SequenceUse.gv'),
                 (Join-Path $PSScriptRoot 'Binary/checks/BulkUse.gv'))
    $binaryPin = New-PinnedModule Give.Binary $fields

    $points = @(0,1,2,3,4,5,6,7,8,9,15,16,17,31,32,33,63,64,65,127,128,129,255,256,257,511,512,513,1023,1024,1025,4096)
    $data = [Collections.Generic.List[byte]]::new()
    $low = [byte[]]@(0,255)
    $high = [byte[]]@(128,1,2)
    $empty = [byte[]]::new(0)
    $i = 0
    foreach ($n in $points) {
        while ($i -lt $n) {
            $data.AddRange([byte[]](ConvertTo-Leb $i $false))
            $i++
        }
        $payload = $data.ToArray()
        Add-Example SequenceUse.Build @($n,$payload.Length) $payload
        Add-Example SequenceUse.Parts @($n) $n
        if ($n) { Add-Rejection SequenceUse.Build @($n,($payload.Length-1)) }
        if ($n -le 129) {
            Add-Example SequenceUse.Branch @($n,$low,$high) ([byte[]]($payload + $low + $payload + $high + $payload))
        }
    }
    foreach ($n in @(-1,[int]::MinValue)) { Add-Rejection SequenceUse.Build @($n,0) }
    foreach ($bad in @(-1,1048577,[int]::MinValue,[int]::MaxValue)) {
        Add-Rejection SequenceUse.AddedLength @($bad,$empty,$empty)
    }
    foreach ($head in @($empty,$low,$high)) {
        foreach ($tail in @($empty,$low,$high)) {
            $length = $head.Length + $tail.Length
            Add-Example SequenceUse.AddedLength @($length,$head,$tail) $length
            Add-Rejection SequenceUse.AddedLength @(($length-1),$head,$tail)
        }
    }
    $block = [byte[]]::new(1048574)
    Add-Example SequenceUse.AddedLength @(1048576,$block,$low) 1048576
    Add-Rejection SequenceUse.AddedLength @(1048576,$block,$high)

    $full = [byte[]]::new(16)
    Add-Example SequenceUse.FromRuns @($low,$full,17,18,18) 18
    Add-Example SequenceUse.FromRuns @($empty,$full,16,16,16) 16
    foreach ($n in @(-1,0,1,2,4,5,6,16,19,256,[int]::MaxValue)) {
        Add-Rejection SequenceUse.FromRuns @($low,$full,$n,18,20)
    }
    foreach ($length in @(-1,0,1,2,15,16,17,19,[int]::MaxValue)) {
        Add-Rejection SequenceUse.FromRuns @($low,$full,17,$length,20)
    }
    foreach ($limit in @(-1,0,17,1048577,[int]::MaxValue)) {
        Add-Rejection SequenceUse.FromRuns @($low,$full,17,18,$limit)
    }
    Add-Rejection SequenceUse.FromRuns @($high,$empty,17,3,3)
    Add-Rejection SequenceUse.FromRuns @($empty,([byte[]]::new(17)),17,17,17)
    Add-Rejection SequenceUse.FromRuns @($low,([byte[]]::new(15)),17,17,17)
    Add-Rejection SequenceUse.FromRuns @($high,$low,1,5,5)
    Add-Rejection SequenceUse.FromRuns @($low,$empty,0,2,2)

    # Whole prefix, including the last legal byte. Use division and
    # remainders to get the expected run lengths independently.
    foreach ($n in @(0,1,14,15,16,254,255,256,4094,4095,4096,65534,65535,65536,131071,1048575)) {
        $expected = [Text.StringBuilder]::new()
        $left = $n
        foreach ($level in 5,4,3,2,1) {
            $unit = [int][Math]::Pow(16,$level-1)
            $used = $left - ($left % $unit)
            [void]$expected.Append([char]$level,$used)
            $left -= $used
        }
        [void]$expected.Append([char]127)
        $single = [byte[]]@(127)
        Add-Example SequenceUse.Carry @($n,($n+1),$single) ($utf8.GetBytes($expected.ToString()))
        Add-Rejection SequenceUse.Carry @($n,$n,$single)
    }
    Add-Rejection SequenceUse.Carry @(1048576,1048576,$low)
    foreach ($n in @([int]::MinValue,-2147483647,-65537,-256,-129,-1,0,1,127,128,255,256,65535,65536,[int]::MaxValue)) {
        $word = [BitConverter]::GetBytes([int]$n)
        if (![BitConverter]::IsLittleEndian) { [Array]::Reverse($word) }
        Add-Example SequenceUse.Word @($n) $word
    }
    $utf32 = [Text.UTF32Encoding]::new($false,$false,$true)
    $wide = [char]::ConvertFromUtf32(0x10ffff)
    foreach ($source in @('',"`0","a`r`n$wide","e$([char]0x301)",[string][char]0xfeff,
            "$([char]0xd7ff)$([char]0xe000)",($wide * 257),('abc' * 1400))) {
        $encoded = $utf32.GetBytes($source)
        Add-Example SequenceUse.Scalars @($source) $encoded
        $expected = [byte[]](@(255,255,255,255) + $encoded)
        Add-Example SequenceUse.WithPrefix @($expected.Length,-1,$source) $expected
        Add-Rejection SequenceUse.WithPrefix @(($expected.Length-1),-1,$source)
    }
    Add-Rejection SequenceUse.Scalars @(('x' * 262145))
    Add-ProgressCases
    Add-BulkCases
    Test-Group Sequences $fields $binaryPin $clients @('--frame-bytes','4194304')
}

function Test-PortableFields {
    $work = Join-Path $work 'fields'
    [void][IO.Directory]::CreateDirectory($work)
    $fields = @(Join-Path $PSScriptRoot 'Binary/ByteFields.gv')
    $positions = @('Positions','TextWindow','DecimalDigits') | ForEach-Object {
        Join-Path $PSScriptRoot "ScalarText/$_.gv"
    }
    $clients = @((Join-Path $PSScriptRoot 'ScalarText/checks/WindowUse.gv'),
                 (Join-Path $PSScriptRoot 'Binary/checks/FieldUse.gv'))
    $binaryPin = New-PinnedModule Give.Binary $fields
    $textPin = New-PinnedModule Give.Text $positions
    Add-WindowCases
    Add-DecimalCases
    Add-FieldCases
    Test-Group Portable ($fields + $positions) ($binaryPin + $textPin) $clients @('--frame-bytes','4194304')
}
