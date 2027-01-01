// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace ImportEffects;

// Physical devices in the fake world. The oracle never receives a manifest, review or plan.
// A non-shareable reader occupies the whole device, just as a writer does.
[Flags]
internal enum Device { None = 0, Warehouse = 1, Bank = 2, Outbox = 4 }

internal readonly record struct Behavior(Device Exclusive, Device Shared = Device.None, bool Child = false);

internal static class Oracle
{
    // First build independent scripts from the actual lifetime of each provider. Enumerate
    // every shuffle preserving each script, then discard illegal intervals on physical devices.
    public static HashSet<string> Legal(Behavior[] actual, int faults, bool serial)
    {
        var scripts = new List<string>();
        for (int i = 0; i < actual.Length; i++)
        {
            var script = $"{(char)('a' + i)}{(char)('A' + i)}";
            if (actual[i].Child) script += i;
            scripts.Add(script);
            if (serial && (faults & (1 << i)) != 0) break;
        }

        if (serial) return [string.Concat(scripts)];
        var legal = new HashSet<string>();
        var offsets = new int[scripts.Count];
        int total = scripts.Sum(s => s.Length);
        Shuffle("");
        return legal;

        void Shuffle(string prefix)
        {
            if (prefix.Length == total)
            {
                for (int i = 0; i < scripts.Count; i++)
                for (int j = i + 1; j < scripts.Count; j++)
                {
                    var left = actual[i];
                    var right = actual[j];
                    var busy = (left.Exclusive & (right.Exclusive | right.Shared))
                             | (right.Exclusive & left.Shared);
                    if (busy != Device.None && prefix.IndexOf(scripts[i][^1]) > prefix.IndexOf(scripts[j][0]))
                        return;
                }
                legal.Add(prefix);
                return;
            }

            for (int i = 0; i < scripts.Count; i++)
            {
                if (offsets[i] == scripts[i].Length) continue;
                var next = scripts[i][offsets[i]++];
                Shuffle(prefix + next);
                offsets[i]--;
            }
        }
    }
}
