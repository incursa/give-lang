// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Library;

namespace Monad.AcceleratorHost;

internal sealed partial class OpenClDevice : IByteDevice, IDisposable
{
    private readonly Lock gate = new();
    private nint device, context, queue;
    private readonly Dictionary<ByteBranch, nint[]> programs = [];
    private readonly nint[] buffers = new nint[2];
    private readonly int[] capacity = new int[2];
    private readonly OpenClSubmission submission = new();
    private bool disposed;
    internal string? Description { get; private set; }

    internal static void Check(int status, DeviceStage stage)
    {
        if (status == 0) return;
        string detail = $"OpenCL {stage} returned {status}.";
        var failure = status switch
        {
            Cl.NotFound or Cl.Unavailable or Cl.NoCompiler or Cl.NoPlatforms => DeviceFailure.Unavailable,
            Cl.Allocation => DeviceFailure.Allocation,
            Cl.FailedEvent => DeviceFailure.Reset,
            Cl.Resources => stage switch
            {
                DeviceStage.Discovery => DeviceFailure.Unavailable,
                DeviceStage.Build or DeviceStage.Launch => DeviceFailure.Launch,
                DeviceStage.Allocation => DeviceFailure.Allocation,
                DeviceStage.Upload => DeviceFailure.Upload,
                DeviceStage.Wait => DeviceFailure.Reset,
                DeviceStage.Readback => DeviceFailure.Readback,
                _ => throw new InvalidDataException(detail)
            },
            Cl.HostMemory => throw new OutOfMemoryException(detail),
            _ => throw new InvalidDataException(detail)
        };
        throw new DeviceUnavailableException(failure, detail, stage: stage, nativeStatus: status);
    }

    private static nint Handle(nint handle, int status, DeviceStage operation)
    {
        Check(status, operation);
        return handle != 0 ? handle : throw new InvalidDataException($"Missing OpenCL handle for {operation}.");
    }

    private static byte[] Info(nint id, uint key)
    {
        Check(Cl.clGetDeviceInfo(id, key, 0, null, out nuint size), DeviceStage.Discovery);
        var value = new byte[checked((int)size)];
        Check(Cl.clGetDeviceInfo(id, key, size, value, out _), DeviceStage.Discovery);
        return value;
    }

    private static nint FindGpu()
    {
        Check(Cl.clGetPlatformIDs(0, null, out uint count), DeviceStage.Discovery);
        // The first successful import keeps the system loader resident.
        if (count != 0) Cl.CheckLoader();
        var platforms = new nint[count];
        if (count != 0) Check(Cl.clGetPlatformIDs(count, platforms, out _), DeviceStage.Discovery);
        foreach (var platform in platforms)
        {
            int status = Cl.clGetDeviceIDs(platform, Cl.Gpu, 0, null, out uint found);
            if (status == Cl.NotFound) continue;
            Check(status, DeviceStage.Discovery);
            if (found == 0) continue;
            var devices = new nint[found];
            Check(Cl.clGetDeviceIDs(platform, Cl.Gpu, found, devices, out _), DeviceStage.Discovery);
            foreach (var id in devices)
                if (BitConverter.ToUInt32(Info(id, Cl.Available)) != 0 &&
                    BitConverter.ToUInt32(Info(id, Cl.Compiler)) != 0) return id;
        }
        throw new DeviceUnavailableException(DeviceFailure.Unavailable, "No available OpenCL GPU with a compiler.",
            stage: DeviceStage.Discovery);
    }

    internal void Open()
    {
        lock (gate) OpenCore();
    }

    private void OpenCore()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        submission.RequireIdle();
        if (queue != 0) return;
        if (!OperatingSystem.IsWindows())
            throw new DeviceUnavailableException(DeviceFailure.Unavailable, "The OpenCL adapter requires Windows.",
                stage: DeviceStage.Discovery);
        try
        {
            device = FindGpu();
            string Text(uint key) => Encoding.UTF8.GetString(Info(device, key)).TrimEnd('\0');
            string description = $"{Text(Cl.Name)} (OpenCL driver {Text(Cl.Driver)})";
            context = Handle(Cl.clCreateContext(0, 1, in device, 0, 0, out int error), error, DeviceStage.Discovery);
            try
            {
                queue = Handle(Cl.clCreateCommandQueue(context, device, 0, out error), error, DeviceStage.Discovery);
                Description = description;
            }
            catch
            {
                Cl.clReleaseContext(context);
                context = 0;
                throw;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new DeviceUnavailableException(DeviceFailure.Unavailable, "OpenCL loader unavailable.", error,
                DeviceStage.Discovery);
        }
    }

    private nint[] Compile(ByteBranch branch)
    {
        if (programs.TryGetValue(branch, out var ready)) return ready;
        var kernels = Build(OpenClStencil.Emit(branch), branch.Passes);
        programs.Add(branch, kernels);
        return kernels;
    }

