using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace Subcore.Core.Index;

/// <summary>
/// Computes canonicalized SHA-256 hashes of method IL bodies, stripping volatile
/// metadata tokens, user-string heap offsets, and raw branch byte offsets.
/// </summary>
public static class IlBodyHasher
{
    internal enum OperandKind : byte
    {
        InlineNone,
        ShortInlineI,
        ShortInlineVar,
        ShortInlineBrTarget,
        InlineVar,
        InlineI,
        InlineBrTarget,
        ShortInlineR,
        InlineI8,
        InlineR,
        InlineString,
        InlineSig,
        InlineMethod,
        InlineField,
        InlineType,
        InlineTok,
        InlineSwitch
    }

    internal readonly record struct DecodedInstruction(
        int ByteOffset,
        int NextByteOffset,
        ILOpCode OpCode,
        OperandKind OperandKind,
        long IntOperand,
        double FloatOperand,
        int TokenOperand,
        int[]? SwitchTargets);

    public static string? ComputeHash(
        PEFile peFile,
        MetadataModule metadataModule,
        MethodDefinitionHandle methodHandle,
        IMethod resolvedMethod)
    {
        ArgumentNullException.ThrowIfNull(peFile);
        ArgumentNullException.ThrowIfNull(metadataModule);
        ArgumentNullException.ThrowIfNull(resolvedMethod);

        if (!TryDecodeBody(peFile, methodHandle, out var body, out var instructions, out var ilLength) || body is null)
            return null;

        return ComputeHash(peFile, metadataModule, body, instructions, ilLength, resolvedMethod);
    }

