// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Monad.Library;
using Monad.Library.Duplex;

namespace Give.Offline;

internal static class Compilation
{
    internal static void WriteDuplex(string target, bool source, string input, string destination, string? endpoint) =>
        Publish(target, destination, () =>
        {
            var profile = new DuplexProfile(endpoint);
            var bytes = source ? DuplexProfile.Plan(input) : ModelCompiler.Read(input);
            ModelCompiler.Write(target, bytes, destination, duplex: profile);
        });

    internal static void Write(string target, byte[] bytes, string destination, bool wasi) =>
        Publish(target, destination, () => ModelCompiler.Write(target, bytes, destination, Link, wasi));

    private static void Publish(string target, string destination, Action write)
    {
        try { write(); }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"Target '{target}': {error.Message}", error);
        }
        Session.Info($"Built {target} in {Path.GetFullPath(destination)}.");
    }

    private static void Link(string work)
    {
        string linker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "native-tools", "compile"));
        if (!File.Exists(linker))
            throw new InvalidDataException("Native AOT tools are missing from this kit. No image was published.");
        using var process = Process.Start(new ProcessStartInfo(linker)
        {
            UseShellExecute = false, WorkingDirectory = work, ArgumentList = { "link" }
        }) ?? throw new InvalidOperationException("Could not start the Native AOT linker.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Native AOT failed. No image was published.");
    }
}
