// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

// Checked plan host for the same framing as the standalone deployments.
// Compilation removes this file and the model/runtime assembly references.
internal sealed class Checked
{
    private readonly ScalarPlan plan;
    internal string Unsigned { get; }

    internal Checked(string path)
    {
        using var stream = File.OpenRead(path);
        // Bound allocation first. The plan reader enforces the smaller
        // historical limit based on the verified schema.
        long length = stream.Length;
        if (length > ScalarPlan.MaxBytes) throw new InvalidDataException("Scalar document exceeds 16 MiB.");
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        plan = ScalarPlan.Read(bytes);
        static bool Numeric(string type) => type == "bool" || Integral.Integer(type) || Integral.Extended(type);
        var leaves = plan.InputLayout?.Leaves ?? (plan.Input == null ? [] : [plan.Input]);
        if (leaves.Length > 64 || !Numeric(plan.Output) || !leaves.All(Numeric))
            throw new InvalidDataException("Batch I/O requires up to 64 numeric input leaves and one numeric output.");
        Unsigned = new string(leaves.Append(plan.Output).Select(t => t == "ulong" ? '1' : '0').ToArray());
    }

    public int Run(long[] row, out long value)
    {
        value = 0;
        if (row.Length != (plan.InputLayout?.Leaves.Length ?? (plan.Input == null ? 0 : 1))) return 5;
        try
        {
            object? input = plan.InputLayout != null ? Read(plan.InputLayout, 0) :
                plan.Input == null ? null : Scalar(plan.Input, row[0]);
            object output = ScalarRunner.RunChecked(plan, input);
            value = output is bool b ? (b ? 1 : 0) : unchecked((long)Integral.Number(output));
            return 0;
        }
        catch (OverflowException) { return 1; }
        catch (DivideByZeroException) { return 2; }
        catch (ArgumentOutOfRangeException) { return 3; }
        catch (ContractException) { return 4; }
        catch (InvalidDataException) { return 5; }

        PublishedRecord Read(RecordLayout layout, int start) => new(layout.Name, layout.Fields.ToDictionary(
            f => f.Name, f => f.Child == null ? Scalar(f.Type, row[start + f.Offset]) : Read(f.Child, start + f.Offset)));
        static object Scalar(string type, long n) => type switch
        {
            "bool" when n is 0 or 1 => n == 1,
            "ulong" => unchecked((ulong)n),
            _ when type != "bool" && Integral.Contains(type, n) => Integral.FromNumber(type, n),
            _ => throw new InvalidDataException("Noncanonical input cell.")
        };
    }
}