    internal static string ComputeHash(
        PEFile peFile,
        MetadataModule metadataModule,
        MethodBodyBlock body,
        IReadOnlyList<DecodedInstruction> instructions,
        int ilLength,
        IMethod resolvedMethod)
    {
        ArgumentNullException.ThrowIfNull(peFile);
        ArgumentNullException.ThrowIfNull(metadataModule);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(resolvedMethod);

        var offsetToIndex = new Dictionary<int, int>(instructions.Count + 1);
        for (var i = 0; i < instructions.Count; i++)
            offsetToIndex[instructions[i].ByteOffset] = i;
        offsetToIndex[ilLength] = instructions.Count;

        var genericContext = new GenericContext(resolvedMethod.DeclaringType?.TypeParameters, resolvedMethod.TypeParameters);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        if (!body.LocalSignature.IsNil)
        {
            try
            {
                var locals = metadataModule.DecodeLocalSignature(body.LocalSignature, genericContext);
                writer.Write((byte)1);
                writer.Write(locals.Length);
                foreach (var localType in locals)
                    WriteString(writer, SymbolId.ForType(localType));
            }
            catch
            {
                writer.Write((byte)1);
                writer.Write(-1);
            }
        }
        else
        {
            writer.Write((byte)1);
            writer.Write(0);
        }

        var regions = body.ExceptionRegions;
        writer.Write((byte)2);
        writer.Write(regions.Length);
        foreach (var region in regions)
        {
            writer.Write((int)region.Kind);
            writer.Write(MapOffset(offsetToIndex, region.TryOffset));
            writer.Write(MapOffset(offsetToIndex, region.TryOffset + region.TryLength));
            writer.Write(MapOffset(offsetToIndex, region.HandlerOffset));
            writer.Write(MapOffset(offsetToIndex, region.HandlerOffset + region.HandlerLength));
            if (region.Kind == ExceptionRegionKind.Filter)
            {
                writer.Write(MapOffset(offsetToIndex, region.FilterOffset));
            }
            else if (region.Kind == ExceptionRegionKind.Catch && !region.CatchType.IsNil)
            {
                WriteTypeHandle(writer, peFile.Metadata, metadataModule, region.CatchType, genericContext);
            }
        }

        writer.Write((byte)3);
        writer.Write(instructions.Count);
        for (var i = 0; i < instructions.Count; i++)
        {
            var instr = instructions[i];
            var (canonicalOpCode, normalizedInt) = NormalizeOpCode(instr);
            writer.Write((ushort)canonicalOpCode);

            switch (instr.OperandKind)
            {
                case OperandKind.InlineNone:
                    if (canonicalOpCode != instr.OpCode)
                        writer.Write(normalizedInt);
                    break;

                case OperandKind.ShortInlineI:
                case OperandKind.ShortInlineVar:
                case OperandKind.InlineVar:
                case OperandKind.InlineI:
                case OperandKind.InlineI8:
                    writer.Write(instr.IntOperand);
                    break;

                case OperandKind.ShortInlineR:
                case OperandKind.InlineR:
                    writer.Write(BitConverter.DoubleToInt64Bits(instr.FloatOperand));
                    break;

                case OperandKind.ShortInlineBrTarget:
                case OperandKind.InlineBrTarget:
                    {
                        var targetOffset = instr.NextByteOffset + (int)instr.IntOperand;
                        var delta = MapOffset(offsetToIndex, targetOffset) - i;
                        writer.Write(delta);
                        break;
                    }

                case OperandKind.InlineSwitch:
                    {
                        var targets = instr.SwitchTargets!;
                        writer.Write(targets.Length);
                        foreach (var targetDelta in targets)
                        {
                            var targetOffset = instr.NextByteOffset + targetDelta;
                            var delta = MapOffset(offsetToIndex, targetOffset) - i;
                            writer.Write(delta);
                        }
                        break;
                    }

                case OperandKind.InlineString:
                    {
                        var str = ReadUserString(peFile.Metadata, instr.TokenOperand);
                        WriteString(writer, str);
                        break;
                    }

                case OperandKind.InlineSig:
                    {
                        WriteStandaloneSignature(writer, peFile.Metadata, metadataModule, instr.TokenOperand, genericContext);
                        break;
                    }

                case OperandKind.InlineType:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        WriteTypeHandle(writer, peFile.Metadata, metadataModule, handle, genericContext);
                        break;
                    }

                case OperandKind.InlineMethod:
                case OperandKind.InlineField:
                case OperandKind.InlineTok:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        WriteEntityOrTypeHandle(writer, peFile.Metadata, metadataModule, handle, genericContext);
                        break;
                    }
            }
        }

        writer.Flush();
        var hash = SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length));
        return Convert.ToHexStringLower(hash);
    }

    internal static bool TryDecodeBody(
        PEFile peFile,
        MethodDefinitionHandle methodHandle,
        out MethodBodyBlock? body,
        out List<DecodedInstruction> instructions,
        out int ilLength)
    {
        instructions = [];
        ilLength = 0;

        var methodDef = peFile.Metadata.GetMethodDefinition(methodHandle);
        if (methodDef.RelativeVirtualAddress == 0)
        {
            body = null;
            return false;
        }

        body = peFile.Reader.GetMethodBody(methodDef.RelativeVirtualAddress);
        var reader = body.GetILReader();
        ilLength = reader.Length;

        while (reader.RemainingBytes > 0)
        {
            var byteOffset = reader.Offset;
            var first = reader.ReadByte();
            var opCode = first == 0xFE && reader.RemainingBytes > 0
                ? (ILOpCode)(0xFE00 | reader.ReadByte())
                : (ILOpCode)first;

            var kind = GetOperandKind(opCode);
            long intOp = 0;
            double floatOp = 0;
            var tokenOp = 0;
            int[]? switchTargets = null;

            switch (kind)
            {
                case OperandKind.InlineNone:
                    break;
                case OperandKind.ShortInlineI:
                    intOp = reader.ReadSByte();
                    break;
                case OperandKind.ShortInlineVar:
                    intOp = reader.ReadByte();
                    break;
                case OperandKind.ShortInlineBrTarget:
                    intOp = reader.ReadSByte();
                    break;
                case OperandKind.InlineVar:
                    intOp = reader.ReadUInt16();
                    break;
                case OperandKind.InlineI:
                    intOp = reader.ReadInt32();
                    break;
                case OperandKind.InlineBrTarget:
                    intOp = reader.ReadInt32();
                    break;
                case OperandKind.ShortInlineR:
                    floatOp = reader.ReadSingle();
                    break;
                case OperandKind.InlineI8:
                    intOp = reader.ReadInt64();
                    break;
                case OperandKind.InlineR:
                    floatOp = reader.ReadDouble();
                    break;
                case OperandKind.InlineString:
                case OperandKind.InlineSig:
                case OperandKind.InlineMethod:
                case OperandKind.InlineField:
                case OperandKind.InlineType:
                case OperandKind.InlineTok:
                    tokenOp = reader.ReadInt32();
                    break;
                case OperandKind.InlineSwitch:
                    {
                        var count = reader.ReadUInt32();
                        switchTargets = new int[count];
                        for (uint i = 0; i < count; i++)
                            switchTargets[i] = reader.ReadInt32();
                        break;
                    }
            }

            var nextByteOffset = reader.Offset;
            instructions.Add(new DecodedInstruction(
                byteOffset,
                nextByteOffset,
                opCode,
                kind,
                intOp,
                floatOp,
                tokenOp,
                switchTargets));
        }

        return true;
    }

    private static int MapOffset(Dictionary<int, int> offsetToIndex, int byteOffset) =>
        offsetToIndex.TryGetValue(byteOffset, out var idx) ? idx : -1;

    private static (ILOpCode Canonical, long NormalizedInt) NormalizeOpCode(DecodedInstruction instr) =>
        instr.OpCode switch
        {
            ILOpCode.Ldarg_0 => (ILOpCode.Ldarg, 0),
            ILOpCode.Ldarg_1 => (ILOpCode.Ldarg, 1),
            ILOpCode.Ldarg_2 => (ILOpCode.Ldarg, 2),
            ILOpCode.Ldarg_3 => (ILOpCode.Ldarg, 3),
            ILOpCode.Ldarg_s => (ILOpCode.Ldarg, instr.IntOperand),
            ILOpCode.Starg_s => (ILOpCode.Starg, instr.IntOperand),
            ILOpCode.Ldarga_s => (ILOpCode.Ldarga, instr.IntOperand),

            ILOpCode.Ldloc_0 => (ILOpCode.Ldloc, 0),
            ILOpCode.Ldloc_1 => (ILOpCode.Ldloc, 1),
            ILOpCode.Ldloc_2 => (ILOpCode.Ldloc, 2),
            ILOpCode.Ldloc_3 => (ILOpCode.Ldloc, 3),
            ILOpCode.Ldloc_s => (ILOpCode.Ldloc, instr.IntOperand),
            ILOpCode.Stloc_0 => (ILOpCode.Stloc, 0),
            ILOpCode.Stloc_1 => (ILOpCode.Stloc, 1),
            ILOpCode.Stloc_2 => (ILOpCode.Stloc, 2),
            ILOpCode.Stloc_3 => (ILOpCode.Stloc, 3),
            ILOpCode.Stloc_s => (ILOpCode.Stloc, instr.IntOperand),
            ILOpCode.Ldloca_s => (ILOpCode.Ldloca, instr.IntOperand),

            ILOpCode.Ldc_i4_m1 => (ILOpCode.Ldc_i4, -1),
            ILOpCode.Ldc_i4_0 => (ILOpCode.Ldc_i4, 0),
            ILOpCode.Ldc_i4_1 => (ILOpCode.Ldc_i4, 1),
            ILOpCode.Ldc_i4_2 => (ILOpCode.Ldc_i4, 2),
            ILOpCode.Ldc_i4_3 => (ILOpCode.Ldc_i4, 3),
            ILOpCode.Ldc_i4_4 => (ILOpCode.Ldc_i4, 4),
            ILOpCode.Ldc_i4_5 => (ILOpCode.Ldc_i4, 5),
            ILOpCode.Ldc_i4_6 => (ILOpCode.Ldc_i4, 6),
            ILOpCode.Ldc_i4_7 => (ILOpCode.Ldc_i4, 7),
            ILOpCode.Ldc_i4_8 => (ILOpCode.Ldc_i4, 8),
            ILOpCode.Ldc_i4_s => (ILOpCode.Ldc_i4, instr.IntOperand),

            ILOpCode.Br_s => (ILOpCode.Br, 0),
            ILOpCode.Brfalse_s => (ILOpCode.Brfalse, 0),
            ILOpCode.Brtrue_s => (ILOpCode.Brtrue, 0),
            ILOpCode.Beq_s => (ILOpCode.Beq, 0),
            ILOpCode.Bge_s => (ILOpCode.Bge, 0),
            ILOpCode.Bgt_s => (ILOpCode.Bgt, 0),
            ILOpCode.Ble_s => (ILOpCode.Ble, 0),
            ILOpCode.Blt_s => (ILOpCode.Blt, 0),
            ILOpCode.Bne_un_s => (ILOpCode.Bne_un, 0),
            ILOpCode.Bge_un_s => (ILOpCode.Bge_un, 0),
            ILOpCode.Bgt_un_s => (ILOpCode.Bgt_un, 0),
            ILOpCode.Ble_un_s => (ILOpCode.Ble_un, 0),
            ILOpCode.Blt_un_s => (ILOpCode.Blt_un, 0),
            ILOpCode.Leave_s => (ILOpCode.Leave, 0),

            _ => (instr.OpCode, instr.IntOperand)
        };

    private static string ReadUserString(MetadataReader metadata, int token)
    {
        try
        {
            var handle = MetadataTokens.UserStringHandle(token);
            return metadata.GetUserString(handle);
        }
        catch
        {
            return "<invalid-user-string>";
        }
    }

    private static void WriteTypeHandle(
        BinaryWriter writer,
        MetadataReader metadata,
        MetadataModule metadataModule,
        EntityHandle handle,
        GenericContext genericContext)
    {
        try
        {
            var type = metadataModule.ResolveType(handle, genericContext);
            WriteString(writer, SymbolId.ForType(type));
        }
        catch
        {
            WriteString(writer, FallbackHandleName(metadata, handle));
        }
    }

    private static void WriteEntityOrTypeHandle(
        BinaryWriter writer,
        MetadataReader metadata,
        MetadataModule metadataModule,
        EntityHandle handle,
        GenericContext genericContext)
    {
        if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
        {
            WriteTypeHandle(writer, metadata, metadataModule, handle, genericContext);
            return;
        }

        try
        {
            var entity = metadataModule.ResolveEntity(handle, genericContext);
            if (entity is not null)
            {
                WriteString(writer, SymbolId.ForEntity(entity));
                if (entity is IMethod method)
                {
                    if (method.DeclaringType is ParameterizedType pt)
                        WriteString(writer, SymbolId.ForType(pt));
                    if (method.TypeArguments.Count > 0)
                    {
                        writer.Write(method.TypeArguments.Count);
                        foreach (var arg in method.TypeArguments)
                            WriteString(writer, SymbolId.ForType(arg));
                    }
                }
                else if (entity is IField field && field.DeclaringType is ParameterizedType fpt)
                {
                    WriteString(writer, SymbolId.ForType(fpt));
                }
                return;
            }
        }
        catch
        {
        }

        WriteString(writer, FallbackHandleName(metadata, handle));
    }

    private static void WriteStandaloneSignature(
        BinaryWriter writer,
        MetadataReader metadata,
        MetadataModule metadataModule,
        int token,
        GenericContext genericContext)
    {
        try
        {
            var handle = MetadataTokens.StandaloneSignatureHandle(token);
            var sig = metadata.GetStandaloneSignature(handle);
            if (sig.GetKind() == StandaloneSignatureKind.Method)
            {
                var (_, funcPtr) = metadataModule.DecodeMethodSignature(handle, genericContext);
                WriteString(writer, SymbolId.ForType(funcPtr));
                return;
            }
        }
        catch
        {
        }

        WriteString(writer, "<standalone-sig>");
    }

    private static string FallbackHandleName(MetadataReader metadata, EntityHandle handle)
    {
        try
        {
            return handle.Kind switch
            {
                HandleKind.TypeReference => FormatTypeRef(metadata, (TypeReferenceHandle)handle),
                HandleKind.TypeDefinition => FormatTypeDef(metadata, (TypeDefinitionHandle)handle),
                HandleKind.MemberReference => FormatMemberRef(metadata, (MemberReferenceHandle)handle),
                HandleKind.MethodDefinition => FormatMethodDef(metadata, (MethodDefinitionHandle)handle),
                HandleKind.FieldDefinition => FormatFieldDef(metadata, (FieldDefinitionHandle)handle),
                HandleKind.MethodSpecification => FormatMethodSpec(metadata, (MethodSpecificationHandle)handle),
                _ => $"<unresolved:{handle.Kind}>"
            };
        }
        catch
        {
            return $"<unresolved:{handle.Kind}>";
        }
    }

    private static string FormatTypeRef(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var tr = metadata.GetTypeReference(handle);
        var ns = metadata.GetString(tr.Namespace);
        var name = metadata.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return $"{FormatTypeRef(metadata, (TypeReferenceHandle)tr.ResolutionScope)}+{name}";
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    private static string FormatTypeDef(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var td = metadata.GetTypeDefinition(handle);
        var ns = metadata.GetString(td.Namespace);
        var name = metadata.GetString(td.Name);
        var decl = td.GetDeclaringType();
        if (!decl.IsNil)
            return $"{FormatTypeDef(metadata, decl)}+{name}";
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    private static string FormatMemberRef(MetadataReader metadata, MemberReferenceHandle handle)
    {
        var mr = metadata.GetMemberReference(handle);
        var parent = mr.Parent.Kind switch
        {
            HandleKind.TypeReference => FormatTypeRef(metadata, (TypeReferenceHandle)mr.Parent),
            HandleKind.TypeDefinition => FormatTypeDef(metadata, (TypeDefinitionHandle)mr.Parent),
            _ => mr.Parent.Kind.ToString()
        };
        return $"{parent}::{metadata.GetString(mr.Name)}";
    }

    private static string FormatMethodDef(MetadataReader metadata, MethodDefinitionHandle handle)
    {
        var md = metadata.GetMethodDefinition(handle);
        var decl = md.GetDeclaringType();
        var parent = decl.IsNil ? string.Empty : FormatTypeDef(metadata, decl);
        return $"{parent}::{metadata.GetString(md.Name)}";
    }

    private static string FormatFieldDef(MetadataReader metadata, FieldDefinitionHandle handle)
    {
        var fd = metadata.GetFieldDefinition(handle);
        var decl = fd.GetDeclaringType();
        var parent = decl.IsNil ? string.Empty : FormatTypeDef(metadata, decl);
        return $"{parent}::{metadata.GetString(fd.Name)}";
    }

    private static string FormatMethodSpec(MetadataReader metadata, MethodSpecificationHandle handle)
    {
        var ms = metadata.GetMethodSpecification(handle);
        return FallbackHandleName(metadata, ms.Method);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);
        writer.Write(lenBuf);
        writer.Write(bytes);
    }

    internal static OperandKind GetOperandKind(ILOpCode opCode) =>
        opCode switch
        {
            ILOpCode.Ldarg_s or ILOpCode.Ldarga_s or ILOpCode.Starg_s or
            ILOpCode.Ldloc_s or ILOpCode.Ldloca_s or ILOpCode.Stloc_s => OperandKind.ShortInlineVar,

            ILOpCode.Ldc_i4_s or ILOpCode.Unaligned or (ILOpCode)0xFE19 => OperandKind.ShortInlineI,

            ILOpCode.Ldarg or ILOpCode.Ldarga or ILOpCode.Starg or
            ILOpCode.Ldloc or ILOpCode.Ldloca or ILOpCode.Stloc => OperandKind.InlineVar,

            ILOpCode.Ldc_i4 => OperandKind.InlineI,
            ILOpCode.Ldc_i8 => OperandKind.InlineI8,
            ILOpCode.Ldc_r4 => OperandKind.ShortInlineR,
            ILOpCode.Ldc_r8 => OperandKind.InlineR,

            ILOpCode.Br_s or ILOpCode.Brfalse_s or ILOpCode.Brtrue_s or
            ILOpCode.Beq_s or ILOpCode.Bge_s or ILOpCode.Bgt_s or
            ILOpCode.Ble_s or ILOpCode.Blt_s or ILOpCode.Bne_un_s or
            ILOpCode.Bge_un_s or ILOpCode.Bgt_un_s or ILOpCode.Ble_un_s or
            ILOpCode.Blt_un_s or ILOpCode.Leave_s => OperandKind.ShortInlineBrTarget,

            ILOpCode.Br or ILOpCode.Brfalse or ILOpCode.Brtrue or
            ILOpCode.Beq or ILOpCode.Bge or ILOpCode.Bgt or
            ILOpCode.Ble or ILOpCode.Blt or ILOpCode.Bne_un or
            ILOpCode.Bge_un or ILOpCode.Bgt_un or ILOpCode.Ble_un or
            ILOpCode.Blt_un or ILOpCode.Leave => OperandKind.InlineBrTarget,

            ILOpCode.Switch => OperandKind.InlineSwitch,

            ILOpCode.Ldstr => OperandKind.InlineString,
            ILOpCode.Calli => OperandKind.InlineSig,

            ILOpCode.Jmp or ILOpCode.Call or ILOpCode.Callvirt or
            ILOpCode.Newobj or ILOpCode.Ldftn or ILOpCode.Ldvirtftn => OperandKind.InlineMethod,

            ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld or
            ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld => OperandKind.InlineField,

            ILOpCode.Cpobj or ILOpCode.Ldobj or ILOpCode.Castclass or
            ILOpCode.Isinst or ILOpCode.Unbox or ILOpCode.Stobj or
            ILOpCode.Box or ILOpCode.Newarr or ILOpCode.Ldelema or
            ILOpCode.Ldelem or ILOpCode.Stelem or ILOpCode.Unbox_any or
            ILOpCode.Mkrefany or ILOpCode.Initobj or ILOpCode.Constrained or
            ILOpCode.Sizeof => OperandKind.InlineType,

            ILOpCode.Ldtoken => OperandKind.InlineTok,

            _ => OperandKind.InlineNone
        };
}