    private nint[] Build(string source, int passes)
    {
        var kernels = new nint[passes];
        nint program = Handle(Cl.clCreateProgramWithSource(context, 1, [source], 0, out int status),
            status, DeviceStage.Build);
        try
        {
            status = Cl.clBuildProgram(program, 1, in device, 0, 0, 0);
            if (status == Cl.BuildFailure)
            {
                const uint buildLog = 0x1183;
                Check(Cl.clGetProgramBuildInfo(program, device, buildLog, 0, null, out nuint length), DeviceStage.Build);
                var log = new byte[checked((int)length)];
                Check(Cl.clGetProgramBuildInfo(program, device, buildLog, length, log, out _), DeviceStage.Build);
                throw new DeviceUnavailableException(DeviceFailure.Launch,
                    "OpenCL kernel build failed. " + Encoding.UTF8.GetString(log).TrimEnd('\0'),
                    stage: DeviceStage.Build, nativeStatus: status);
            }
            Check(status, DeviceStage.Build);
            for (int i = 0; i < kernels.Length; i++)
                kernels[i] = Handle(Cl.clCreateKernel(program, $"step{i}", out status), status, DeviceStage.Build);
            return kernels;
        }
        catch
        {
            foreach (nint kernel in kernels) if (kernel != 0) Cl.clReleaseKernel(kernel);
            throw;
        }
        finally { Cl.clReleaseProgram(program); }
    }

    private void Reserve(int i, int size)
    {
        if (size <= capacity[i]) return;
        if (buffers[i] != 0) Cl.clReleaseMemObject(buffers[i]);
        buffers[i] = 0;
        capacity[i] = 0;
        buffers[i] = Handle(Cl.clCreateBuffer(context, 1, (nuint)size, 0, out int status),
            status, DeviceStage.Allocation);
        capacity[i] = size;
    }

    private void Upload(int i, ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty) return;
        Check(Cl.clEnqueueWriteBuffer(queue, buffers[i], 1, 0, (nuint)input.Length,
            in MemoryMarshal.GetReference(input), 0, 0, 0), DeviceStage.Upload);
    }

    private void Download(int i, Span<byte> output) =>
        Check(Cl.clEnqueueReadBuffer(queue, buffers[i], 1, 0, (nuint)output.Length,
            ref MemoryMarshal.GetReference(output), 0, 0, 0), DeviceStage.Readback);

    private void Dispatch(nint[] kernels, int size, CancellationToken token)
    {
        var events = new nint[kernels.Length];
        nuint extent = (nuint)size;
        try
        {
            for (int i = 0; i < kernels.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                nint kernel = kernels[i];
                for (int j = 0; j < 2; j++)
                    Check(Cl.clSetKernelArg(kernel, (uint)j, (nuint)IntPtr.Size, in buffers[(i + j) % 2]), DeviceStage.Launch);
                int status = Cl.clEnqueueNDRangeKernel(queue, kernel, 1, 0, in extent, 0, 0, 0, out nint signal);
                // An error leaves the event out parameter undefined. Only
                // release handles from confirmed submissions.
                events[i] = submission.Enqueued(status, signal);
            }
            submission.Waited(Cl.clWaitForEvents((uint)events.Length, events));
        }
        finally
        {
            foreach (nint signal in events) if (signal != 0) Cl.clReleaseEvent(signal);
        }
    }

    public Completion Execute(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output, CancellationToken token)
    {
        lock (gate)
        {
            try { return Transform(branch, input, output, token); }
            finally { Drain(); }
        }
    }

    private Completion Transform(ByteBranch branch, ReadOnlySpan<byte> input, Span<byte> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length != output.Length) throw new InvalidDataException("Incorrect device output capacity.");
        OpenCore();
        if (input.IsEmpty) return new(0, 0);
        var kernels = Compile(branch);
        Reserve(0, input.Length);
        Reserve(1, input.Length);
        token.ThrowIfCancellationRequested();
        long start = Stopwatch.GetTimestamp();
        Upload(0, input);
        long uploaded = Stopwatch.GetTimestamp();
        Dispatch(kernels, input.Length, token);
        long finished = Stopwatch.GetTimestamp();
        token.ThrowIfCancellationRequested();
        Download(kernels.Length % 2, output);
        return new(0, output.Length, Stopwatch.GetElapsedTime(start, uploaded),
            Stopwatch.GetElapsedTime(uploaded, finished), Stopwatch.GetElapsedTime(finished));
    }

    public void Drain()
    {
        lock (gate) submission.Drain(queue, Cl.clFinish);
    }

    public void Dispose()
    {
        lock (gate) Close();
    }

    private void Close()
    {
        if (disposed) return;
        disposed = true;
        try { if (!submission.DrainFailed) Drain(); }
        finally
        {
            foreach (var buffer in buffers) if (buffer != 0) Cl.clReleaseMemObject(buffer);
            foreach (var kernel in grouped) Cl.clReleaseKernel(kernel);
            foreach (var kernels in programs.Values)
                foreach (var kernel in kernels) Cl.clReleaseKernel(kernel);
            programs.Clear();
            if (queue != 0) Cl.clReleaseCommandQueue(queue);
            if (context != 0) Cl.clReleaseContext(context);
        }
    }
}
