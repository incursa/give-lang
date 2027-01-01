// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Compiler;

/// <summary>Verified named constant. Strings report UTF-8 length, bytes report
/// their length, and scalar values use the exact signed or unsigned magnitude.
/// No source payload or runtime provider is retained.</summary>
public sealed record GiveConstantInfo(TextKind Kind, Int128? Number, int? ByteLength)
{
    /// <summary>Direct field count of a checked record. Payloads are private.</summary>
    public int? FieldCount { get; init; }
    /// <summary>Item count for lines, an owned array or an external frozen collection. For lines, ByteLength includes each four-byte item length.</summary>
    public int? ItemCount { get; init; }
}

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private Dictionary<TextSpan, GiveConstantInfo>? constantInfo;

        private void NoteConstant(Definition fn, Constant result)
        {
            int? length = result.Text is { } text ? Encoding.UTF8.GetByteCount(text) : result.Bytes?.Length;
            if (result.Lines != null) length = fn.Steps[fn.Output].Bytes!.Length;
            int? count = result.Lines?.Length;
            bool array = false;
            if (result.Product is { } row && arrays.ContainsKey(row.Type) && row.Fields["c0"] is byte[] data)
            {
                // The compiler produced this window through a checked
                // publication. Read only its count, without retaining data.
                count = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(40, 4));
                array = true;
            }
            (constantInfo ??= [])[fn.Syntax.Name.Span] =
                new(fn.Result!.Value, length == null && result.Product == null ? result.Number : null, length)
                { FieldCount = array ? null : result.Product?.Fields.Count, ItemCount = count };
        }
    }
}
