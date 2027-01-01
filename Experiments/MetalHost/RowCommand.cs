// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.MetalHost;
using Table = Monad.MapExecution.GiveComponent<Monad.MapExecution.PublishedRecord[], Monad.MapExecution.PublishedRecord[]>;

internal static partial class LoopCommand
{
    // The file transport ends at the application boundary. The function
    // and its dependencies receive ordinary typed Give collections.
    internal static int RunRows(string[] args)
    {
        using var stop = new CancellationTokenSource();
        void Cancel(object? _, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            return Rows(args, stop.Token);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token)
        {
            Console.Error.WriteLine("Canceled.");
            return 130;
        }
        catch (Exception e) when (e is IterationLimitException or EntryCallLimitException or CheckedWorkLimitException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    private static int Rows(string[] args, CancellationToken token)
    {
        string mode = args[0];
        bool inspect = mode is "msl" or "explain";
        if ((!inspect && mode is not ("checked" or "prepared" or "cpu" or "gpu" or "auto" or "compare")) ||
            args.Length < (inspect ? 4 : 5))
            throw new InvalidDataException("Expected a device mode, --rows ENTRY, dependencies, source and CSV for execution.");

        int marker = Array.IndexOf(args, "--batches", 3);
        bool batches = marker >= 0;
        if (batches && (inspect || marker < 4 || marker + 1 == args.Length ||
            Array.IndexOf(args, "--batches", marker + 1) >= 0))
            throw new InvalidDataException("Expected SOURCE.gv --batches INPUT.csv [INPUT.csv ...].");
        int end = batches ? marker : inspect ? args.Length : args.Length - 1;
        var component = BindRows(args[2], args[3..end], token);
        var input = new RowFormat(component.Input);
        var output = new RowFormat(component.Output);
        if (component.RequiresRowBounds && mode == "msl")
            throw new NotSupportedException("This component needs input bounds before shader emission.");
        if (mode is "gpu" or "compare" or "msl" && component.Reduction == null && !component.RequiresRowBounds)
            throw new NotSupportedException(component.ReductionRefusal ?? "No grouped reduction for this component.");
        if (inspect)
        {
            string result = mode == "msl" ? GroupedMetal.Emit(component.Reduction!, false) : Describe(component, input, output);
            using var stream = Output();
            stream.Write(Encoding.UTF8.GetBytes(result));
            return 0;
        }

        // Each input is an independent invocation. Earlier complete
        // tables stay published if a later batch fails. Never retry a write.
        using var session = batches && mode is "gpu" or "auto" or "compare" ? new GroupedMetalSession() : null;
        GroupedDevice device = session == null ? GroupedMetal.Run : session.Run;
        var adaptive = batches && mode == "auto" ? component.CreateBatchRunner(device) : null;
        using var sink = Output();
        int first = batches ? marker + 1 : args.Length - 1;
        for (int i = first; i < args.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var data = ReadRows(args[i], input, component.Input.Capacity, token);
            if (!WriteRows(component, mode, device, adaptive, data, input, output, batches ? i - first : null, sink, token))
                return 1;
        }
        return 0;
    }

    private static bool WriteRows(Table component, string mode, GroupedDevice device, Table.BatchRunner? adaptive,
        PublishedRecord[] data, RowFormat input, RowFormat output, int? batch, Stream sink, CancellationToken token)
    {
        PublishedRecord[] answer;
        ComponentRun execution = new(mode, 0, 0, 0);
        try
        {
            answer = mode switch
            {
                "checked" => component.RunChecked(data, token),
                "prepared" => component.RunPrepared(data, token),
                "cpu" => component.Run(data, out execution, token: token),
                "auto" when adaptive != null => adaptive.Run(data, out execution, token),
                _ => component.RunWithDevice(data, device, mode switch
                {
                    "auto" => GroupedDeviceMode.Automatic,
                    "compare" => GroupedDeviceMode.Compare,
                    _ => GroupedDeviceMode.Required
                }, out execution, token: token)
            };
        }
        catch (Exception error) when (error is not InvalidDataException && ScalarRunner.Classify(error) is { } failure)
        {
            Console.Error.WriteLine($"{component.Name} failed with {failure}." +
                (batch == null ? "" : $" batch={batch}"));
            return false;
        }

        // No output, including a header, before a complete validated result.
        var csv = new StringBuilder();
        if (batch is null or 0)
        {
            if (batch != null) csv.Append("@batch,");
            csv.Append(output.Header).Append('\n');
        }
        foreach (var row in answer)
        {
            token.ThrowIfCancellationRequested();
            if (batch != null) csv.Append(batch.Value.ToString(CultureInfo.InvariantCulture)).Append(',');
            output.Write(csv, row);
            csv.Append('\n');
        }
        byte[] bytes = Encoding.UTF8.GetBytes(csv.ToString());
        token.ThrowIfCancellationRequested();
        sink.Write(bytes);
        Console.Error.WriteLine($"{component.Name} path={execution.Path} rows={data.Length} results={answer.Length} " +
            $"ranges={execution.Ranges} peakWorkers={execution.PeakWorkers} vectorBlocks={execution.VectorBlocks}" +
            (batch == null ? "" : $" batch={batch}") +
            (execution.Placement == null ? "" : $" keys={execution.Placement}"));
        if (execution.Reason != null) Console.Error.WriteLine(execution.Reason);
        if (component.RequiresRowBounds && execution.Reduction is { } proof)
            Console.Error.WriteLine($"admitted rows={proof.MaximumRows} maxKey={proof.MaximumKey} " +
                (proof.MaximumRowsPerKey == proof.MaximumRows ? "" : $"maxRowsPerKey={proof.MaximumRowsPerKey} ") +
                string.Join(' ', proof.InputRanges.Select(b => $"{input.Paths[b.Field]}={b.Minimum}..{b.Maximum}")));
        return true;
    }

    private static Table BindRows(string name, string[] files, CancellationToken token)
    {
        var budget = new GiveBuildBudget { Cancellation = token };
        var sources = new List<SourceText>();
        var modules = new List<(ReadOnlyMemory<byte>, string)>();
        int index = 0;
        while (index < files.Length - 1)
        {
            token.ThrowIfCancellationRequested();
            if (sources.Count + modules.Count >= budget.Units - 1)
                throw new InvalidDataException("Too many source files or module dependencies.");
            if (files[index] == "--source" && index + 2 < files.Length)
            {
                sources.Add(GiveProject.LoadStandalone(files[index + 1]).SourceText);
                index += 2;
            }
            else if (files[index] == "--module" && index + 3 < files.Length)
            {
                using var stream = File.OpenRead(files[index + 1]);
                if (stream.Length > GiveModule.MaxBytes) throw new InvalidDataException("Module exceeds 4 MiB.");
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1) throw new InvalidDataException("Module changed during read.");
                modules.Add((bytes, files[index + 2]));
                index += 3;
            }
            else throw new InvalidDataException("Expected --source LIBRARY.gv or --module FILE SHA256.");
        }
        sources.Add(GiveProject.LoadStandalone(files[^1]).SourceText);
        var pins = modules.Count == 0 ? [] : GiveModule.ReadMany(modules, budget.Constants, token);
        return GivePackage.BindComponent<PublishedRecord[], PublishedRecord[]>(name, [.. sources], pins, budget);
    }

    // The saved type determines the field order. CSV only names the
    // leaves. Construct and publish the original records at the boundary.
    private sealed class RowFormat
    {
        private readonly ComponentType row;
        internal string Name => row.Name;
        internal string[] Paths { get; }
        internal string Header => string.Join(',', Paths);

        internal RowFormat(ComponentType type)
        {
            if (type.Element is not { Scalar: false, IsUnion: false } item)
                throw new InvalidDataException("Row files require public records with int fields.");
            var names = new List<string>();
            row = item;
            Collect(item, "");
            Paths = [.. names];

            void Collect(ComponentType child, string prefix)
            {
                if (child.Element != null || child.IsUnion || child.Scalar && child.Name != "int")
                    throw new InvalidDataException("Row files require public records with int fields.");
                if (child.Scalar) names.Add(prefix);
                else foreach (var f in child.Fields)
                    Collect(f.Type, prefix.Length == 0 ? f.Name : prefix + "." + f.Name);
            }
        }

        internal PublishedRecord Read(string[] cells, int number)
        {
            if (cells.Length != Paths.Length)
                throw new InvalidDataException($"Row {number} needs {Paths.Length} integer cells.");
            int index = 0;
            return Record(row);

            PublishedRecord Record(ComponentType type)
            {
                var fields = new Dictionary<string, object>(type.Fields.Length, StringComparer.Ordinal);
                foreach (var (name, child) in type.Fields)
                {
                    if (!child.Scalar) fields.Add(name, Record(child));
                    else
                    {
                        string cell = cells[index];
                        if (cell.Length > 11 || !int.TryParse(cell, NumberStyles.AllowLeadingSign,
                                CultureInfo.InvariantCulture, out int value))
                            throw new InvalidDataException($"Invalid int in row {number}, field {Paths[index]}.");
                        index++;
                        fields.Add(name, value);
                    }
                }
                return new(type.Name, fields);
            }
        }

        internal void Write(StringBuilder csv, PublishedRecord record)
        {
            bool first = true;
            Append(row, record);

            void Append(ComponentType type, PublishedRecord value)
            {
                foreach (var (name, child) in type.Fields)
                {
                    if (!child.Scalar) Append(child, (PublishedRecord)value.Fields[name]);
                    else
                    {
                        if (!first) csv.Append(',');
                        first = false;
                        csv.Append(((int)value.Fields[name]).ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
        }
    }

    private static PublishedRecord[] ReadRows(string path, RowFormat type, int capacity, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        using var lines = Program.Lines(file).GetEnumerator();
        string header = type.Header;
        if (!lines.MoveNext() || lines.Current != header)
            throw new InvalidDataException($"Expected header '{header}' for {type.Name}.");
        var rows = new List<PublishedRecord>();
        while (lines.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count >= capacity) throw new InvalidDataException($"Expected at most {capacity} input rows.");
            rows.Add(type.Read(lines.Current.Split(','), rows.Count + 1));
        }
        return [.. rows];
    }

    private static string Describe(Table table, RowFormat input, RowFormat output)
    {
        var result = new StringBuilder().AppendLine($"{table.Name}({table.Input.Name}) -> {table.Output.Name}");
        if (table.RequiresRowBounds)
        {
            var names = table.RequiredBounds.Select(i => input.Paths[i]);
            return result.AppendLine("grouped when keys, expressions and totals fit the current batch")
                .AppendLine($"checked input bounds: row count{string.Concat(names.Select(n => ", " + n))}").ToString();
        }
        if (table.Reduction is not { } proof)
            return result.AppendLine($"prepared only. {table.ReductionRefusal ?? "No grouped reduction."}").ToString();
        var fields = input.Paths;
        result.AppendLine($"grouped rows={proof.MaximumRows} keys={proof.Groups} seed=0 key=%{proof.Key.Id} maxKey={proof.MaximumKey}");
        result.AppendLine($"reads {string.Join(", ", proof.Reads.Select(i => $"{i} {fields[i]}"))}");
        foreach (var term in proof.Expressions)
        {
            string args = term.Op switch
            {
                "Load" => fields[term.Number],
                "Const" => term.Number.ToString(CultureInfo.InvariantCulture),
                _ => string.Join(' ', term.Args.Select(t => $"%{t.Id}"))
            };
            result.AppendLine($"%{term.Id} = {term.Op} {args}");
        }
        for (int i = 0; i < proof.Fields.Count; i++)
        {
            var field = proof.Fields[i];
            result.AppendLine($"{output.Paths[i]} = {field.Operation} %{field.Value.Id} max={field.Maximum}");
        }
        return result.ToString();
    }
}
