namespace Monad.Runtime;

/// <summary>Generated code keeps the checked callback path when observation is active.</summary>
public static class ProviderObservation
{
    public static bool IsEnabled => CallbackTrace.Current != null;
}
