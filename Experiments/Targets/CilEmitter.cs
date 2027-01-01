// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Monad.Targets;

/// <summary>Persist a verified, pure Int32 flow as Monad.Generated.Program.Evaluate(int).</summary>
public static class CilEmitter
{
    /// <summary>
    /// The runner validates the straight-line graph and its result port before emission.
    /// An input index of -1 keeps every literal. Otherwise the selected constant reads argument 0.
    /// </summary>
    public static byte[] Emit(Flow graph, int inputIndex)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (inputIndex < -1 || inputIndex >= graph.Nodes.Length)
            throw new ArgumentOutOfRangeException(nameof(inputIndex));
        if (inputIndex >= 0 && graph.Nodes[inputIndex].Op != "const")
            throw new ArgumentException("The input must select a constant.", nameof(inputIndex));

        var il = new InstructionEncoder(new BlobBuilder());
        var slots = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < graph.Nodes.Length; i++)
        {
            var node = graph.Nodes[i];
            switch (node.Op)
            {
                case "const":
                    if (i == inputIndex) il.LoadArgument(0);
                    else il.LoadConstantI4(node.Value!.Value);
                    break;
                case "copy":
                    il.LoadLocal(slots[node.Inputs[0]]);
                    break;
                case "add":
                    il.LoadLocal(slots[node.Inputs[0]]);
                    il.LoadLocal(slots[node.Inputs[1]]);
                    il.OpCode(ILOpCode.Add); // Int32 wraps. Add_ovf would change source semantics.
                    break;
                default:
                    throw new NotSupportedException($"Unsupported CIL operation '{node.Op}'.");
            }
            // Materialize each occurrence once, regardless of how many consumers use it.
            il.StoreLocal(i);
            slots.Add(node.Id, i);
        }
        il.LoadLocal(slots[graph.Outputs["result"]]);
        il.OpCode(ILOpCode.Ret);
        return BuildAssembly(il, slots.Count);
    }

    private static byte[] BuildAssembly(InstructionEncoder il, int localCount)
    {
        var metadata = new MetadataBuilder();
        // Distinct programs can coexist in one load context. Never use random IDs or wall time.
        var name = "Monad.Generated." + Convert.ToHexString(SHA256.HashData(il.CodeBuilder.ToArray()));
        var mvid = metadata.ReserveGuid();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), mvid.Handle, default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0),
            default, default, 0, AssemblyHashAlgorithm.Sha256);

        var core = typeof(object).Assembly.GetName();
        var reference = metadata.AddAssemblyReference(metadata.GetOrAddString(core.Name!), core.Version!,
            default, metadata.GetOrAddBlob(core.GetPublicKeyToken()!), 0, default);
        var objectType = metadata.AddTypeReference(reference, metadata.GetOrAddString("System"),
            metadata.GetOrAddString("Object"));

        var locals = new BlobBuilder();
        var variables = new BlobEncoder(locals).LocalVariableSignature(localCount);
        for (int i = 0; i < localCount; i++) variables.AddVariable().Type().Int32();
        var localSignature = metadata.AddStandaloneSignature(metadata.GetOrAddBlob(locals));
        var bodies = new BlobBuilder();
        int offset = new MethodBodyStreamEncoder(bodies).AddMethodBody(il, maxStack: 2,
            localVariablesSignature: localSignature, attributes: MethodBodyAttributes.InitLocals);

        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature().Parameters(1,
            result => result.Type().Int32(), args => args.AddParameter().Type().Int32());
        var input = metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("input"), 1);
        var method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static |
            MethodAttributes.HideBySig, MethodImplAttributes.IL, metadata.GetOrAddString("Evaluate"),
            metadata.GetOrAddBlob(signature), offset, input);

        // The first type row is the empty module. Both method lists start at Evaluate,
        // so only Program owns that method.
        var firstField = MetadataTokens.FieldDefinitionHandle(1);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"),
            default, firstField, method);
        metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed,
            metadata.GetOrAddString("Monad.Generated"), metadata.GetOrAddString("Program"),
            objectType, firstField, method);

        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
            bodies, deterministicIdProvider: ContentId);
        var image = new BlobBuilder();
        var id = pe.Serialize(image);
        new BlobWriter(mvid.Content).WriteGuid(id.Guid);
        return image.ToArray();
    }

    private static BlobContentId ContentId(IEnumerable<Blob> blobs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var blob in blobs) hash.AppendData(blob.GetBytes().AsSpan());
        return BlobContentId.FromHash(hash.GetHashAndReset());
    }
}
