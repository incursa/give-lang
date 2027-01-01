// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Library;
using Expr = Monad.Library.ByteTransform.Expr;

namespace Monad.AcceleratorHost;

// Consume the proved expression, margins and pass order directly. No
// source text, names from a package or device-specific proof shortcuts.
internal static class OpenClStencil
{
    internal static string Emit(ByteBranch branch)
    {
        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string Pixel(Expr e) => e.Op switch
        {
            "Tap" => $"((int)input[i + ({Number(e.Value)})])",
            "Const" => $"({Number(e.Value)})",
            "Abs" => $"((int)abs({Pixel(e.Args[0])}))",
            "Min" => $"min({Pixel(e.Args[0])}, {Pixel(e.Args[1])})",
            "Add" or "Sub" or "Mul" or "Div" =>
                $"({Pixel(e.Args[0])} {Operator(e.Op)} {Pixel(e.Args[1])})",
            _ => throw new InvalidDataException($"Unsupported stencil expression {e.Op}.")
        };
        static string Operator(string op) => op switch
        {
            "Add" => "+", "Sub" => "-", "Mul" => "*", "Div" => "/",
            _ => throw new InvalidDataException($"Invalid operation {op}.")
        };

        var code = new StringBuilder();
        for (int i = 0; i < branch.Passes; i++)
        {
            var pass = branch.StencilAt(i);
            var border = $"i < {Number(pass.Prefix)} || i >= n - {Number(pass.Suffix)}";
            if (pass.Width != 0)
                border += $" || i % {Number(pass.Width)} == 0 || i % {Number(pass.Width)} == {Number(pass.Width - 1)}";
            code.AppendLine($$"""
                __kernel void step{{Number(i)}}(__global const uchar *input, __global uchar *output) {
                    const int i = (int)get_global_id(0);
                    const int n = (int)get_global_size(0);
                    if ({{border}}) output[i] = 0;
                    else output[i] = (uchar){{Pixel(pass.Expression)}};
                }
                """);
        }
        return code.ToString();
    }
}
