// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal enum AttemptAction { Start, Finish, Fail }
internal sealed record AttemptCommand(string Key, string Id, AttemptAction Command, long ExpectedVersion,
    long ExpectedAttempt, string? Output = null);
internal sealed record AttemptState(int State, long Version, long Attempt);
internal sealed record AttemptDecision(bool Accepted, AttemptState Next, bool Publish);
internal sealed record Receipt(string Schema, string Plan, long Sequence, AttemptCommand Input, AttemptDecision Decision)
{
    [JsonIgnore] public string? Publication => Decision.Publish ? Input.Output : null;
}
internal sealed record StoreView(AttemptState Current, long Receipts, string? Publication);
internal sealed class ReusedRequestException() : InvalidOperationException("Request id reused with different input.");

internal sealed class FencedPolicy
{
    private readonly ScalarPlan plan;
    public string Pin { get; }

    public FencedPolicy()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fenced.gv"));
        var result = DataCompiler.BindGive(SyntaxTree.ParseText(source)).Plan();
        if (!result.Diagnostics.IsEmpty || result.Scalar is not { } scalar)
            throw new InvalidDataException(string.Join("\n", result.Diagnostics));
        byte[] bytes = Encoding.UTF8.GetBytes(scalar.Write());
        plan = ScalarPlan.Read(bytes);
        Pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public AttemptDecision Decide(AttemptState state, AttemptCommand request, bool allChecks = false)
    {
        var input = new PublishedRecord("Request", new Dictionary<string, object>
        {
            ["state"] = state.State, ["version"] = state.Version, ["attempt"] = state.Attempt,
            ["command"] = (int)request.Command, ["expectedVersion"] = request.ExpectedVersion,
            ["expectedAttempt"] = request.ExpectedAttempt
        });
        var output = (PublishedRecord)(allChecks ? ScalarRunner.RunChecked(plan, input) : ScalarRunner.Run(plan, input));
        var fields = output.Fields;
        return new((bool)fields["accepted"],
            new((int)fields["state"], (long)fields["version"], (long)fields["attempt"]), (bool)fields["publish"]);
    }
}

