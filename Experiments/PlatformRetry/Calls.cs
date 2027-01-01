// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

sealed class Calls
{
    public const string Submit = "Reports.Submit", Resend = "Recovery.Resend";
    private const string Sequence = "host.Delivery.Sequence", Finish = "host.Delivery.TryFinish";
    private readonly ImmutableDictionary<string, LinkedEntry> routes;
    private readonly bool strict;
    public readonly EffectDomain Domain = new();
    public readonly Journal Store;

    public Calls(EntryPackage package, ScalarPlan policy, bool strict)
    {
        this.strict = strict;
        Store = new(policy, strict);
        routes = package.Link([Submit, Resend], [
            new(new(Sequence, ["text"], "long", Effect.Ordered, "journal"), "reports"),
            new(new(Finish, ["text", "text", "long", "long", "text", "long"], "long",
                Effect.Ordered, "journal"), "reports")
        ]);
    }

    public sealed class Invocation(Calls calls)
    {
        public readonly List<string> Trace = [];
        public Action? AfterRead;
        public Action? BeforeCommit;
        public Action? BeforeReply;

        public long Run(string route, object[] arguments, CancellationToken token = default)
        {
            object Provider(HostBinding binding, object[] args)
            {
                var key = (string)args[0];
                switch (binding.Contract.Name)
                {
                    case Sequence:
                        long cursor = calls.Store.Read(key).Receipts.Count;
                        Trace.Add($"read {cursor}");
                        AfterRead?.Invoke();
                        return cursor;
                    case Finish:
                        var command = new Command(key, (string)args[1], Operation.Finish,
                            (long)args[2], (long)args[3], (string)args[4]);
                        long observed = (long)args[5];
                        Trace.Add($"write {observed}");
                        long result = calls.Store.Commit(command, observed, token, BeforeCommit);
                        Trace.Add($"reply {result}");
                        BeforeReply?.Invoke();
                        return result;
                    default: throw new InvalidOperationException(binding.Contract.Name);
                }
            }
            var runner = new EntryRunner(calls.routes[route], Provider, calls.Domain);
            return (long)(calls.strict ? runner.RunChecked(arguments, token) : runner.Run(arguments, token));
        }
    }

    public Invocation New() => new(this);
}
