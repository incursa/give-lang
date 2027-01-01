// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

string source = File.ReadAllText("examples/give/Uuid.gv");
var wire = GiveModule.Create("Uuid", SyntaxTree.ParseText(source)).Write();
var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
ScalarPlan Bind(string src)
{
    var tree = SyntaxTree.ParseText(src);
    var result = module.Link(tree).Plan();
    if (result.Scalar is not { } plan || !result.Diagnostics.IsEmpty)
        throw new Exception(src + "\n" + string.Join("\n", result.Diagnostics.Select(d => module.Format(tree, d))));
    return ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
}

int checks = 0;
void Check(ScalarPlan plan, object input, object expected)
{
    foreach (bool allChecks in new[] { true, false })
    {
        try
        {
            object result = allChecks ? ScalarRunner.RunChecked(plan, input) : ScalarRunner.Run(plan, input);
            if (expected is byte[] bytes ? !bytes.SequenceEqual((byte[])result) : !expected.Equals(result))
                throw new Exception($"Expected {expected}, got {result}");
        }
        catch (ContractException) when (expected is Type t && t == typeof(ContractException)) { }
        checks++;
    }
}

var v4 = Bind("bytes main(bytes x){return V4Bytes(CreateV4(x));}");
var v7 = Bind("bytes main(bytes x){return V7Bytes(CreateV7(1645557742000,x));}");
var date = Bind("long main(bytes x){return UnixMillis(Identifier(x));}");
var version = Bind("int main(bytes x){return UuidVersion(Identifier(x));}");
var parseTime = Bind("long main(text x){return UnixMillis(ParseUuid(x));}");
var text4 = Bind("text main(bytes x){return FormatUuid(CreateV4(x));}");
var text7 = Bind("text main(bytes x){return FormatUuid(CreateV7(1645557742000,x));}");
var fromTime = Bind("bytes main(long n){return CreateV7(n,Utf8(FormatInt(1234567890))).canonical;}");
var byShape = Bind("record Other { int ignored; bytes canonical; } long main(bytes x){return UnixMillis(Other(1/0,x));}");

// RFC 9562 A.3 and A.6. The high version and variant bits in the seed are discarded.
var seed4 = Convert.FromHexString("919108F752D133205BACF847DB4148A8");
var seed7 = Convert.FromHexString("0CC318C4DC0C0C07398F");
const string expected4 = "919108f7-52d1-4320-9bac-f847db4148a8";
const string expected7 = "017f22e2-79b0-7cc3-98c4-dc0c0c07398f";
Check(text4, seed4, expected4);
Check(text7, seed7, expected7);
Check(parseTime, expected7.ToUpperInvariant(), 1645557742000L);
Check(parseTime, expected4, typeof(ContractException));

byte[] Stamp(long ms, byte[] tail)
{
    var bytes = new byte[16];
    BinaryPrimitives.WriteInt64BigEndian(bytes, ms << 16);
    tail.CopyTo(bytes, 6);
    bytes[6] = (byte)((bytes[6] & 15) | 112);
    bytes[8] = (byte)((bytes[8] & 63) | 128);
    return bytes;
}

const long max = (1L << 48) - 1;
foreach (long ms in new long[] { 0, 1, 255, 256, 65535, 65536, 1L << 32, 1L << 47, max - 1, max })
{
    byte[] bytes = Stamp(ms, "1234567890"u8.ToArray());
    Check(fromTime, ms, bytes);
    Check(date, bytes, ms);
    Check(byShape, bytes, ms);
}
foreach (long ms in new[] { long.MinValue, -1, max + 1, long.MaxValue })
    Check(fromTime, ms, typeof(ContractException));
foreach (int length in Enumerable.Range(0, 34))
{
    if (length != 16) Check(v4, new byte[length], typeof(ContractException));
    if (length != 10) Check(v7, new byte[length], typeof(ContractException));
    if (length != 16) Check(date, new byte[length], typeof(ContractException));
}
var random = new Random(31);
for (int i = 0; i < 1024; i++)
{
    random.NextBytes(seed4);
    random.NextBytes(seed7);
    byte[] four = seed4.ToArray();
    four[6] = (byte)((four[6] & 15) | 64);
    four[8] = (byte)((four[8] & 63) | 128);
    Check(v4, seed4, four);
    Check(v7, seed7, Stamp(1645557742000L, seed7));
    long ms = random.NextInt64(max + 1);
    var seven = Stamp(ms, seed7);
    Check(date, seven, ms);
    Check(version, seven, 7);
    Check(version, four, 4);
}
for (int v = 0; v < 16; v++)
for (int variant = 0; variant < 4; variant++)
{
    byte[] data = Stamp(100, seed7);
    data[6] = (byte)(v << 4);
    data[8] = (byte)(variant << 6);
    Check(date, data, v == 7 && variant == 2 ? 100L : typeof(ContractException));
}
Console.WriteLine($"PASS {checks} UUID checks, RFC vectors, lengths, all version/variant combinations, timestamps, structural views");
