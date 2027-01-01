// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ClrInterop;

internal static class RateJson
{
    internal const int MaxBytes = 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 1 };

    public static int Parse(string json)
    {
        try
        {
            if (json is null || json.Length > MaxBytes || Utf8.GetByteCount(json) > MaxBytes)
                throw new InvalidDataException("Expected at most 1024 UTF-8 bytes of JSON.");

            var fields = JsonSerializer.Deserialize<Dictionary<string, int>>(json, Strict);
            if (fields is not { Count: 1 } || !fields.TryGetValue("rate", out int rate) || rate < 0)
                throw new InvalidDataException("Expected one nonnegative integer field named rate.");
            return rate;
        }
        catch (Exception ex) when (ex is JsonException or EncoderFallbackException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid supplier JSON.", ex);
        }
    }
}
