// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using CompilerComparison;
using Give.Generated;

// Compile against the generated methods as an ordinary C# client. Run
// successive editor requests in one process, including edits after failure.
Compiler compiler = new BrowserCompiler();
if (args is not [var expected] || compiler.ModelHash() != expected)
{
    Console.Error.WriteLine("CIL image does not match the compiler package.");
    return 1;
}

// The managed and Native AOT clients use this same assembly. Read and
// write the wire format directly so no runtime serializer metadata is needed.
using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), false);
using var output = Console.OpenStandardOutput();
using var response = new Utf8JsonWriter(output);
while (true)
{
    string source;
    try
    {
        if (input.ReadLine() is not { } line) return 0;
        using var request = JsonDocument.Parse(line);
        source = request.RootElement.GetString() ?? throw new JsonException();
    }
    catch (Exception e) when (e is JsonException or InvalidOperationException or DecoderFallbackException)
    {
        Console.Error.WriteLine("Expected a UTF-8 JSON string containing Give source.");
        return 1;
    }

    byte[] bytes = compiler.Compile(source);
    int offset = compiler.ErrorOffset(source);
    response.Reset();
    response.WriteStartObject();
    response.WriteBase64String("bytes", bytes);
    response.WriteNumber("offset", offset);
    response.WriteEndObject();
    response.Flush();
    output.WriteByte((byte)'\n');
    output.Flush();
}
