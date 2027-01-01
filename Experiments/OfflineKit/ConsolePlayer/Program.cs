// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Give.Offline;
using Monad.Computation;

return Session.Launch(() => new Session(EntryPackage.Read(ProgramImage.Read())).Run(args));

internal static class ProgramImage
{
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "_dyld_get_image_header")]
    private static extern nint Header(uint index);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getsectiondata")]
    private static extern nint Section(nint header, string segment, string name, out nuint size);

    // Read the original mapped executable, even if its path has since changed.
    public static byte[] Read()
    {
        var header = Header(0);
        if (header == 0) throw new InvalidDataException("Expected a Mach-O executable.");
        var data = Section(header, "__TEXT", "__give_plan", out var size);
        if (data == 0 || size == 0 || size > EntryPackage.MaxBytes)
            throw new InvalidDataException("Missing or oversized embedded Give plan.");
        byte[] plan = new byte[(int)size];
        Marshal.Copy(data, plan, 0, plan.Length);
        return plan;
    }
}
