// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// Pass the view explicitly. Capturing a ref struct in a closure must not compile.
static void Reject<T>(BorrowedBytes view, Action<BorrowedBytes> use) where T : Exception
{
    try { use(view); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static void Expired(BorrowedBytes view)
{
    Reject<ObjectDisposedException>(view, b => _ = b.Length);
    Reject<ObjectDisposedException>(view, b => _ = b[0]);
    Reject<ObjectDisposedException>(view, b => b.Slice(0, 0));
    Reject<ObjectDisposedException>(view, b => b.Retain());
}

Expired(default);
byte[] storage = [99, 4, 5, 6, 7, 88];
var retained = BorrowedBytes.With(storage.AsSpan(1, 4), root =>
{
    var copy = root;
    var child = root.Slice(1, 3);
    var selected = child.Slice(0, 2);
    var empty = child.Slice(3, 0);
    Check(empty.Length == 0 && empty.Retain().Length == 0, "Empty end slice");
    Check(selected.Length == 2 && selected[0] == 5 && selected[1] == 6, "Nested slice");
    var snapshot = selected.Retain();

    foreach (int bad in new[] { int.MinValue, -1, 3, int.MaxValue })
    {
        Reject<ArgumentOutOfRangeException>(selected, b => b.Slice(bad, 0));
        Reject<ArgumentOutOfRangeException>(selected, b => b.Slice(0, bad));
        Reject<IndexOutOfRangeException>(selected, b => _ = b[bad]);
    }
    Reject<IndexOutOfRangeException>(selected, b => _ = b[b.Length]);
    Reject<ArgumentOutOfRangeException>(selected, b => b.Slice(1, int.MaxValue));
    Reject<ArgumentOutOfRangeException>(selected, b => b.Slice(1, 2));

    // Independent borrows over identical storage have separate lifetimes.
    BorrowedBytes.With(storage, other => { other.EndBorrow(); return 0; });
    Check(selected[0] == 5, "Nested call closed outer borrow");
    empty.EndBorrow();
    child.EndBorrow();
    Expired(root);
    Expired(copy);
    Expired(selected);
    Expired(empty);
    return snapshot;
});

Array.Fill(storage, (byte)42);
byte[] output = new byte[retained.Length];
retained.CopyTo(output);
Check(output is [5, 6], "Retained range changed on provider reuse");
output[0] = 0;
Check(retained[0] == 5, "Destination aliases snapshot");
retained.With(b => { b.EndBorrow(); return 0; });
Check(retained.With(b => b[1]) == 6, "Reborrow failed");
Check(BorrowedBytes.With([], b => b.Retain()).Length == 0, "Live empty borrow");

var failure = new IOException("callback");
OwnedBytes? saved = null;
try
{
    BorrowedBytes.With<int>("abc"u8, b =>
    {
        saved = b.Slice(1, 1).Retain();
        throw failure;
    });
    throw new Exception("Swallowed callback failure");
}
catch (IOException error) when (error == failure) { }
Check(saved is { Length: 1 } && saved[0] == 'b', "Retained value lost on failure");

// Both interpreter and generated segment code use this driver. Recycle one
// caller-owned buffer across two packets and demand no third packet.
const string packets = "Give.Segments.Packets.v1";
var source = new SegmentSource(packets, (width, accept, token) =>
{
    byte[] buffer = [99, 1, 2];
    Check(accept(buffer, 0), "Stopped early");
    buffer[1] = 4;
    buffer[2] = 8;
    Check(!accept(buffer, 1), "Read past Take");
    Array.Clear(buffer);
});
var rules = new SegmentRules(packets, 3, 1, 2, false, 2, null, [], 0);
Check(rules.Run(source, default) is [[0, 3], [1, 12]], "Wrong packet reductions");
var shortPacket = new SegmentSource(packets, (_, accept, _) => accept([1, 2], 0));
try
{
    rules.Run(shortPacket, default);
    throw new Exception("Accepted partial slice");
}
catch (InvalidDataException e) when (e.Message.Contains("segment 0")) { }

var end = new SegmentRules(packets, 3, 2, 0, true, -1, null, [], 0);
Check(end.Run(shortPacket, default) is [[0, 0]], "Empty packet suffix");

Console.WriteLine("PASS nested bounds, shared invalidation, independent scopes, retention, " +
    "fault propagation and segment reuse");
