// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation.Proofs;

namespace Monad.Library;

internal static class ProofCommands
{
    internal static int Write(string[] files)
    {
        var bytes = Load(files).Write();
        Console.OpenStandardOutput().Write(bytes);
        return 0;
    }

    // Explicit compilation inputs only. Never search for proofs adjacent to
    // an application, load a provider or execute an arbitrary proof plugin.
    internal static ProofModel Load(string[] files)
    {
        if (files is [var path] && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var model = ProofModel.Read(Read(path, ProofModel.MaxBytes));
            ProofChecker.Check(model);
            return model;
        }
        if (files.Length is < 1 or > 64 || files.Any(f => !GiveProject.IsSourcePath(f)))
            throw new InvalidDataException("Expected one theorem model (.json) or 1..64 Give source files (.gv).");
        var sources = ImmutableArray.CreateBuilder<SourceText>(files.Length);
        int remaining = 8 << 20;
        var utf8 = new UTF8Encoding(false, true);
        foreach (string file in files)
        {
            var data = Read(file, Math.Min(1 << 20, remaining));
            remaining -= data.Length;
            try { sources.Add(new(utf8.GetString(data).TrimStart('\uFEFF'), file)); }
            catch (DecoderFallbackException e)
            { throw new InvalidDataException($"Invalid UTF-8 in theorem source {file} at byte {e.Index}.", e); }
        }
        return new GiveTheorems(sources.MoveToImmutable()).Model;
    }

    private static byte[] Read(string path, int limit)
    {
        using var input = File.OpenRead(path);
        long size = input.Length;
        if (size > limit) throw new InvalidDataException($"Theorem input {path} exceeds {limit} bytes.");
        byte[] bytes = new byte[size];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Theorem input grew while reading.");
        return bytes;
    }
}
