// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Monad.Computation;

namespace Monad.MetalHost;

/// <summary>Reuse a grouped Metal pipeline and its private buffers across
/// consecutive equal-sized batches. Each call checks its own proof and
/// returns a detached table. Dispose the session after the last batch.</summary>
public sealed class GroupedMetalSession : IDisposable
{
    private sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle() : base(true) { }
        protected override bool ReleaseHandle() { GroupedMetalSession.Close(handle); return true; }
    }

    [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string code, int bytes, int rows,
        int groups, int cells, int encoded, out Handle handle);
    [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_run")]
    private static extern int Execute(Handle handle, [In] int[] data, int bytes, [Out] int[] table,
        int cells, IntPtr encoded, int length, IntPtr deviceSeconds, IntPtr stagingSeconds);
    [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_close")]
    private static extern void Close(IntPtr handle);

    private readonly object gate = new();
    private bool disposed;
    private Handle? queue;
    private string? source;
    private GroupedRows? last;
    private int rows, bytes;

    public int[] Run(GroupedRows proof, int[] columns, int rowCount, CancellationToken token)
    {
        var saved = GroupedMetal.Stage(proof, columns, rowCount, token);
        var result = new int[proof.Groups * proof.Fields.Count];
        int length = checked(saved.Length * sizeof(int));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            token.ThrowIfCancellationRequested();
            // A batch can tighten a bound without changing the shader.
            // The native queue also fixes the exact buffer extents.
            var code = ReferenceEquals(last, proof) ? source! : GroupedMetal.Emit(proof, false);
            if (queue != null && (rows != rowCount || bytes != length || last!.Groups != proof.Groups ||
                last.Fields.Count != proof.Fields.Count || code != source)) Release();
            try
            {
                if (queue == null)
                {
                    GroupedMetal.Invoke(() => Open(code, length, rowCount, proof.Groups,
                        result.Length, 0, out queue), token);
                    if (queue == null || queue.IsInvalid)
                        throw new InvalidDataException("Missing grouped Metal session handle.");
                    (source, rows, bytes) = (code, rowCount, length);
                }
                last = proof;
                GroupedMetal.Invoke(() => Execute(queue, saved, length, result, result.Length, IntPtr.Zero, 0,
                    IntPtr.Zero, IntPtr.Zero), token);
                proof.ValidateResult(result, rowCount);
                token.ThrowIfCancellationRequested();
                return result;
            }
            catch
            {
                Release();
                throw;
            }
        }
    }

    private void Release()
    {
        queue?.Dispose();
        (queue, source, last) = (null, null, null);
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Release();
        }
    }
}
