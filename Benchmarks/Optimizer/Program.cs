using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Computation;
using Monad.Optimization;

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    AllowDuplicateProperties = false
};
try
{
    if (args is ["test"])
    {
        Checks.Run();
        Console.WriteLine("{\"ok\":true}");
        return 0;
    }
    if (args is ["measure"])
    {
        Console.WriteLine(JsonSerializer.Serialize(Probe.Measure(), json));
        return 0;
    }
    if (args is ["kernel", var mode, var size, var count] && int.TryParse(size, out int rounds) &&
        int.TryParse(count, out int reps))
    {
        Console.WriteLine(JsonSerializer.Serialize(Probe.Kernel(mode, rounds, reps), json));
        return 0;
    }
    if (args is ["analyze", _, ..] && args.Length <= 3)
    {
        var plans = PlanDocument.Read(File.ReadAllBytes(args[1]));
        var profile = args.Length == 2 ? new CostProfile() :
            JsonSerializer.Deserialize<CostProfile>(File.ReadAllBytes(args[2]), json)
                ?? throw new InvalidDataException("Expected a cost profile object.");
        if (plans.Length > 1 && profile.SlotNs.Count > 0)
            throw new InvalidDataException("Slot costs require a single export.");
        var exports = plans.Select(p => new { p.Name, report = Optimizer.Analyze(p.Plan, profile) });
        Console.WriteLine(JsonSerializer.Serialize(new { schema = "monad.optimization.v1", profile, exports }, json));
        return 0;
    }
    Console.Error.WriteLine("Usage: Optimizer test | analyze PLAN.json [PROFILE.json] | measure | kernel inline|fork|interleaved ROUNDS REPS");
    return 2;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
