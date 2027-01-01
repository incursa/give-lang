// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Monad.AcceleratorHost;

// OpenCL 1.2. Use the system loader, one in-order GPU queue and blocking
// host transfers. No native operation may retain a pointer to a managed span.
internal static class Cl
{
    private const string Dll = "OpenCL.dll";
    internal const ulong Gpu = 1UL << 2;
    internal const uint LittleEndian = 0x1026, Available = 0x1027, Compiler = 0x1028, Name = 0x102B, Driver = 0x102D;
    internal const int NotFound = -1, Unavailable = -2, NoCompiler = -3, Allocation = -4,
        Resources = -5, HostMemory = -6, BuildFailure = -11, FailedEvent = -14, NoPlatforms = -1001;

    // A loader can enumerate platforms yet lack a later transfer or release
    // function. Check the entire import surface before creating any handles.
    internal static void CheckLoader()
    {
        nint library = NativeLibrary.Load(Dll, typeof(Cl).Assembly, DllImportSearchPath.System32);
        try { RequireExports(name => NativeLibrary.TryGetExport(library, name, out _)); }
        finally { NativeLibrary.Free(library); }
    }

    internal static void RequireExports(Func<string, bool> available)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var method in typeof(Cl).GetMethods(flags))
        {
            if (method.GetCustomAttribute<DllImportAttribute>() is not { } import) continue;
            var name = import.EntryPoint ?? method.Name;
            if (!available(name))
                throw new DeviceUnavailableException(DeviceFailure.Unavailable,
                    $"OpenCL loader is missing {name}.", stage: DeviceStage.Discovery);
        }
    }

    [DllImport(Dll)]
    internal static extern int clGetPlatformIDs(uint count, [Out] nint[]? platforms, out uint found);
    [DllImport(Dll)]
    internal static extern int clGetDeviceIDs(nint platform, ulong type, uint count, [Out] nint[]? devices, out uint found);
    [DllImport(Dll)]
    internal static extern int clGetDeviceInfo(nint device, uint key, nuint size, [Out] byte[]? result, out nuint length);
    [DllImport(Dll)]
    internal static extern nint clCreateContext(nint properties, uint count, in nint device, nint notify, nint data, out int status);
    [DllImport(Dll)]
    internal static extern nint clCreateCommandQueue(nint context, nint device, ulong properties, out int status);
    [DllImport(Dll)]
    internal static extern nint clCreateProgramWithSource(nint context, uint count,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] source, nint sizes, out int status);
    [DllImport(Dll)]
    internal static extern int clBuildProgram(nint program, uint count, in nint device, nint options, nint notify, nint data);
    [DllImport(Dll)]
    internal static extern int clGetProgramBuildInfo(nint program, nint device, uint key, nuint size,
        [Out] byte[]? result, out nuint length);
    [DllImport(Dll)]
    internal static extern nint clCreateKernel(nint program, string name, out int status);
    [DllImport(Dll)]
    internal static extern nint clCreateBuffer(nint context, ulong flags, nuint bytes, nint pointer, out int status);
    [DllImport(Dll)]
    internal static extern int clSetKernelArg(nint kernel, uint index, nuint bytes, in nint buffer);
    [DllImport(Dll)]
    internal static extern int clEnqueueWriteBuffer(nint queue, nint buffer, uint blocking, nuint offset,
        nuint count, in byte data, uint waitCount, nint waitList, nint signal);
    [DllImport(Dll)]
    internal static extern int clEnqueueReadBuffer(nint queue, nint buffer, uint blocking, nuint offset,
        nuint count, ref byte data, uint waitCount, nint waitList, nint signal);
    [DllImport(Dll)]
    internal static extern int clEnqueueNDRangeKernel(nint queue, nint kernel, uint dimensions, nint offset,
        in nuint extent, nint local, uint waitCount, nint waitList, out nint signal);
    [DllImport(Dll)]
    internal static extern int clWaitForEvents(uint count, [In] nint[] events);
    [DllImport(Dll)]
    internal static extern int clFinish(nint queue);
    [DllImport(Dll)]
    internal static extern int clReleaseEvent(nint signal);
    [DllImport(Dll)]
    internal static extern int clReleaseMemObject(nint buffer);
    [DllImport(Dll)]
    internal static extern int clReleaseKernel(nint kernel);
    [DllImport(Dll)]
    internal static extern int clReleaseProgram(nint program);
    [DllImport(Dll)]
    internal static extern int clReleaseCommandQueue(nint queue);
    [DllImport(Dll)]
    internal static extern int clReleaseContext(nint context);
}
