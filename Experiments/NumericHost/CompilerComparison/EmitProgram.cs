// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace CompilerComparison;

internal static class EmitProgram
{
    public static int Main(string[] args)
    {
        try
        {
            if (args is not [var model, var path])
                throw new InvalidDataException("Supply the trusted compiler package and a new CIL file.");
            var bytes = File.ReadAllBytes(model);
            using var image = new MemoryStream();
            var package = new Emitter().Emit(bytes, image);
            image.Position = 0;
            using var reader = new PEReader(image, PEStreamOptions.LeaveOpen);
            var metadata = reader.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                if (name is not ("CompilerSupport" or "System.Runtime" or "System.Private.CoreLib"))
                    throw new InvalidDataException($"Unexpected CIL dependency {name}.");
            }
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            image.WriteTo(file);
            Console.WriteLine($"CIL: {package.Definitions.Length} bodies, " +
                $"{package.Definitions.Sum(d => d.Plan.Steps.Length)} activities, {image.Length} bytes.");
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
