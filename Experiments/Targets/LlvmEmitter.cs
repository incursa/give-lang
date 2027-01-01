// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.Targets;

internal static class LlvmEmitter
{
    // Input names from source are never interpolated into IR. Use SSA positions
    // for sharing. Plain add, without nsw or nuw, preserves wrapping i32 semantics.
    internal static string Emit(Flow graph, int inputIndex, int? testIndex = null)
    {
        string name = testIndex is null ? "evaluate" : $"evaluate{testIndex}";
        var ir = new StringBuilder($"define i32 @{name}(i32 %input) {{\n");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var n = graph.Nodes[i];
            switch (n.Op)
            {
                case "const":
                    values[n.Id] = i == inputIndex ? "%input" : n.Value!.Value.ToString(CultureInfo.InvariantCulture);
                    break;
                case "copy":
                    values[n.Id] = values[n.Inputs[0]];
                    break;
                case "add":
                    values[n.Id] = $"%v{i}";
                    ir.Append($"  %v{i} = add i32 {values[n.Inputs[0]]}, {values[n.Inputs[1]]}\n");
                    break;
                default:
                    throw new NotSupportedException(n.Op);
            }
        }
        return ir.Append($"  ret i32 {values[graph.Outputs["result"]]}\n}}\n").ToString();
    }
}
