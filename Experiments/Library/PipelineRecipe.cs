// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Computation;

namespace Monad.Library;

// Source-side names disappear at binding. Only closed graphs and provider contracts
// cross the pipeline document boundary.
internal sealed record PipelineRecipe(string Schema, JsonElement Range, string Decode, string? Filter,
    string Map, string Reduction, int Bins)
{
    public static PipelinePlan Bind(string path, Func<string, Plan> lookup)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 16384) throw new InvalidDataException("Recipe exceeds 16 KiB.");
        var recipe = JsonSerializer.Deserialize<PipelineRecipe>(file, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        });
        if (recipe is not { Schema: "monad.recipe.v1" }) throw new InvalidDataException("Expected monad.recipe.v1.");
        return new PipelinePlan(RangePlan.Read(Encoding.UTF8.GetBytes(recipe.Range.GetRawText())), recipe.Decode,
            recipe.Filter == null ? null : MapPlan.Create(lookup(recipe.Filter)), MapPlan.Create(lookup(recipe.Map)),
            recipe.Reduction, recipe.Bins);
    }
}
