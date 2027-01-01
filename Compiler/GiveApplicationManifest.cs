// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>The CLI and editor parse the same manifest. Each caller owns
/// path resolution and decides which sources or artifacts it can supply.</summary>
public sealed record GiveApplicationManifest(string Schema, ImmutableArray<GiveApplicationManifest.Part> Parts,
    ImmutableArray<ScalarEntry> Entries)
{
    public sealed record Part(string Name, string? Source = null, string? Library = null,
        string? Plan = null, string? Sha256 = null, string? Module = null, string? ModuleSha256 = null);

    public const int MaxBytes = 1 << 20;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static GiveApplicationManifest Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes || JsonSerializer.Deserialize<GiveApplicationManifest>(bytes, Json) is not
            { Schema: "give.application.v1" } app || app.Parts.IsDefaultOrEmpty ||
            app.Parts.Length > ScalarComposition.MaxParts || app.Parts.Any(p => p == null))
            throw new InvalidDataException("Expected a Give application manifest.");
        return app;
    }

    public static string Resolve(string folder, string relative) =>
        !string.IsNullOrWhiteSpace(relative) && !Path.IsPathRooted(relative)
            ? Path.GetFullPath(relative, folder)
            : throw new InvalidDataException("Expected a relative project or plan path.");
}
