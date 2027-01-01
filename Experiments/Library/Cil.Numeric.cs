// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

public static partial class Cil
{
    /// <summary>Emit a standalone checked numeric application. The generated
    /// assembly uses only the CLR. Run returns status and writes the payload.</summary>
    public static byte[] EmitNumeric(ScalarPlan plan) => EmitCore(plan, null);

    /// <summary>Embed the approved frozen inputs in a standalone numeric application.</summary>
    public static byte[] EmitNumeric(FrozenReader reader, FrozenTable table, string approvedPin) =>
        EmitFrozen(NumericTarget.FrozenProgram.Bind(reader, table, approvedPin));

    internal static byte[] EmitFrozen(NumericTarget.FrozenProgram program) => EmitCore(program.Plan, program);

    private static byte[] EmitCore(ScalarPlan plan, NumericTarget.FrozenProgram? program)
    {
        NumericTarget.Validate(plan, program, cil: true);
        var assembly = new PersistedAssemblyBuilder(
            new AssemblyName("GiveNumeric") { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        var api = assembly.DefineDynamicModule("GiveNumeric.dll").DefineType("Give.Generated.Numeric",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Contract(typeof(object)));
        var run = api.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static, typeof(int),
            [typeof(long[]), typeof(long).MakeByRefType()]);
        run.DefineParameter(1, ParameterAttributes.In, "input");
        run.DefineParameter(2, ParameterAttributes.Out, "value");
        var il = run.GetILGenerator();
        var target = new NumericCil(api, il);
        target.Build(plan, program);
        api.CreateType();
        return Serialize(assembly, target);
    }

    // DefineInitializedData creates public top-level layout types even for
    // private fields. Restrict only those carriers before hashing the image.
    // ECMA-335 II.22.37 places the four-byte Flags first in each TypeDef row.
    private static void HideDataTypes(byte[] image, int metadataStart, MetadataReader reader,
        PersistedAssemblyBuilder assembly, NumericCil target)
    {
        // The numeric target creates its own module containing only the API and
        // these carrier types. Never accept arbitrary module-local tokens here.
        foreach (var type in target.DataTypes.Distinct())
        {
            if (!ReferenceEquals(type.Assembly, assembly) || !type.IsExplicitLayout || !type.IsValueType)
                throw new InvalidDataException("Unexpected initialized-data owner or layout.");
            var handle = (TypeDefinitionHandle)MetadataTokens.Handle(type.MetadataToken);
            var flags = reader.GetTypeDefinition(handle).Attributes;
            if ((flags & TypeAttributes.VisibilityMask) == TypeAttributes.NotPublic) continue;
            if ((flags & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                throw new InvalidDataException("Expected a top-level initialized-data type.");
            int offset = metadataStart + reader.GetTableMetadataOffset(TableIndex.TypeDef) +
                (MetadataTokens.GetRowNumber(handle) - 1) * reader.GetTableRowSize(TableIndex.TypeDef);
            var row = image.AsSpan(offset, sizeof(uint));
            if (BinaryPrimitives.ReadUInt32LittleEndian(row) != (uint)flags)
                throw new InvalidDataException("Unexpected data type metadata layout.");
            BinaryPrimitives.WriteUInt32LittleEndian(row, (uint)(flags & ~TypeAttributes.VisibilityMask));
        }
    }

    private sealed partial class NumericCil(TypeBuilder api, ILGenerator il, RecordApi? records = null) : NumericTarget
    {
        private readonly Stack<Label> blocks = [];
        private Label fieldEnd;
        // DefineInitializedData rejects fields >= 0x3f0000 bytes on .NET 10.
        // Use the largest smaller power of two for quotient and remainder.
        private const int ChunkShift = 21;
        private const int ChunkSize = 1 << ChunkShift;
        private readonly Dictionary<NumericTable, FieldBuilder[]> tables = [];
        private LocalBuilder[] locals = [];

        internal IEnumerable<Type> DataTypes => tables.Values.SelectMany(fields => fields).Select(f => f.FieldType);
        protected override bool UseMembership => true;
        private bool directShiftCounts;
        private int pendingCount = -1;
        private LocalBuilder? spanIndex;

        internal void Build(ScalarPlan plan, FrozenProgram? program)
        {
            directShiftCounts = program == null && (plan.UsesPrimitives || plan.UsesColumns);
            LowerWithEdits(plan, program);
        }

        protected override void Start(int count, int size)
        {
            locals = [.. Enumerable.Range(0, size).Select(_ => il.DeclareLocal(typeof(long)))];
            if (records != null)
            {
                records.LoadInputs(il, locals);
                return;
            }
            var invalid = il.DefineLabel();
            var body = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brfalse, invalid);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ldc_I4, count);
            il.Emit(OpCodes.Beq, body);
            il.MarkLabel(invalid);
            Exit(5);
            il.MarkLabel(body);
            for (int i = 0; i < count; i++)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_I8);
                Set(i);
            }
        }

