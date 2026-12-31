using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Read trusted local campaign assemblies without invoking any benchmark method.
var root = Path.GetFullPath(args.Single());
var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
    .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
var modules = new[] { "Monad.Runtime", "Quoting", "Driver" }.ToDictionary(name => name,
    name => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, name + ".dll")));
var entries = new Dictionary<string, object>();
foreach (var (name, owner) in modules)
{
    foreach (var type in owner.GetTypes())
    {
        var full = type.FullName!;
        if (name == "Monad.Runtime" && !full.StartsWith("Monad.Runtime.AsyncFrame")) continue;
        if (name == "Driver" && full != "Job" && !full.StartsWith("Job+<Reference>")) continue;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
        {
            if (name == "Driver" && method.Name is not ("Reference" or "MoveNext")) continue;
            if (name == "Monad.Runtime" && method.Name is not
                ("Invoke" or "Get" or "Claim" or "Join" or ".ctor" or "MoveNext")) continue;
            var body = method.GetMethodBody()?.GetILAsByteArray();
            if (body == null) continue;
            var calls = new List<string>();
            var operations = new SortedDictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < body.Length;)
            {
                int code = body[i++];
                if (code == 0xfe) code = (code << 8) + body[i++];
                var op = opcodes[(ushort)code];
                operations[op.Name!] = operations.GetValueOrDefault(op.Name!) + 1;
                if (op.OperandType == OperandType.InlineMethod)
                {
                    var member = method.Module.ResolveMethod(BitConverter.ToInt32(body, i),
                        type.GetGenericArguments(), method is MethodInfo m ? m.GetGenericArguments() : null)!;
                    calls.Add($"{member.DeclaringType?.Name}.{member.Name}");
                }
                i += op.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(body, i),
                    _ => 4
                };
                if (i > body.Length) throw new InvalidDataException("Malformed IL");
            }
            var key = full + "::" + method.Name + "/" + method.GetParameters().Length;
            entries.Add(key, new { bytes = body.Length, instructions = operations.Values.Sum(), operations, calls });
        }
    }
}
var pins = modules.ToDictionary(pair => pair.Key,
    pair => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(pair.Value.Location))));
Console.WriteLine(JsonSerializer.Serialize(new { pins, entries }));
