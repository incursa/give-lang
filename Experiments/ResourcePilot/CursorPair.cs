// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Runtime;

namespace ResourcePilot;

// Each physical pair owns one scope. Every binding, including a fresh binding
// in a different invocation, shares the same two groups on that scope.
internal sealed class CursorPair(Func<string, CancellationToken, Task>? onEntry = null)
{
    private readonly ResourceScope scope = new();
    private int left;
    private int right;

    public ResourceMethod<Func<int, CancellationToken, Task<int>>> AdvanceLeft =>
        scope.Bind<int, int>(["left"], AdvanceLeftAsync);

    public ResourceMethod<Func<int, CancellationToken, Task<int>>> AdvanceRight =>
        scope.Bind<int, int>(["right"], AdvanceRightAsync);

    public ResourceMethod<Func<string, string, CancellationToken, Task<string>>> Snapshot =>
        scope.Bind<string, string, string>(["left", "right"], SnapshotAsync);

    private async Task<int> AdvanceLeftAsync(int delta, CancellationToken token)
    {
        int next = checked(left + delta);
        await Enter(nameof(AdvanceLeft), token);
        return left = next;
    }

    private async Task<int> AdvanceRightAsync(int delta, CancellationToken token)
    {
        int next = checked(right + delta);
        await Enter(nameof(AdvanceRight), token);
        return right = next;
    }

    private async Task<string> SnapshotAsync(string leftLabel, string rightLabel, CancellationToken token)
    {
        await Enter(nameof(Snapshot), token);
        return FormattableString.Invariant($"{leftLabel}={left} {rightLabel}={right}");
    }

    private Task Enter(string method, CancellationToken token) =>
        onEntry?.Invoke(method, token) ?? Task.CompletedTask;
}
