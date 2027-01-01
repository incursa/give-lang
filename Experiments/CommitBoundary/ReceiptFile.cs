// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.CommitBoundary;

/// <summary>Single writer in a private directory. Only the test driver controls these gates.</summary>
internal sealed class ReceiptFile(string directory)
{
    public string Destination { get; } = Path.Combine(directory, "receipt.txt");
    public string Staging { get; } = Path.Combine(directory, "receipt.pending");
    public Gate Prepared { get; } = new();
    public Gate Replaced { get; } = new();
    public Gate Cleanup { get; } = new();

    public async Task<int> WriteAsync(int amount, CancellationToken stop)
    {
        bool ownsStaging = false;
        try
        {
            using (var stream = new FileStream(Staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStaging = true;
                stream.Write(Encoding.UTF8.GetBytes(amount.ToString(CultureInfo.InvariantCulture)));
                stream.Flush(flushToDisk: true);
            }

            await Prepared.Pause();
            stop.ThrowIfCancellationRequested();
            File.Replace(Staging, Destination, destinationBackupFileName: null);
            ownsStaging = false; // The name can now belong to someone else.
            await Replaced.Pause();

            // No cancellation check after commit. The new receipt is already visible.
            return amount;
        }
        finally
        {
            if (ownsStaging) File.Delete(Staging);
            await Cleanup.Pause();
        }
    }
}

internal sealed class Gate
{
    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Reached => reached.Task;

    public Task Pause()
    {
        reached.SetResult();
        return resume.Task;
    }

    public void Release() => resume.TrySetResult();
    public void Fail(Exception error) => resume.SetException(error);
}
