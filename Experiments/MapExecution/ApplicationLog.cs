// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Net.Sockets;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Per-run settlement log. Never observes arguments or slot values.</summary>
public sealed class ApplicationLog
{
    private readonly Dictionary<Plan,string> methods = new(ReferenceEqualityComparer.Instance);
    public sealed record Event(string Method, int Slot, string Operation, string Phase);
    public sealed record Activation(int Id, string Method, int? Parent, int? Slot, int? Iteration);
    private sealed class Identity(int id, string method)
    {
        public int Id = id;
        public string Method = method;
    }
    private readonly int capacity;
    private readonly List<Event> events = [];
    private readonly List<Activation> activations = [];
    private readonly List<int> eventActivations = [];
    private ConditionalWeakTable<object, Identity>? active;
    public IReadOnlyList<Event> Events => events.AsReadOnly();
    public IReadOnlyList<Activation> Activations => activations.AsReadOnly();
    public IReadOnlyList<int> EventActivations => eventActivations.AsReadOnly();
    public bool Truncated { get; private set; }
    public bool ActivationTruncated { get; private set; }
    internal bool TracksInvocations => active != null;

    public ApplicationLog() : this(false) { }
    public ApplicationLog(bool trackInvocations, int capacity = 4096)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        if (trackInvocations) active = new();
    }

    private int started;
    internal void Finish()
    {
        methods.Clear();
        active = null; // Do not retain caller frames, slots or their input values.
    }

    internal void Start(EntrySummary entry, IReadOnlyDictionary<string,Plan> callees)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("Expected a fresh application recording.");
        methods.Add(entry.Plan, entry.Name);
        foreach (var (name,plan) in callees)
            if (!methods.TryAdd(plan,name)) methods[plan] = "";
    }

    internal void Admit(object frame, object? parent, string method, int? slot, int? iteration)
    {
        if (active == null || Truncated) return;
        if (activations.Count == capacity)
        {
            ActivationTruncated = Truncated = true;
            return;
        }
        if (events.Count == capacity || string.IsNullOrWhiteSpace(method) ||
            parent != null && !active.TryGetValue(parent, out _))
        {
            Truncated = true;
            return;
        }
        int? parentId = parent == null ? null : active.GetValue(parent, _ => throw new InvalidOperationException()).Id;
        int id = activations.Count + 1;
        active.Remove(frame); // A reused loop or fold frame is a new logical admission.
        active.Add(frame, new(id, method));
        activations.Add(new(id, method, parentId, slot, iteration));
    }

    internal void Add(object frame, Plan plan, int slot, string phase)
    {
        if (Truncated) return;
        if (events.Count >= capacity) { Truncated = true; return; }
        if (active != null)
        {
            if (!active.TryGetValue(frame, out var identity)) { Truncated = true; return; }
            eventActivations.Add(identity.Id);
            events.Add(new(identity.Method, slot, plan.Steps[slot - 1].Activity.Name, phase));
        }
        else events.Add(new(methods[plan], slot, plan.Steps[slot - 1].Activity.Name, phase));
    }
}

public sealed partial class EntryRunner
{
    public object RunObserved(object[] args, ApplicationLog recording, CancellationToken token = default) =>
        RunObserved(args, recording, null, token);

    public object RunObserved(object[] args, ApplicationLog recording, IterationOptions? iterations,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(recording);
        recording.Start(entry,callees);
        try { return RunCore(args, token, iterations, recording); }
        finally { recording.Finish(); }
    }
}

// The editor supplies an anonymous, already connected Unix socket. No paths,
// listeners or network connections. Telemetry failure must never retry a run.
public static class ApplicationChannel
{
    public static string Digest(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static void Send<T>(T message)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            using var socket = new Socket(new SafeSocketHandle(3, ownsHandle:false));
            if (socket.AddressFamily != AddressFamily.Unix || socket.SocketType != SocketType.Stream ||
                !socket.Connected) return;
            socket.SendTimeout = 1000;
            var data = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
            if (data.Length > 6 << 20) return;
            int offset = 0;
            while (offset < data.Length)
            {
                int sent = socket.Send(data.AsSpan(offset));
                if (sent <= 0) return;
                offset += sent;
            }
            socket.Send("\n"u8);
        }
        catch (Exception e) when (e is SocketException or IOException or ArgumentException or InvalidOperationException or NotSupportedException or JsonException) { }
    }
}
