using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;

var folder = Path.GetFullPath(args[0]);
var file = Path.Combine(folder, "Monad.Runtime.dll");
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));

var assembly = Assembly.LoadFrom(file);
var codes = typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
    .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => unchecked((ushort)c.Value));
const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                           BindingFlags.Static | BindingFlags.DeclaredOnly;
var owner = assembly.GetType("Monad.Runtime.AsyncIndependent", true)!;
foreach (var name in new[] { "Operands", "Join" })
{
    var entry = owner.GetMethod(name, flags)!;
    var type = entry.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()!.StateMachineType;
    Console.WriteLine(entry);
    var method = type.GetMethod("MoveNext", flags)!;
    var body = method.GetMethodBody()!;
    byte[] il = body.GetILAsByteArray()!;
    int i = 0;
    while (i < il.Length)
    {
        int pos = i;
        var key = il[i++] is 0xfe ? (ushort)(0xfe00 | il[i++]) : il[i-1];
        var op = codes[key];
        if (op.OperandType == OperandType.InlineMethod)
        {
            var target = method.Module.ResolveMethod(BitConverter.ToInt32(il, i))!;
            if (target.Name == "Join" || target.Name == "WhenAll")
                Console.WriteLine($"IL_{pos:X4} {op.Name} {target}");
        }
        if (op == OpCodes.Newarr)
        {
            var item = method.Module.ResolveType(BitConverter.ToInt32(il, i));
            bool inCatch = body.ExceptionHandlingClauses.Any(c => c.Flags == ExceptionHandlingClauseOptions.Clause &&
                pos >= c.HandlerOffset && pos < c.HandlerOffset + c.HandlerLength);
            Console.WriteLine($"IL_{pos:X4} newarr {item} catch={inCatch}");
        }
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
}
