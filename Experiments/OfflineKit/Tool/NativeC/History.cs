// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Give.Offline;

internal sealed partial class ConsoleC
{
    // A cross-column read can refer to a much older generation than the
    // current visit. Keep typed rows only along the unresolved dependency
    // chain. The previous pointer is always checked for adjacency, since a
    // lookup can skip many visits before demanding its first field.
    private Value[] DeclareHistory(int id, Value[] fields)
    {
        Line($"typedef struct row_{id} Row_{id};");
        Line($"struct row_{id} {{");
        Statement($"Row_{id} *previous, *next;");
        Statement("int64_t at;");
        Statement("uint64_t ready;");
        Statement("unsigned retry;");
        Statement($"Fault error[{fields.Length}];");
        for (int i = 0; i < fields.Length; i++) Statement($"{Storage(fields[i].Type)} v{i};");
        Line("};");
        Line($"static Row_{id} *latest_{id}, *previous_{id};");
        Line($"static void discard_{id}(Row_{id} *row) {{");
        Statement("while (row) {");
        Statement($"    Row_{id} *previous = row->previous;");
        for (int i = 0; i < fields.Length; i++)
            if (fields[i].OwnsText) Statement($"    drop(&row->v{i});");
        Statement("    free(row);");
        Statement("    row = previous;");
        Statement("}");
        Line("}");
        return fields.Select((f, i) => new Value(id, f.Type, true)
        {
            Data = $"previous_{id}->v{i}",
            Demand = $"(previous_{id} && (previous_{id}->ready & (UINT64_C(1) << {i})) " +
                     $"? previous_{id}->error[{i}] : (pending_{id} = {i + 1}, success))"
        }).ToArray();
    }

    // Each update is an ordinary generated function. The outer loop resolves
    // missing operands in their actual evaluation order. Returning to a row
    // reuses the completed fields and retries only the suspended expression.
    // No recursive C calls or re-execution of a Console operation are needed.
    private Value[] EmitHistory(int id, Value item, Value[] seeds, Value[] changes, Value source, bool range, int distance)
    {
        int width = seeds.Length;
        ulong all = ulong.MaxValue >> (64 - width);
        Line($$"""
            static Row_{{id}} *insert_{{id}}(int64_t at, Row_{{id}} *previous, Row_{{id}} *next) {
                Row_{{id}} *row = calloc(1, sizeof *row);
                if (row) {
                    row->at = at;
                    row->previous = previous;
                    row->next = next;
                    if (previous) previous->next = row;
                    if (next) next->previous = row;
                    else latest_{{id}} = row;
                }
                return row;
            }
            static Fault state_{{id}}(int64_t goal, unsigned field) {
                Row_{{id}} *row = latest_{{id}};
                if (!row || row->at < goal) row = insert_{{id}}(goal, row, NULL);
                if (!row) return host_error(NO_MEMORY);
                for (;;) {
                    uint64_t bit = UINT64_C(1) << field;
                    if (!(row->ready & bit)) {
                        Fault f = success;
                        pending_{{id}} = 0;
                        if (row->at) {
                            previous_{{id}} = row->previous;
                            if (previous_{{id}} && previous_{{id}}->at + 1 != row->at) previous_{{id}} = NULL;
                            reset_{{id}}();
            """);
        if (source.Type == "text")
        {
            Statement($"                f = symbol_at(&{item.Data}, &{source.Data}, (int32_t)(row->at - 1));");
            Statement("                if (f.first) return f;");
        }
        else
        {
            string start = range ? source.Data : "0";
            Statement($"                {item.Data} = (int32_t)((int64_t){start} + row->at - 1);");
        }
        if (recordings.Contains(id)) Statement($"                input_{id} = &inputs_{id}[row->at - 1];");
        Statement("            }");
        for (int i = 0; i < width; i++)
        {
            Statement($"            if (field == {i}) {{");
            Statement($"                f = row->at ? {changes[i].Demand} : {seeds[i].Demand};");
            Statement($"                if (!pending_{id} && !f.first)");
            Statement($"                    row->v{i} = row->at ? {changes[i].Assign} : {seeds[i].Assign};");
            Statement("            }");
        }
        Line($$"""
                        if (pending_{{id}}) {
                            row->retry = field;
                            field = pending_{{id}} - 1;
                            if (!previous_{{id}} && !insert_{{id}}(row->at - 1, row->previous, row))
                                return host_error(NO_MEMORY);
                            row = row->previous;
                            continue;
                        }
                        row->error[field] = f;
                        row->ready |= bit;
                        if (row->ready == UINT64_C(0x{{all:X}})) {
                            discard_{{id}}(row->previous);
                            row->previous = NULL;
                        }
                    }
                    if (!row->next) return row->error[field];
                    row = row->next;
                    field = row->retry;
                }
            }
            """);
        string fetch = $"state_{id}";
        if (distance > 0 && source.Type == "int" && seeds.All(s => s.Immediate))
        {
            fetch = $"prefix_{id}";
            EmitPrefix(id, item, changes, range ? source.Data : "0", distance);
        }
        return seeds.Select((s, i) => new Value(id, s.Type, true)
        {
            Data = $"latest_{id}->v{i}",
            Demand = $"{fetch}(visits_{id}, {i})"
        }).ToArray();
    }

    // All fields of the old prefix are necessary, but not necessarily
    // the final row. Keep failures in their original fields. A later
    // expression still decides which one is observable and in what order.
    private void EmitPrefix(int id, Value item, Value[] updates, string first, int distance)
    {
        Line($$"""
            static Fault prefix_{{id}}(int64_t goal, unsigned field) {
                int64_t limit = goal - {{distance}};
                if (limit >= 0 && (!latest_{{id}} || latest_{{id}}->at < limit)) {
                    int64_t start = latest_{{id}} ? latest_{{id}}->at : 0;
                    for (unsigned c = 0; c < {{updates.Length}}; ++c) {
                        Fault f = state_{{id}}(start, c);
                        if (f.required) return f;
                    }
                    while (latest_{{id}}->at < limit) {
                        Row_{{id}} next = { .at = latest_{{id}}->at + 1, .ready = latest_{{id}}->ready };
                        previous_{{id}} = latest_{{id}};
                        reset_{{id}}();
                        {{item.Data}} = (int32_t)((int64_t){{first}} + next.at - 1);
            """);
        for (int i = 0; i < updates.Length; i++)
        {
            Statement($"        next.error[{i}] = {updates[i].Demand};");
            Statement($"        if (!next.error[{i}].first) next.v{i} = {updates[i].Data};");
        }
        Line($$"""
                        *latest_{{id}} = next;
                    }
                }
                return state_{{id}}(goal, field);
            }
            """);
    }
}
