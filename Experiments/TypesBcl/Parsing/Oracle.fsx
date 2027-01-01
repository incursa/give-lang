// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Standalone .NET oracle. One batch of spellings in, eight decimal
// strings (or null on failure) per spelling out. No Give dependency.
open System
open System.Globalization
open System.Text.Json

let culture = CultureInfo.InvariantCulture
let style = NumberStyles.Integer
let result (ok, n: #IFormattable) = if ok then n.ToString(null, culture) else null

let parse (s: string) =
    [| SByte.TryParse(s, style, culture) |> result
       Byte.TryParse(s, style, culture) |> result
       Int16.TryParse(s, style, culture) |> result
       UInt16.TryParse(s, style, culture) |> result
       Int32.TryParse(s, style, culture) |> result
       UInt32.TryParse(s, style, culture) |> result
       Int64.TryParse(s, style, culture) |> result
       UInt64.TryParse(s, style, culture) |> result |]

let samples = JsonSerializer.Deserialize<string[]>(Console.In.ReadToEnd())
Console.WriteLine(JsonSerializer.Serialize(Array.map parse samples))
