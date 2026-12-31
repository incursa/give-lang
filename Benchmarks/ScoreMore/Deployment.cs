using System.Runtime.CompilerServices;

internal static class Deployment
{
    public static void Check(string engine)
    {
        if (engine is not ("jit" or "aot") || (engine == "jit") != RuntimeFeature.IsDynamicCodeSupported ||
            Environment.Version.ToString() != "10.0.16" || Environment.ProcessorCount != 1)
            throw new InvalidDataException("Unexpected deployment.");
    }
}
