// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation;

/// <summary>Exact intrinsic names and signatures. Bytes are opaque until
/// demanded by a checked column operation. The model never decodes a literal.</summary>
public static class ColumnOperation
{
    /// <summary>Even a one-byte cell must fit alongside the typed header.</summary>
    public const int MaxCount = TextConstants.MaxBodyBytes - Frozen.FrozenCollection.Header;

    // A structural bound. Variable-width cells still pay for their contents
    // when the column is demanded, including at whole-value publication.
    public static int Capacity(string port) => MaxCount / (port switch
    {
        "bytes" or "text" or "lines" => sizeof(int),
        _ when ScalarPlan.IsScalar(port) => Frozen.ValueCodec.Width(port),
        _ => throw new ArgumentException("Expected an owned column type.", nameof(port))
    });

    public static bool TryParse(string name, out string operation, out string port)
    {
        operation = port = string.Empty;
        if (name is null || name.Length > "ColumnAppend.ushort".Length ||
            !name.StartsWith("Column", StringComparison.Ordinal)) return false;
        int dot = name.IndexOf('.');
        if (dot < 0 || name.AsSpan(0, dot) is not ("ColumnCount" or "ColumnGet" or "ColumnAppend" or "ColumnSet"))
            return false;
        string suffix = name[(dot + 1)..];
        if (!ScalarPlan.IsScalar(suffix)) return false;
        operation = name[..dot];
        port = suffix;
        return true;
    }

    public static bool Valid(string name, string result, IReadOnlyList<string> args) =>
        TryParse(name, out string operation, out string port) && operation switch
        {
            "ColumnCount" => result == "int" && args is ["bytes"],
            "ColumnGet" => result == port && args is ["bytes", "int"],
            "ColumnAppend" => result == "bytes" && args is ["bytes", var item] && item == port,
            "ColumnSet" => result == "bytes" && args is ["bytes", "int", var value] && value == port,
            _ => false
        };
}