/// <summary>One immutable receipt per request. A complete file made visible
/// at the next consecutive name publishes the decision and output together.
/// Independent instances contend on that name, even with separate queues.</summary>
internal sealed class FencedStore(string directory, FencedPolicy policy,
    Func<Receipt, CancellationToken, Task>? beforeCommit = null, Action<Receipt>? afterCommit = null)
{
    private const string Schema = "give.attempt-receipt.v1";
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<AttemptAction>(allowIntegerValues: false) }
    };
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string root = Path.GetFullPath(directory);
    private readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.Ordinal);
    private int conflicts;
    internal int Conflicts => Volatile.Read(ref conflicts);
    internal int Waiting(string key) => slots[key].Scope.Waiting;

    private sealed class Slot(string path)
    {
        internal readonly ResourceScope Scope = new();
        internal readonly Dictionary<string, Receipt> History = new(StringComparer.Ordinal);
        internal AttemptState State = new(0, 0, 0);
        internal string? Output;
        internal string PathFor(long sequence) => Path.Combine(path, FormattableString.Invariant($"{sequence:D16}.json"));
        internal long Next => History.Count + 1L;
        // A cached prefix cannot establish that the next name is free.
        // A peer may have committed several receipts since we last looked.
        internal long VerifyPrefix(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            long count = 0, end = History.Count;
            foreach (var file in Directory.EnumerateFiles(path, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Length != 16 || !long.TryParse(name, NumberStyles.None,
                        CultureInfo.InvariantCulture, out long n) || n <= 0)
                    throw new InvalidDataException("Unexpected receipt filename.");
                count++;
                end = Math.Max(n, end);
            }
            // Enumeration can overlap a valid append. Confirm any apparent
            // gap by name before rejecting an otherwise complete history.
            if (count < end)
            {
                for (long n = 1; n <= end; n++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!File.Exists(PathFor(n))) throw new InvalidDataException("Missing intermediate receipt.");
                }
            }
            return end;
        }

        internal void Accept(Receipt receipt)
        {
            if (!History.TryAdd(receipt.Input.Id, receipt)) throw new InvalidDataException("Duplicate receipt.");
            State = receipt.Decision.Next;
            if (receipt.Publication is { } output) Output = output;
        }
    }

    private static void CheckText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 128 || Utf8.GetByteCount(text) > 512)
            throw new InvalidDataException("Expected a key and request id of 1..128 UTF-16 units.");
    }

    private static void Check(AttemptCommand command)
    {
        CheckText(command.Key);
        CheckText(command.Id);
        if ((command.Command == AttemptAction.Finish) != (command.Output != null) ||
            command.Output != null && Utf8.GetByteCount(command.Output) > 4096)
            throw new InvalidDataException("Finish alone supplies a publication up to 4 KiB.");
    }

    private Slot Open(string key)
    {
        CheckText(key);
        return slots.GetOrAdd(key, name =>
        {
            string path = Path.Combine(root, Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(name))));
            Directory.CreateDirectory(path);
            return new(path);
        });
    }

    // Every cold start replays the consecutive prefix under the exact policy
    // pin. Stage files have a different suffix and carry no authority.
    private void Refresh(string key, Slot slot, CancellationToken token)
    {
        long observedEnd = slot.VerifyPrefix(token);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Receipt receipt;
            try
            {
                using var input = File.Open(slot.PathFor(slot.Next), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length > 65536) throw new InvalidDataException("Oversize receipt.");
                receipt = JsonSerializer.Deserialize<Receipt>(input, Json) ?? throw new InvalidDataException("Empty receipt.");
            }
            catch (FileNotFoundException)
            {
                if (slot.Next <= observedEnd) throw new InvalidDataException("Missing intermediate receipt.");
                return;
            }
            catch (JsonException e) { throw new InvalidDataException("Malformed receipt.", e); }
            Check(receipt.Input);
            if (receipt.Schema != Schema || receipt.Plan != policy.Pin || receipt.Sequence != slot.Next ||
                receipt.Input.Key != key || policy.Decide(slot.State, receipt.Input, allChecks: true) != receipt.Decision)
                throw new InvalidDataException("Receipt does not match the verified transition.");
            slot.Accept(receipt);
        }
    }

    public Task<StoreView> View(string key, CancellationToken token = default)
    {
        var slot = Open(key);
        return slot.Scope.RunAsync(["row"], cancel =>
        {
            Refresh(key, slot, cancel);
            return Task.FromResult(new StoreView(slot.State, slot.History.Count, slot.Output));
        }, token);
    }

    // Keep the platform operation in the host. The temporary file is
    // closed and flushed before linking. Unsupported volumes fail closed.
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LinkWindows(string destination, string existing, IntPtr reserved);

    // Readers reconstruct receipts from disk, while the writer caches its
    // decision. Check the exact bytes to keep both views consistent.
    private static void VerifyStage(string pending, ReadOnlySpan<byte> expected)
    {
        using var input = File.OpenRead(pending);
        Span<byte> block = stackalloc byte[4096];
        int n;
        while ((n = input.Read(block)) != 0)
        {
            if (!expected.StartsWith(block[..n])) throw new InvalidDataException("Changed staged receipt.");
            expected = expected[n..];
        }
        if (!expected.IsEmpty) throw new InvalidDataException("Truncated staged receipt.");
    }

    private static bool Install(string pending, string target)
    {
        bool won = OperatingSystem.IsWindows() ? LinkWindows(target, pending, IntPtr.Zero) :
            OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() ? Link(pending, target) == 0 :
            throw new PlatformNotSupportedException("Receipt publication needs atomic hard links.");
        if (won) return true;
        int code = Marshal.GetLastPInvokeError();
        if (File.Exists(target)) return false;
        throw new IOException($"Receipt link failed with OS error {code}. This volume must support hard links.");
    }

    public Task<Receipt> Apply(AttemptCommand request, CancellationToken token = default)
    {
        Check(request);
        var slot = Open(request.Key);
        return slot.Scope.RunAsync(["row"], async cancel =>
        {
            while (true)
            {
                Refresh(request.Key, slot, cancel);
                if (slot.History.TryGetValue(request.Id, out var saved))
                    return saved.Input == request ? saved : throw new ReusedRequestException();

                var result = new Receipt(Schema, policy.Pin, slot.Next, request, policy.Decide(slot.State, request));
                string target = slot.PathFor(result.Sequence);
                string pending = target + "." + Guid.NewGuid().ToString("N") + ".pending";
                try
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(result, Json);
                    using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        output.Write(bytes);
                        output.Flush(flushToDisk: true);
                    }
                    if (beforeCommit != null) await beforeCommit(result, cancel);
                    // The history can advance while this receipt is staged.
                    // Never fill an observed hole with a different command.
                    slot.VerifyPrefix(cancel);
                    VerifyStage(pending, bytes);
                    cancel.ThrowIfCancellationRequested();
                    // One link operation claims an absent destination. A move
                    // with an existence check may replace a racing winner.
                    if (!Install(pending, target))
                    {
                        Interlocked.Increment(ref conflicts);
                        continue; // A competing writer won. Re-read the receipt before deciding again.
                    }
                }
                finally { File.Delete(pending); }
                // Commit precedes acknowledgement. Cancellation from here on
                // must not roll back, or make a matching retry do the work twice.
                slot.Accept(result);
                afterCommit?.Invoke(result);
                return result;
            }
        }, token);
    }
}
