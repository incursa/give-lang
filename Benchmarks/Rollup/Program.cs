using System.Globalization;
using System.Runtime.CompilerServices;
using Orders;

if (args is ["--runtime"])
{
    Console.WriteLine($"{Environment.Version} {Environment.ProcessorCount} {RuntimeFeature.IsDynamicCodeSupported}");
    return 0;
}
if (args is ["--check"])
{
    for (int status = 0; status <= 1; status++)
        for (int quantity = 1; quantity <= 8; quantity++)
            for (int cents = 1; cents <= 1000; cents++)
                if (Rules.Revenue(status, quantity, cents) != (status == 1 ? quantity * cents : 0))
                    return 3;
    int max = 0;
    for (int i = 0; i < 4; i++) max = Rules.Merge(max, 16384 * 8000);
    return max == 524288000 ? 0 : 3;
}
if (args.Length != 4) return 2;

static int Field(string raw, int minimum, int maximum)
{
    if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
        || value < minimum || value > maximum)
        throw new InvalidDataException("Invalid order field");
    return value;
}

var totals = new int[16];
var counts = new int[16];
try
{
    foreach (string path in args) Accumulate(path);
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
for (int key = 0; key < totals.Length; key++)
    if (counts[key] != 0)
        Console.WriteLine(FormattableString.Invariant($"{key},{counts[key]},{totals[key]}"));
return 0;

void Accumulate(string path)
{
    using var reader = File.OpenText(path);
    if (reader.ReadLine() != "bucket,status,quantity,cents")
        throw new InvalidDataException("Invalid header");
    var revenue = new int[16];
    var accepted = new int[16];
    int rows = 0;
    while (reader.ReadLine() is string line)
    {
        string[] fields = line.Split(',');
        if (++rows > 16384 || fields.Length != 4)
            throw new InvalidDataException("Invalid order partition");
        int key = Field(fields[0], 0, 15);
        int value = Rules.Revenue(Field(fields[1], 0, 1), Field(fields[2], 1, 8), Field(fields[3], 1, 1000));
        if (value == 0) continue;
        accepted[key]++;
        revenue[key] = checked(revenue[key] + value);
    }
    for (int key = 0; key < totals.Length; key++)
    {
        counts[key] = Rules.Merge(counts[key], accepted[key]);
        totals[key] = Rules.Merge(totals[key], revenue[key]);
    }
}
