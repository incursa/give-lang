// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Bind a closed build-time producer. Pass the returned source to
/// FrozenCollection.CreateMany for storage admission and canonical encoding.
/// Use one sequential meter for the build and reuse the source for alias slots.</summary>
public static class FrozenProducer
{
    public static FrozenSource Create(EntryPackage package, FrozenKind kind, int count,
        string first, string? second, CheckedWorkMeter meter, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(meter);
        if (count is < 0 or > 1 << 20)
            throw new InvalidDataException("Expected 0..1048576 frozen rows.");
        if (kind is not (FrozenKind.Array or FrozenKind.Set or FrozenKind.Map) ||
            string.IsNullOrEmpty(first) || (kind == FrozenKind.Map) != (second != null) || second == "")
            throw new InvalidDataException("Expected one array or set producer, or a map key and value producer.");

        // Detach from the caller before checking even the dormant definitions.
        // The record shape and the executed entry must describe the same package.
        if (package.Library != null)
            throw new InvalidDataException("A frozen producer cannot use a scalar library.");
        var snapshot = EntryPackage.Read(package.Write());
        foreach (var body in snapshot.Definitions)
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var step in body.Plan.Steps)
            {
                var a = step.Activity;
                if (a.Effect != Effect.Pure || a.Resource != null || !a.Groups.IsDefault ||
                    a.Name.StartsWith("host.", StringComparison.Ordinal))
                    throw new InvalidDataException($"Frozen producer '{body.Name}' cannot use '{a.Name}' with external requirements or effects.");
            }
        }

        var links = snapshot.Link(second == null || second == first ? [first] : [first, second], []);
        var item = Bind(first, kind != FrozenKind.Array);
        var value = second == null ? null : second == first ? item : Bind(second, false);
        var schema = kind switch
        {
            FrozenKind.Array => FrozenCollectionSchema.Array(item.Shape),
            FrozenKind.Set => FrozenCollectionSchema.Set(item.Shape),
            _ => FrozenCollectionSchema.Map(item.Shape, value!.Shape)
        };
        cancellation.ThrowIfCancellationRequested();
        return new(schema, count, Rows(item, value, count, meter, cancellation));

        Body Bind(string name, bool key)
        {
            var link = links[name];
            if (link.Entry.Inputs is not ["int"])
                throw new InvalidDataException($"Frozen producer '{name}' must take one int index.");
            var output = link.Entry.Output;
            if (!snapshot.RecordResults.ContainsKey(name))
                return new(name, link, FrozenShape.Scalar(output), null);
            if (key) throw new InvalidDataException($"Frozen key producer '{name}' must return a scalar.");
            var shape = FrozenShape.Record(snapshot, name);
            return new(name, link, shape, new(shape, RecordLayout.Ports(output).First().Layout));
        }
    }

    private static IEnumerable<FrozenItem> Rows(Body item, Body? value, int count,
        CheckedWorkMeter meter, CancellationToken cancellation)
    {
        for (int i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            meter.Charge(new(0, 1, 0));
            // A map invokes both bodies even when their names are equal.
            var keyOrItem = item.Run(i, meter, cancellation);
            yield return new(keyOrItem, value?.Run(i, meter, cancellation));
        }
    }

    private sealed class Body(string name, LinkedEntry link, FrozenShape shape, Projection? record)
    {
        public FrozenShape Shape => shape;
        private readonly EntryRunner runner = new(link,
            static (_, _) => throw new InvalidOperationException("No host available to a frozen producer."), null, 0);

        public object Run(int index, CheckedWorkMeter meter, CancellationToken cancellation)
        {
            try
            {
                object result = runner.RunChecked([index], cancellation, null, meter);
                return record == null ? result : record.Convert(result, cancellation);
            }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } reason)
            {
                throw new InvalidDataException($"Frozen producer '{name}' at index {index} failed ({reason}). {error.Message}", error);
            }
        }
    }

    // Resolve nested shapes once. Only one published row is converted at a
    // time, in declared field order regardless of dictionary enumeration.
    private sealed class Projection(FrozenShape shape, RecordLayout layout)
    {
        private readonly (string Name, Projection? Child)[] fields = [.. layout.Fields.Select(f =>
            (f.Name, f.Child == null ? null : new Projection(shape.Field(f.Name), f.Child)))];

        public FrozenRow Convert(object result, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (result is not PublishedRecord row || row.Type != layout.Name || row.Fields.Count != fields.Length)
                throw new InvalidDataException($"Expected published record '{layout.Name}'.");
            var values = new object[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                var (name, child) = fields[i];
                if (!row.Fields.TryGetValue(name, out var value))
                    throw new InvalidDataException($"Missing published field '{name}'.");
                values[i] = child == null ? value : child.Convert(value, cancellation);
            }
            return shape.Row(values);
        }
    }
}
