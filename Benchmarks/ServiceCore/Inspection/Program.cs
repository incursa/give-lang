using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;

var folder = Path.GetFullPath(args[0]);
var file = Path.Combine(folder, "Quoting.dll");
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));
Assembly.LoadFrom(Path.Combine(folder, "Monad.Runtime.dll"));
var assembly = Assembly.LoadFrom(file);
var codes = typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
    .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => unchecked((ushort)c.Value));
const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                           BindingFlags.Static | BindingFlags.DeclaredOnly;
foreach (var type in assembly.GetTypes().OrderBy(t => t.FullName))
{
    var fields = type.GetFields(flags);
    Console.WriteLine($"{type.FullName} interfaces=[{string.Join(",",type.GetInterfaces().Select(t => t.Name))}] " +
        $"providers={fields.Count(f => f.Name.StartsWith("Provider",StringComparison.Ordinal))}");
    foreach (var method in type.GetMethods(flags).OrderBy(m => m.MetadataToken))
    {
        byte[] il = method.GetMethodBody()!.GetILAsByteArray()!;
        int i = 0, count = 0, branches = 0, labels = 0;
        List<string> calls = [];
        while (i < il.Length)
        {
            var key = il[i++] is 0xfe ? (ushort)(0xfe00 | il[i++]) : il[i-1];
            var op = codes[key];
            count++;
            if (op.FlowControl == FlowControl.Cond_Branch) branches++;
            if (op.OperandType == OperandType.InlineMethod)
            {
                var target = method.Module.ResolveMethod(BitConverter.ToInt32(il, i))!;
                calls.Add(op.Name + " " + target.DeclaringType!.Name + "." + target.Name);
            }
            if (op == OpCodes.Mul || op == OpCodes.Add) calls.Add(op.Name!);
            if (op == OpCodes.Switch) labels += BitConverter.ToInt32(il, i);
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineMethod or OperandType.InlineField
                  or OperandType.InlineType or OperandType.InlineString or OperandType.InlineTok => 4,
                _ => throw new InvalidDataException(op.Name)
            };
        }
        if (i != il.Length) throw new InvalidDataException(method.Name);
        Console.WriteLine($"  {method.Name} bytes={il.Length} ops={count} cond={branches} switchLabels={labels} " +
                          $"methodTokens+arithmetic=[{string.Join(", ", calls)}]");
    }
}
