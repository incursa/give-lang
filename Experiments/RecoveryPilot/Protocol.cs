// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.RecoveryPilot;

internal sealed record Request(Guid Session, string Operation, Item? Item = null, Guid Key = default, string? Source = null,
    string? Pause = null);
internal sealed record Reply(string Status, Item? Item = null, int Sent = 0, int Reconciled = 0, int Confirmed = 0);

internal static class Protocol
{
    public static string Home(Guid session) =>
        Path.Combine(AppContext.BaseDirectory, "spool", session.ToString("N"));

    public static async Task<Reply> Execute(Request request)
    {
        void Checkpoint(string name)
        {
            if (request.Pause != name) return;
            Console.WriteLine("paused " + name);
            if (Console.ReadLine() != "go") throw new IOException("Checkpoint channel closed.");
        }

        string home = Home(request.Session);
        if (request.Operation is "lookup" or "receive")
        {
            // This is a separate process. Its only durable state is receiver/.
            var receiver = new Store(home, "receiver");
            var item = request.Item!;
            if (request.Operation == "receive")
                return receiver.Publish(item with { Receipt = Guid.NewGuid() }, Checkpoint);
            var stored = receiver.Read(item.Key);
            if (stored == null) return new("Missing");
            return stored.Matches(item) ? new("Found", stored) : new("Conflict");
        }

        var outbox = new Store(home, "outbox");
        if (request.Operation == "submit")
        {
            byte[] bytes = Dispatch.Plan.Pack(request.Source!);
            return outbox.Publish(new(request.Key, bytes), Checkpoint);
        }
        if (request.Operation != "recover") throw new InvalidDataException("Unknown operation.");

        // Recovery gets no original key, input or expected receipt from the caller.
        var acks = new Store(home, "acks");
        int sent = 0, reconciled = 0, confirmed = 0;
        bool conflict = false;
        foreach (var pending in outbox.Records())
        {
            if (acks.Read(pending.Key) is { } ack)
            {
                if (pending.Matches(ack)) confirmed++;
                else conflict = true;
                continue;
            }

            var reply = await Child.Call(new(request.Session, "lookup", pending));
            if (reply.Status == "Missing")
            {
                sent++;
                reply = await Child.Call(new(request.Session, "receive", pending, Pause: request.Pause));
                if (reply.Status == "Killed") return new("Uncertain", Sent: sent);
            }
            else if (reply.Status == "Found") reconciled++;

            if (reply.Status == "Conflict")
            {
                conflict = true;
                continue;
            }
            if (reply.Status is not ("Found" or "Committed" or "Replay") ||
                reply.Item is not { Receipt: not null } receipt || !receipt.Matches(pending))
                throw new InvalidDataException("Receiver did not confirm the intended payload.");

            Checkpoint("sender.received");
            if (acks.Publish(receipt, Checkpoint).Status == "Conflict") conflict = true;
        }
        return new(conflict ? "Conflict" : "Complete", Sent: sent, Reconciled: reconciled, Confirmed: confirmed);
    }
}
