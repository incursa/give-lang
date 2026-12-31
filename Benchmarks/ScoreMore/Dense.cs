using System.Buffers.Binary;
using Bench;

if (args is not [var engine, var path]) return 2;
Deployment.Check(engine);
byte[] data = File.ReadAllBytes(path);
if (data.Length == 0 || data.Length % 8 != 0) return 2;
uint hash = 2166136261;
for (int i = 0; i < data.Length; i += 8)
{
    int left = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
    int right = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i + 4));
    hash = unchecked((hash ^ (uint)Rules.Dense(left, right)) * 16777619);
}
Console.WriteLine($"{{\"rows\":{data.Length/8},\"digest\":{hash}}}");
return 0;
