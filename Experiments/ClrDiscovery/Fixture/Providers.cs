// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DiscoveryFixture;

public sealed class Providers
{
    // Discovery and the method-group compilation test must not execute the fixture.
#pragma warning disable CA2255 // Deliberate module initializer for this test DLL.
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("DISCOVERY_SENTINEL") is string path)
            File.WriteAllText(path, "fixture executed");
    }
#pragma warning restore CA2255

    public static int Convert(string text) => int.Parse(text);
    public static string Convert(int number) => number.ToString();
    public static string Convert(long number) => number.ToString();
    public static string[] Slice(string[] lines, int start) => lines[start..];
    public static Task<byte[]> Fetch(string path, CancellationToken stop) =>
        Task.FromResult(Array.Empty<byte>());
    public static Task<string[]> Fetch(byte[] data, string key, CancellationToken stop) =>
        Task.FromResult(Array.Empty<string>());
    public static class Nested
    {
        public static byte[] @event(byte[] data) => data;
    }

    // Metadata cannot establish purity even for a compatible synchronous shape.
    public static int Log(int value) { Console.WriteLine(value); return value; }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    public static int Unmanaged(int value) => value;
    [System.Runtime.InteropServices.DllImport("MissingFixtureLibrary")]
    public static extern int Native(int value);

    public static T Generic<T>(T value) => value;
    public static int Reference(ref int value) => value;
    public static ref int ReturnRef(ref int value) => ref value;
    public static int MissingInput() => 0;
    public static int Excess(int a, int b, int c) => a + b + c;
    public static int Matrix(byte[,] matrix) => matrix.Length;
    public static int Jagged(string[][] rows) => rows.Length;
    public static int TaskInput(Task<int> input) => 0;
    public static void NoResult(string input) { }
    public static int SynchronousToken(int value, CancellationToken token) => value;
    public static Task<int> NoToken(int value) => Task.FromResult(value);
    public static Task<int> WrongOrder(CancellationToken stop, int value) => Task.FromResult(value);
    public static Task<int> TokenOnly(CancellationToken stop) => Task.FromResult(0);
    public static Task NoTaskResult(int input, CancellationToken stop) => Task.CompletedTask;
    public static Task<Task<string>> NestedTask(int input, CancellationToken stop) =>
        Task.FromResult(Task.FromResult(""));
    public static ValueTask<int> Value(int input, CancellationToken stop) => new(input);
    public int Instance(int value) => value;
    public static int Counter { get; set; }
    private static int PrivateMethod(int value) => value;
}

public static class GenericType<T>
{
    public static int Open(int value) => value;
}

internal static class InternalType
{
    public static int Hidden(int value) => value;
}
