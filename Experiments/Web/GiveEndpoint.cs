// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Monad.Web;

// The only caller-specific code in the service is the published kernel.
internal static class GiveEndpoint
{
    internal delegate int Kernel(long[] input, out long result);

    internal static int Port(string[] args) => args switch
    {
        [] => 0,
        ["--port", var text] when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 0 and <= 65535 => port,
        _ => throw new ArgumentException("Usage: dotnet GiveHttp.dll [--port 0..65535]")
    };

    internal static WebApplication Create(int port, Kernel run) =>
        Loopback.Create(port, 1, (values, _) => Task.FromResult(Invoke(values, run)));

    private static IResult Invoke(Dictionary<string, int> values, Kernel run)
    {
        if (!values.TryGetValue("input", out int input))
            return Results.Problem("Expected one signed 32-bit integer named 'input'.", statusCode: 400);
        int status = run([input], out long value);
        if (status == 0)
            return Results.Ok(new { success = true, result = checked((int)value) });
        var failure = status switch
        {
            1 => "Overflow",
            2 => "DivisionByZero",
            3 => "Bounds",
            4 => "Contract",
            5 => "InvalidValue",
            _ => throw new InvalidDataException("Unexpected numeric status.")
        };
        return Results.Json(new { success = false, failure }, statusCode: 422);
    }
}