        // A CLR shift consumes an i32 count. Delay one small literal until
        // its immediate consumer is known. Other instructions and labels
        // always see the original i64 stack, including checked count tests.
        private void FlushLiteral(bool shift = false)
        {
            if (pendingCount >= 0)
            {
                if (shift) il.Emit(OpCodes.Ldc_I4, pendingCount);
                else il.Emit(OpCodes.Ldc_I8, (long)pendingCount);
                pendingCount = -1;
            }
            else if (shift) il.Emit(OpCodes.Conv_I4);
        }

        protected override void Get(int local) { FlushLiteral(); il.Emit(OpCodes.Ldloc, locals[local]); }
        protected override void Set(int local) { FlushLiteral(); il.Emit(OpCodes.Stloc, locals[local]); }
        protected override void Literal(long value)
        {
            FlushLiteral();
            if (directShiftCounts && value is >= 0 and < 64) pendingCount = (int)value;
            else il.Emit(OpCodes.Ldc_I8, value);
        }

        protected override void SmallQuotient(int divisor)
        {
            FlushLiteral();
            il.Emit(OpCodes.Conv_U4);
            il.Emit(OpCodes.Ldc_I4, divisor);
            il.Emit(OpCodes.Div_Un);
            il.Emit(OpCodes.Conv_U8);
        }

