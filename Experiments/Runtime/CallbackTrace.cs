namespace Monad.Runtime;

/// <summary>A value-free transition at a generated asynchronous export's CLR boundary.</summary>
public sealed record CallbackEvent(int Sequence, string Export, int Slot, string Import, string Phase);

/// <summary>Opt-in recording scoped to the current execution context. Begin a new scope
/// for each invocation to correlate its slots with the export in api.json.</summary>
public sealed class CallbackTrace : IDisposable
{
    private static readonly AsyncLocal<CallbackTrace?> Ambient = new();
    private readonly CallbackTrace? previous;
    private readonly List<CallbackEvent> events = [];

    private CallbackTrace()
    {
        previous = Ambient.Value;
        Ambient.Value = this;
    }

    public static CallbackTrace Begin() => new();

    public CallbackEvent[] Snapshot()
    {
        lock (events) return [.. events];
    }

    internal static CallbackTrace? Current => Ambient.Value;

    internal void Record(string export, int id, string import, string phase)
    {
        lock (events) events.Add(new(events.Count + 1, export, id, import, phase));
    }

    public void Dispose()
    {
        if (Ambient.Value == this) Ambient.Value = previous;
    }
}
