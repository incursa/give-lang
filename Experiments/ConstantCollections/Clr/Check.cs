// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
#if !NATIVE
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
#endif

// A-Z by wire value, including I/L = 1, O = 0 and U = miss.
// The deployed table and the Give encoder are both outside this oracle.
byte[] table = args[0] switch
{
    "Alphabet" => [10,11,12,13,14,15,16,17,1,18,19,1,20,21,0,22,23,24,25,26,255,27,28,29,30,31],
    "Repeat" => [255,224,193,162,131,100,69,38],
    "Guard" => [],
    _ => throw new ArgumentException()
};
#if !NATIVE
Inspect(table, args[1]);
#endif

int count = 0;
void Check(long[]? cells, int status, long value = 0)
{
    long result = -42;
    int actual = Numeric.Run(cells!, out result);
    if ((actual, result) != (status, value))
    {
        var row = cells == null ? "null" : $"[{string.Join(",", cells)}]";
        throw new Exception($"{args[0]} {row} expected ({status},{value}), got ({actual},{result})");
    }
    count++;
}

Check(null, 5);
Check([], 5);
Check([0, 0], 5);
foreach (long n in new[] { long.MinValue, -2147483649L, 2147483648L, 1L << 32, long.MaxValue })
    Check([n], 5);

switch (args[0])
{
    case "Alphabet":
        foreach (int c in new[] { -1, 0xd800, 0xdfff, 0x110000 }) Check([c], 5);
        foreach (int c in Enumerable.Range(0, 128).Concat([0xd7ff, 0xe000, 0x10000, 0x10ffff]))
        {
            int digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'Z' ? table[c - 'A'] : -1;
            Check([c], 0, digit == 255 ? -1 : digit);
        }
        break;
    case "Repeat":
        foreach (int n in new[] { int.MinValue, -1, 8, int.MaxValue }) Check([n], 3);
        for (int n = 0; n < table.Length; n++) Check([n], 0, (table[n] << 8) | table[7 - n]);
        break;
    case "Guard":
        Check([int.MinValue], 0, 77);
        Check([0], 5); // Valid ABI, invalid ByteAt.
        Check([1], 3); // Bracket bounds.
        Check([int.MaxValue], 3);
        Check([-1], 0, 77);
        break;
}
Console.WriteLine($"PASS {args[0]} ({count} calls)");

#if !NATIVE
static void Inspect(byte[] expected, string pin)
{
    var assembly = typeof(Numeric).Assembly;
    var bytes = File.ReadAllBytes(assembly.Location);
    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
        throw new InvalidDataException("Loaded DLL differs from the build manifest.");
    using var pe = new PEReader(new MemoryStream(bytes));
    var md = pe.GetMetadataReader();
    if (assembly.GetExportedTypes() is not [{ FullName: "Give.Generated.Numeric", IsAbstract: true, IsSealed: true } api]
        || api.GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            is not [MethodInfo { Name: "Run", IsStatic: true, IsGenericMethod: false } run]
        || run.ReturnType != typeof(int) || run.GetParameters() is not [{ IsIn: true } input, { IsOut: true } output]
        || input.ParameterType != typeof(long[]) || output.ParameterType != typeof(long).MakeByRefType()
        || md.MethodDefinitions.Count != 1 || md.MemberReferences.Count != 0)
        throw new InvalidDataException("Unexpected numeric API, helper or external member reference.");

    if (md.FieldDefinitions.Count != (expected.Length == 0 ? 0 : 1))
        throw new InvalidDataException("Missing, duplicated or unexpected storage.");
    if (expected.Length == 0) return;
    var field = api.GetFields(BindingFlags.Static | BindingFlags.NonPublic).Single();
    int rva = md.GetFieldDefinition(md.FieldDefinitions.Single()).GetRelativeVirtualAddress();
    if (rva == 0 || field.Attributes != (FieldAttributes.Private | FieldAttributes.Static |
            FieldAttributes.InitOnly | FieldAttributes.HasFieldRVA)
        || field.FieldType.StructLayoutAttribute?.Size != expected.Length
        || !pe.GetSectionData(rva).GetContent(0, expected.Length).AsSpan().SequenceEqual(expected))
        throw new InvalidDataException("Expected one private read-only field containing the exact table.");
}
#endif
