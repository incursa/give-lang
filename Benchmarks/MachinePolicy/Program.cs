using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Computation;

namespace MachinePolicy;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static NamedPlan Read(string path, string name)
    {
        using var input = JsonDocument.Parse(File.ReadAllBytes(path),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var value = input.RootElement;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a plan document or inspection object.");
        if (value.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.String &&
            schema.GetString() == "monad.inspect.v1")
        {
            if (!value.TryGetProperty("document", out var document))
                throw new InvalidDataException("Missing inspection document.");
            value = document;
        }
        var plans = PlanDocument.Read(Encoding.UTF8.GetBytes(value.GetRawText()));
        return plans.SingleOrDefault(p => p.Name == name) ?? throw new InvalidDataException("Export not found.");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args is not (["fingerprint", _, _] or ["advise", _, _, _, _, _]))
                throw new InvalidDataException("Usage: fingerprint PLAN EXPORT | advise PLAN EXPORT PROFILE WORKERS CPU_PRICE");
            var export = Read(args[1], args[2]);
            string canonical = PlanDocument.Write([export]).ReplaceLineEndings("\n");
            string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            if (args[0] == "fingerprint")
            {
                Console.WriteLine(hash);
                return 0;
            }
            var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(args[3]), Json)
                ?? throw new InvalidDataException("Expected a profile.");
            if (!int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ||
                !decimal.TryParse(args[5], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal price))
                throw new InvalidDataException("Expected an integer worker limit and a nonnegative decimal CPU price.");
            Console.WriteLine(JsonSerializer.Serialize(Advisor.Recommend(export, hash, profile, limit, price), Json));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
