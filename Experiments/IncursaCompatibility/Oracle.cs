// Independent .NET BCL calculation for the default-separator VirtualPath API.
// The pinned corpus was also emitted with the original Incursa.Types source.
static class Oracle
{
    static string[] Parts(string input) =>
        input.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static string Normalize(string input) => string.Join('/', Parts(input));

    public static string Combine(string first, string second) =>
        string.Join('/', Parts(first).Concat(Parts(second)));

    public static object Describe(string input, string extension, char separator)
    {
        var segments = Parts(input);
        var path = string.Join('/', segments);
        return new
        {
            accepted = !string.IsNullOrWhiteSpace(input),
            path,
            count = segments.Length.ToString(),
            rendered = string.Join(separator, segments),
            leaf = Path.GetFileName(path),
            stem = Path.GetFileNameWithoutExtension(path),
            extension = Path.GetExtension(path),
            hasExtension = Path.HasExtension(path),
            changed = Path.ChangeExtension(path, extension),
            removed = Path.ChangeExtension(path, null)
        };
    }

    public static object Join(string first, string second)
    {
        var a = Parts(first);
        var b = Parts(second);
        return new
        {
            combined = Combine(first, second),
            equal = a.SequenceEqual(b),
            order = Math.Sign(string.CompareOrdinal(string.Join('¦', a), string.Join('¦', b))).ToString()
        };
    }
}
