// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

internal static partial class FrozenCommands
{
    private sealed class Deployment
    {
        private readonly string root;
        private readonly CancellationToken token;
        internal bool IsQuery { get; }

        internal Deployment(string directory, CancellationToken token)
        {
            var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
            if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Expected an existing frozen deployment directory without links.");
            root = folder.FullName;
            this.token = token;
            IsQuery = Present("query.json");
            if (IsQuery == Present("reader.json"))
                throw new InvalidDataException("Expected exactly one of query.json or reader.json.");

            bool Present(string file)
            {
                string path = Path.Combine(root, file);
                return Path.Exists(path) || new FileInfo(path).LinkTarget != null;
            }
        }

        private FileStream Open(string name, long max)
        {
            var info = new FileInfo(Path.Combine(root, name));
            if (info.LinkTarget != null || info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Frozen deployment files must not be links.");
            // Reject empty files and named pipes before opening. Check the
            // opened handle as well in case the file changed between checks.
            if (!info.Exists || info.Length <= 0 || info.Length > max)
                throw new InvalidDataException($"Missing, empty or oversized {name}.");
            var stream = info.OpenRead();
            try
            {
                if (!stream.CanSeek || stream.Length != info.Length)
                    throw new InvalidDataException($"Invalid or changing {name}.");
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        private byte[] Bytes(string name, int max)
        {
            using var source = Open(name, max);
            long length = source.Length;
            if (length > max) throw new InvalidDataException($"Oversized {name}.");
            var bytes = new byte[length];
            source.ReadExactly(bytes);
            if (source.ReadByte() != -1) throw new InvalidDataException($"{name} changed while loading.");
            return bytes;
        }

        // The local table digest is metadata. Bind the canonical program to
        // the verified directory and check independent approval before loading.
        private (T Program, FrozenTable Table) Load<T>(Func<FrozenIndex, T> bind)
        {
            string tablePin = Encoding.ASCII.GetString(Bytes("table.sha256", 64));
            var policy = new FrozenTableLimits();
            using var file = Open("table.gtb", policy.StoredBytes + 16 + 40 * policy.Blobs + 112 * policy.Bindings);
            var index = FrozenTable.Verify(file, tablePin, token);
            var program = bind(index);
            file.Position = 0;
            return (program, FrozenTable.Load(file, tablePin, policy, token));
        }

        internal (FrozenQuery Query, FrozenTable Table) Query(string approvedPin)
        {
            var original = Bytes("query.json", FrozenQuery.MaxBytes);
            return Load(index =>
            {
                var query = FrozenQuery.Read(original, index);
                if (query.Pin != approvedPin) throw new InvalidDataException("Unapproved frozen query.");
                index.ValidateBindings(query.References.AsSpan());
                return query;
            });
        }

        internal (FrozenReader Reader, FrozenTable Table) Reader(string approvedPin)
        {
            if (IsQuery) throw new InvalidDataException("Numeric deployment requires a frozen bytes reader.");
            var original = Bytes("reader.json", ScalarPlan.MaxBytes);
            var plan = ScalarPlan.Read(original);
            if (!original.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(plan.Write())))
                throw new InvalidDataException("Expected the original canonical frozen reader bytes.");
            return Load(index =>
            {
                var reader = FrozenReader.Create(plan, index);
                if (reader.Pin != approvedPin) throw new InvalidDataException("Unapproved frozen reader.");
                return reader;
            });
        }
    }
}
