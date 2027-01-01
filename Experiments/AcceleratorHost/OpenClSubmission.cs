// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.ExceptionServices;

namespace Monad.AcceleratorHost;

// One in-order queue. The device lock covers submission, the event wait
// and any drain. A successful enqueue can leave work in flight even if
// the driver failed to supply a usable completion event.
internal sealed class OpenClSubmission
{
    private bool pending;
    private ExceptionDispatchInfo? drainFailure;
    internal bool DrainFailed => drainFailure != null;

    internal void RequireIdle()
    {
        drainFailure?.Throw();
        if (pending) throw new InvalidOperationException("Previous OpenCL work is still pending.");
    }

    internal nint Enqueued(int status, nint signal)
    {
        drainFailure?.Throw();
        OpenClDevice.Check(status, DeviceStage.Launch);
        pending = true;
        return signal != 0 ? signal : throw new InvalidDataException("Missing OpenCL completion event.");
    }

    internal void Waited(int status)
    {
        drainFailure?.Throw();
        OpenClDevice.Check(status, DeviceStage.Wait);
        pending = false;
    }

    internal void Drain(nint queue, Func<nint, int> finish)
    {
        drainFailure?.Throw();
        if (!pending) return;
        try
        {
            int status = finish(queue);
            if (status != 0) throw new InvalidDataException($"Could not confirm OpenCL queue completion ({status}).");
            pending = false;
        }
        catch (Exception error)
        {
            // A later caller must see the same failed drain. Retrying the
            // fence cannot authorize reuse of buffers of unknown state.
            drainFailure = ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }
}