        protected override void ReadTable(NumericTable table)
        {
            FlushLiteral();
            if (!tables.TryGetValue(table, out var fields))
            {
                fields = new FieldBuilder[1 + (table.Length - 1) / ChunkSize];
                for (int i = 0; i < fields.Length; i++)
                {
                    int start = i * ChunkSize;
                    string name = fields.Length == 1 ? $"Table{tables.Count}" : $"Table{tables.Count}_{i}";
                    var data = fields.Length == 1 ? table.ToArray() :
                        table.ToArray(start, Math.Min(ChunkSize, table.Length - start));
                    fields[i] = api.DefineInitializedData(name, data,
                        FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly);
                }
                tables.Add(table, fields);
            }

            // Keep the original field name and instructions for ordinary constants.
            if (fields.Length == 1)
            {
                LoadOctet(fields[0]);
                return;
            }

            // Lowering already checked the i64 index against this nonempty
            // table. The final chunk (possibly short) is the only fallthrough.
            // Never assume adjacent RVAs or merge pointers of different layouts.
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, ChunkShift);
            il.Emit(OpCodes.Shr_Un);
            var labels = Enumerable.Range(0, fields.Length - 1).Select(_ => il.DefineLabel()).ToArray();
            var done = il.DefineLabel();
            if (labels.Length == 1) il.Emit(OpCodes.Brfalse, labels[0]);
            else il.Emit(OpCodes.Switch, labels);
            for (int i = fields.Length - 1; i >= 0; i--)
            {
                if (i < labels.Length) il.MarkLabel(labels[i]);
                if (i != 0)
                {
                    il.Emit(OpCodes.Ldc_I4, ChunkSize - 1);
                    il.Emit(OpCodes.And);
                }
                LoadOctet(fields[i]);
                if (i != 0) il.Emit(OpCodes.Br, done);
            }
            il.MarkLabel(done);
        }

        private void LoadOctet(FieldBuilder field)
        {
            il.Emit(OpCodes.Conv_I);
            il.Emit(OpCodes.Ldsflda, field);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldind_U1);
            il.Emit(OpCodes.Conv_U8);
        }

        protected override void Emit(Op op)
        {
            FlushLiteral(op is Op.Shl or Op.Shr or Op.Ushr);
            if (op is Op.DestinationLength or Op.WriteByte or Op.PayloadOverlap or Op.CopyPayload)
            {
                EmitWriterOp(op);
                return;
            }
            if (op == Op.PopCount64)
            {
                il.Emit(OpCodes.Call, typeof(System.Numerics.BitOperations).GetMethod("PopCount", [typeof(ulong)])!);
                il.Emit(OpCodes.Conv_I8);
                return;
            }
            if (op == Op.ReadSpanByte)
            {
                // The checked absolute offset is relative to the argument.
                // Consume the readonly reference immediately, without pinning.
                spanIndex ??= il.DeclareLocal(typeof(int));
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Stloc, spanIndex);
                il.Emit(OpCodes.Ldarga_S, (byte)0);
                il.Emit(OpCodes.Ldloc, spanIndex);
                il.Emit(OpCodes.Call, typeof(ReadOnlySpan<byte>).GetProperty("Item")!.GetMethod!);
                il.Emit(OpCodes.Ldind_U1);
                il.Emit(OpCodes.Conv_U8);
                return;
            }
            if (op == Op.BeginField) { fieldEnd = il.DefineLabel(); return; }
            if (op == Op.AbortField) { il.Emit(OpCodes.Br, fieldEnd); return; }
            if (op == Op.EndField) { il.MarkLabel(fieldEnd); return; }
            if (op == Op.Loop)
            {
                blocks.Push(il.DefineLabel());
                il.MarkLabel(blocks.Peek());
                return;
            }
            if (op == Op.Repeat)
            {
                il.Emit(OpCodes.Brtrue, blocks.Pop());
                return;
            }
            if (op == Op.Eqz) il.Emit(OpCodes.Ldc_I8, 0L);
            il.Emit(op switch
            {
                Op.Add => OpCodes.Add, Op.Sub => OpCodes.Sub, Op.Mul => OpCodes.Mul,
                Op.Div => OpCodes.Div, Op.Rem => OpCodes.Rem, Op.And => OpCodes.And,
                Op.UnsignedDiv => OpCodes.Div_Un, Op.UnsignedRem => OpCodes.Rem_Un,
                Op.Or => OpCodes.Or, Op.Xor => OpCodes.Xor, Op.Shl => OpCodes.Shl,
                Op.Shr => OpCodes.Shr, Op.Ushr => OpCodes.Shr_Un,
                Op.Eq or Op.Eqz => OpCodes.Ceq, Op.Lt or Op.Gte => OpCodes.Clt,
                Op.Gt or Op.Lte => OpCodes.Cgt, Op.UnsignedLte => OpCodes.Cgt_Un,
                Op.Signed32 => OpCodes.Conv_I4,
                _ => throw new ArgumentOutOfRangeException(nameof(op))
            });
            if (op is Op.Lte or Op.Gte or Op.UnsignedLte) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ceq); }
            if (op is Op.Eq or Op.Eqz or Op.Lt or Op.Gt or Op.Lte or Op.Gte or Op.UnsignedLte or Op.Signed32)
                il.Emit(OpCodes.Conv_I8);
        }

        protected override void If(Op condition)
        {
            FlushLiteral();
            blocks.Push(il.DefineLabel());
            il.Emit(condition switch
            {
                Op.Truth => OpCodes.Brfalse, Op.Eqz => OpCodes.Brtrue,
                Op.Eq => OpCodes.Bne_Un, Op.Ne => OpCodes.Beq,
                Op.Lt => OpCodes.Bge, Op.Gt => OpCodes.Ble,
                Op.Lte => OpCodes.Bgt, Op.Gte => OpCodes.Blt,
                Op.UnsignedLte => OpCodes.Bgt_Un, Op.UnsignedGt => OpCodes.Ble_Un,
                _ => throw new ArgumentOutOfRangeException(nameof(condition))
            }, blocks.Peek());
        }
        protected override void Else()
        {
            FlushLiteral();
            var end = il.DefineLabel();
            il.Emit(OpCodes.Br, end);
            il.MarkLabel(blocks.Pop());
            blocks.Push(end);
        }
        protected override void End() { FlushLiteral(); il.MarkLabel(blocks.Pop()); }
        protected override void PublishRecord(int[] fields)
        {
            FlushLiteral();
            records!.Publish(il, locals, fields);
        }

        protected override void Exit(int error, int result = -1)
        {
            FlushLiteral();
            if (records is { Writer: true })
            {
                il.Emit(records.Destination switch { 0 => OpCodes.Ldarg_1, 1 => OpCodes.Ldarg_2, _ => OpCodes.Ldarg_3 });
                if (result < 0) il.Emit(OpCodes.Ldc_I4_0);
                else { il.Emit(OpCodes.Ldloc, locals[result]); il.Emit(OpCodes.Conv_I4); }
                il.Emit(OpCodes.Stind_I4);
            }
            else if (records != null)
            {
                il.Emit(records.OutputAddress);
                il.Emit(OpCodes.Initobj, records.Output);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_1);
                if (result < 0) il.Emit(OpCodes.Ldc_I8, 0L); else il.Emit(OpCodes.Ldloc, locals[result]);
                il.Emit(OpCodes.Stind_I8);
            }
            il.Emit(OpCodes.Ldc_I4, error);
            il.Emit(OpCodes.Ret);
        }
    }
}
