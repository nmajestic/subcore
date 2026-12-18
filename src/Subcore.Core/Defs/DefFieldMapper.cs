using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Defs;

public sealed class DefFieldMapper : IDisposable
{
    private static readonly string[] BuiltInCustomXmlTypes =
    [
        "T:UnityEngine.Color",
        "T:UnityEngine.Color32",
        "T:UnityEngine.Vector2",
        "T:UnityEngine.Vector3",
        "T:UnityEngine.Vector4",
        "T:UnityEngine.Rect",
        "T:Verse.IntVec2",
        "T:Verse.IntVec3",
        "T:Verse.Rot4",
        "T:Verse.FloatRange",
        "T:Verse.IntRange",
        "T:Verse.ColorInt",
        "T:Verse.CurvePoint",
        "T:Verse.SimpleCurve",
        "T:Verse.CellRect",
        "T:Verse.Pair`2",
        "T:System.Type",
        "T:Verse.TaggedString",
        "T:Verse.XmlContainer",
        "T:RimWorld.QuestGen.SlateRef`1",
        "T:RimWorld.QuestGen.ISlateRef"
    ];

    private static readonly string[] DefaultXmlNamespaces =
    [
        "Verse.",
        "RimWorld.",
        "Verse.AI.",
        "RimWorld.Planet."
    ];

    private static readonly HashSet<string> PrimitiveTypeIds = new(StringComparer.Ordinal)
    {
        "T:System.Boolean",
        "T:System.Byte",
        "T:System.SByte",
        "T:System.Int16",
        "T:System.UInt16",
        "T:System.Int32",
        "T:System.UInt32",
        "T:System.Int64",
        "T:System.UInt64",
        "T:System.Single",
        "T:System.Double",
        "T:System.Decimal",
        "T:System.Char",
        "T:System.String",
        "T:Verse.TaggedString"
    };

    private static readonly HashSet<string> ListTypeIds = new(StringComparer.Ordinal)
    {
        "T:System.Collections.Generic.List`1",
        "T:System.Collections.Generic.HashSet`1",
        "T:System.Collections.Generic.IList`1",
        "T:System.Collections.Generic.ICollection`1",
        "T:System.Collections.Generic.IReadOnlyList`1",
        "T:System.Collections.Generic.IReadOnlyCollection`1",
        "T:System.Collections.Generic.IEnumerable`1"
    };

    private static readonly HashSet<string> DictionaryTypeIds = new(StringComparer.Ordinal)
    {
        "T:System.Collections.Generic.Dictionary`2",
        "T:System.Collections.Generic.IDictionary`2",
        "T:System.Collections.Generic.IReadOnlyDictionary`2"
    };

    private static readonly Dictionary<string, string> WellKnownShortTypeIds = new(StringComparer.Ordinal)
    {
        ["Boolean"] = "T:System.Boolean",
        ["bool"] = "T:System.Boolean",
        ["Byte"] = "T:System.Byte",
        ["byte"] = "T:System.Byte",
        ["SByte"] = "T:System.SByte",
        ["sbyte"] = "T:System.SByte",
        ["Int16"] = "T:System.Int16",
        ["short"] = "T:System.Int16",
        ["UInt16"] = "T:System.UInt16",
        ["ushort"] = "T:System.UInt16",
        ["Int32"] = "T:System.Int32",
        ["int"] = "T:System.Int32",
        ["UInt32"] = "T:System.UInt32",
        ["uint"] = "T:System.UInt32",
        ["Int64"] = "T:System.Int64",
        ["long"] = "T:System.Int64",
        ["UInt64"] = "T:System.UInt64",
        ["ulong"] = "T:System.UInt64",
        ["Single"] = "T:System.Single",
        ["float"] = "T:System.Single",
        ["Double"] = "T:System.Double",
        ["double"] = "T:System.Double",
        ["Decimal"] = "T:System.Decimal",
        ["decimal"] = "T:System.Decimal",
        ["Char"] = "T:System.Char",
        ["char"] = "T:System.Char",
        ["String"] = "T:System.String",
        ["string"] = "T:System.String",
        ["Object"] = "T:System.Object",
        ["object"] = "T:System.Object",
        ["Type"] = "T:System.Type"
    };

    private readonly List<SqliteConnection> _connections = [];
    private readonly HashSet<string> _customXmlTypeIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DefTypeSchema?> _schemaCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeRecord?> _typeCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeRecord?> _typeByFullNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TypeRecord?> _typeByShortNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _enumValuesCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<long, string>> _enumValueNamesCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _assemblyPathCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PEFile?> _peFileCache = new(StringComparer.Ordinal);

    private sealed record TypeRecord(
        string Id,
        string Assembly,
        string Namespace,
        string Name,
        string FullName,
        string Kind,
        bool IsAbstract,
        string? BaseTypeId,
        string? DeclaringTypeId);

    private sealed record MemberFieldRow(
        string Id,
        string Name,
        string? ReturnTypeId,
        string? ReturnTypeName,
        string? SourceFile,
        int? StartLine);

    public DefFieldMapper(SourceIndexHandle handle, bool includeMods = false)
    {
        ArgumentNullException.ThrowIfNull(handle);

        try
        {
            _connections.Add(SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true));

            if (includeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                _connections.Add(SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true));
            }

            LoadCustomXmlTypes();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public DefTypeSchema? ResolveType(string xmlTypeName)
    {
        var typeRecord = FindTypeRecord(xmlTypeName);
        return typeRecord is null ? null : BuildSchema(typeRecord);
    }

    private TypeRecord? FindTypeRecord(string xmlTypeName)
    {
        if (string.IsNullOrWhiteSpace(xmlTypeName))
            return null;

        var trimmed = xmlTypeName.Trim();

        var exactId = trimmed.StartsWith("T:", StringComparison.Ordinal) ? trimmed : "T:" + trimmed;
        var typeRecord = FindTypeById(exactId);

        if (typeRecord is null)
        {
            var plainName = SymbolId.StripPrefix(trimmed);
            typeRecord = FindTypeByFullName(plainName);

            if (typeRecord is null && !plainName.Contains('.', StringComparison.Ordinal))
            {
                foreach (var prefix in DefaultXmlNamespaces)
                {
                    typeRecord = FindTypeByFullName(prefix + plainName);
                    if (typeRecord is not null)
                        break;
                }
            }

            typeRecord ??= FindTypeByShortName(plainName);
        }

        return typeRecord;
    }

    public DefTypeSchema? ResolveByTypeId(string typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
            return null;

        var record = FindTypeById(typeId.Trim());
        return record is null ? null : BuildSchema(record);
    }

    public bool IsDefType(string typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
            return false;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = typeId;
        while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
        {
            if (currentId == "T:Verse.Def")
                return true;

            var record = FindTypeById(currentId);
            if (record is null)
                return false;

            if (record.Name == "Def" &&
                (string.IsNullOrEmpty(record.Namespace) || record.Namespace == "Verse"))
            {
                return true;
            }

            currentId = record.BaseTypeId;
        }

        return false;
    }

    public string? GetRootDefTypeId(string typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
            return null;

        var chain = new List<TypeRecord>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = typeId;
        var foundDefIndex = -1;

        while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
        {
            var record = FindTypeById(currentId);
            if (record is null)
                break;

            chain.Add(record);
            if (record.Id == "T:Verse.Def" ||
                (record.Name == "Def" && (string.IsNullOrEmpty(record.Namespace) || record.Namespace == "Verse")))
            {
                foundDefIndex = chain.Count - 1;
                break;
            }

            currentId = record.BaseTypeId;
        }

        if (foundDefIndex < 0)
            return null;

        if (foundDefIndex == 0)
            return chain[0].Id;

        for (var i = foundDefIndex - 1; i >= 0; i--)
        {
            if (!chain[i].IsAbstract)
                return chain[i].Id;
        }

        return chain[foundDefIndex - 1].Id;
    }

    public bool HasCustomXmlLoader(string typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
            return false;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = typeId;
        while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
        {
            if (_customXmlTypeIds.Contains(currentId))
                return true;

            var record = FindTypeById(currentId);
            if (record is null)
                break;

            currentId = record.BaseTypeId;
        }

        return false;
    }

    public DefFieldInfo? LookupField(string typeId, string xmlFieldName)
    {
        if (string.IsNullOrWhiteSpace(typeId) || string.IsNullOrWhiteSpace(xmlFieldName))
            return null;

        var schema = ResolveByTypeId(typeId);
        if (schema is null)
            return null;

        return schema.FieldLookup.TryGetValue(xmlFieldName.Trim(), out var field) ? field : null;
    }

    public void Dispose()
    {
        foreach (var pe in _peFileCache.Values)
            pe?.Dispose();
        _peFileCache.Clear();

        foreach (var conn in _connections)
            conn.Dispose();
        _connections.Clear();
    }

    private void LoadCustomXmlTypes()
    {
        foreach (var builtIn in BuiltInCustomXmlTypes)
            _customXmlTypeIds.Add(builtIn);

        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT type_id FROM members WHERE name = 'LoadDataFromXmlCustom';";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                _customXmlTypeIds.Add(reader.GetString(0));
        }
    }

    private DefTypeSchema BuildSchema(TypeRecord rootType)
    {
        if (_schemaCache.TryGetValue(rootType.Id, out var cached) && cached is not null)
            return cached;

        var chain = new List<TypeRecord>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = rootType;

        while (current is not null &&
               current.Id != "T:System.Object" &&
               current.Id != "T:System.ValueType" &&
               visited.Add(current.Id))
        {
            chain.Add(current);
            current = string.IsNullOrEmpty(current.BaseTypeId) ? null : FindTypeById(current.BaseTypeId);
        }

        chain.Reverse();

        var ctorDefaults = ExtractCtorDefaultsForChain(chain);
        var orderedFields = new List<DefFieldInfo>();
        var fieldIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var typeInChain in chain)
        {
            var rawFields = QueryInstanceFields(typeInChain.Id)
                .Where(raw => !raw.Name.Contains('<', StringComparison.Ordinal) &&
                              !raw.Name.Contains('>', StringComparison.Ordinal))
                .ToList();
            var attrsByMember = QueryFieldAttributesBatch(rawFields.Select(r => r.Id).ToList());
            foreach (var raw in rawFields)
            {
                var attrInfo = attrsByMember.TryGetValue(raw.Id, out var a)
                    ? a
                    : new FieldAttrInfo([], false, false, false, null);
                var fieldTypeId = raw.ReturnTypeId ?? string.Empty;
                var fieldTypeName = raw.ReturnTypeName ?? SymbolId.ShortTypeName(fieldTypeId);

                var classification = ClassifyFieldType(fieldTypeId, fieldTypeName, typeInChain);

                var defaultValue = attrInfo.DefaultValue;
                if (ctorDefaults.TryGetValue(raw.Name, out var ctorDefault))
                    defaultValue = FormatDefaultValue(ctorDefault, classification.EffectiveTypeId, classification.Kind);

                var location = raw.SourceFile is not null
                    ? (raw.StartLine is not null ? $"{raw.SourceFile}:{raw.StartLine}" : raw.SourceFile)
                    : null;

                var fieldInfo = new DefFieldInfo(
                    raw.Id,
                    raw.Name,
                    typeInChain.FullName,
                    fieldTypeId,
                    fieldTypeName,
                    classification.Kind,
                    classification.ElementTypeId,
                    classification.ElementTypeName,
                    classification.KeyTypeId,
                    classification.KeyTypeName,
                    classification.ElementHasCustomXml,
                    attrInfo.LoadAliases,
                    attrInfo.IsUnsaved,
                    attrInfo.IsNoTranslate,
                    attrInfo.IsMustTranslate,
                    defaultValue,
                    classification.EnumValues,
                    location);

                if (fieldIndexByName.TryGetValue(raw.Name, out var existingIdx))
                {
                    orderedFields[existingIdx] = fieldInfo;
                }
                else
                {
                    fieldIndexByName[raw.Name] = orderedFields.Count;
                    orderedFields.Add(fieldInfo);
                }
            }
        }

        var lookup = new Dictionary<string, DefFieldInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in orderedFields)
            lookup[field.Name] = field;

        foreach (var field in orderedFields)
        {
            foreach (var alias in field.LoadAliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                    lookup.TryAdd(alias, field);
            }
        }

        var isDef = IsDefType(rootType.Id);
        var rootDefTypeId = isDef ? GetRootDefTypeId(rootType.Id) : null;
        var hasCustomXml = HasCustomXmlLoader(rootType.Id);

        var schema = new DefTypeSchema(
            rootType.Id,
            rootType.FullName,
            rootType.Assembly,
            rootType.BaseTypeId,
            isDef,
            rootDefTypeId,
            hasCustomXml,
            orderedFields,
            lookup);

        _schemaCache[rootType.Id] = schema;
        return schema;
    }

    private sealed record FieldClassification(
        XmlFieldKind Kind,
        string EffectiveTypeId,
        string? ElementTypeId,
        string? ElementTypeName,
        string? KeyTypeId,
        string? KeyTypeName,
        bool ElementHasCustomXml,
        IReadOnlyList<string>? EnumValues);

    private FieldClassification ClassifyFieldType(string fieldTypeId, string fieldTypeName, TypeRecord? declaringType = null)
    {
        if (fieldTypeId == "T:System.Nullable`1")
        {
            var innerName = fieldTypeName.EndsWith('?')
                ? fieldTypeName[..^1]
                : ExtractGenericArgs(fieldTypeName).FirstOrDefault() ?? fieldTypeName;
            var innerId = ResolveTypeIdFromName(innerName, declaringType) ?? string.Empty;
            var inner = ClassifyNonNullable(innerId, innerName, declaringType);
            return inner with
            {
                ElementTypeId = string.IsNullOrEmpty(innerId) ? inner.ElementTypeId : innerId,
                ElementTypeName = innerName
            };
        }

        return ClassifyNonNullable(fieldTypeId, fieldTypeName, declaringType);
    }

    private FieldClassification ClassifyNonNullable(string typeId, string typeName, TypeRecord? declaringType = null)
    {
        if (typeId == "T:System.Type")
            return new FieldClassification(XmlFieldKind.TypeRef, typeId, null, null, null, null, false, null);

        if (PrimitiveTypeIds.Contains(typeId))
            return new FieldClassification(XmlFieldKind.Primitive, typeId, null, null, null, null, false, null);

        var typeRecord = string.IsNullOrEmpty(typeId) ? null : FindTypeById(typeId);
        if (typeRecord is not null && typeRecord.Kind == TypeKinds.Enum)
        {
            var enumValues = GetEnumValues(typeId);
            return new FieldClassification(XmlFieldKind.Enum, typeId, null, null, null, null, false, enumValues);
        }

        if (typeName.EndsWith("[]", StringComparison.Ordinal) || typeId.EndsWith("[]", StringComparison.Ordinal))
        {
            var elemName = typeName.EndsWith("[]", StringComparison.Ordinal) ? typeName[..^2] : typeName;
            var elemId = typeId.EndsWith("[]", StringComparison.Ordinal)
                ? typeId[..^2]
                : ResolveTypeIdFromName(elemName, declaringType);
            var elemCustom = elemId is not null && HasCustomXmlLoader(elemId);
            return new FieldClassification(XmlFieldKind.List, typeId, elemId, elemName, null, null, elemCustom, null);
        }

        if (ListTypeIds.Contains(typeId))
        {
            var elemName = ExtractGenericArgs(typeName).FirstOrDefault();
            var elemId = elemName is not null ? ResolveTypeIdFromName(elemName, declaringType) : null;
            var elemCustom = elemId is not null && HasCustomXmlLoader(elemId);
            return new FieldClassification(XmlFieldKind.List, typeId, elemId, elemName, null, null, elemCustom, null);
        }

        if (DictionaryTypeIds.Contains(typeId))
        {
            var args = ExtractGenericArgs(typeName);
            var keyName = args.Count > 0 ? args[0] : null;
            var valName = args.Count > 1 ? args[1] : null;
            var keyId = keyName is not null ? ResolveTypeIdFromName(keyName, declaringType) : null;
            var valId = valName is not null ? ResolveTypeIdFromName(valName, declaringType) : null;
            var valCustom = valId is not null && HasCustomXmlLoader(valId);
            return new FieldClassification(XmlFieldKind.Dictionary, typeId, valId, valName, keyId, keyName, valCustom, null);
        }

        if (!string.IsNullOrEmpty(typeId) && HasCustomXmlLoader(typeId))
            return new FieldClassification(XmlFieldKind.CustomXml, typeId, null, null, null, null, false, null);

        if (!string.IsNullOrEmpty(typeId) && IsDefType(typeId))
            return new FieldClassification(XmlFieldKind.DefRef, typeId, null, null, null, null, false, null);

        if (typeRecord is not null)
            return new FieldClassification(XmlFieldKind.Object, typeId, null, null, null, null, false, null);

        return new FieldClassification(XmlFieldKind.Unknown, typeId, null, null, null, null, false, null);
    }

    private string? ResolveTypeIdFromName(string typeName, TypeRecord? declaringType = null)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return null;

        var trimmed = typeName.Trim();

        if (!trimmed.Contains('.', StringComparison.Ordinal) && declaringType is not null)
        {
            var nestedId = ResolveNestedTypeId(trimmed, declaringType);
            if (nestedId is not null)
                return nestedId;
        }

        if (WellKnownShortTypeIds.TryGetValue(trimmed, out var knownId))
            return knownId;

        return FindTypeRecord(trimmed)?.Id;
    }

    private string? ResolveNestedTypeId(string shortName, TypeRecord declaringType)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<TypeRecord>();
        queue.Enqueue(declaringType);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current.Id) ||
                current.Id is "T:System.Object" or "T:System.ValueType")
            {
                continue;
            }

            var strippedId = SymbolId.StripPrefix(current.Id);
            var candidate = FindTypeById($"T:{strippedId}.{shortName}")
                ?? FindTypeByFullName($"{current.FullName}.{shortName}")
                ?? (string.Equals(strippedId, current.FullName, StringComparison.Ordinal)
                    ? null
                    : FindTypeByFullName($"{strippedId}.{shortName}"));

            if (candidate is not null)
                return candidate.Id;

            if (!string.IsNullOrEmpty(current.DeclaringTypeId))
            {
                var enclosing = FindTypeById(current.DeclaringTypeId);
                if (enclosing is not null)
                    queue.Enqueue(enclosing);
            }

            if (!string.IsNullOrEmpty(current.BaseTypeId))
            {
                var baseType = FindTypeById(current.BaseTypeId);
                if (baseType is not null)
                    queue.Enqueue(baseType);
            }
        }

        return null;
    }

    private static List<string> ExtractGenericArgs(string typeName)
    {
        var openIdx = -1;
        var depth = 0;
        for (var i = 0; i < typeName.Length; i++)
        {
            var ch = typeName[i];
            if (ch is '<' or '{')
            {
                if (depth == 0)
                    openIdx = i;
                depth++;
            }
            else if (ch is '>' or '}')
            {
                depth--;
            }
        }

        if (openIdx < 0)
            return [];

        var closeIdx = typeName.LastIndexOfAny(['>', '}']);
        if (closeIdx <= openIdx)
            return [];

        var inner = typeName[(openIdx + 1)..closeIdx];
        var args = new List<string>();
        var start = 0;
        depth = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch is '<' or '{')
                depth++;
            else if (ch is '>' or '}')
                depth--;
            else if (ch == ',' && depth == 0)
            {
                args.Add(inner[start..i].Trim());
                start = i + 1;
            }
        }

        var last = inner[start..].Trim();
        if (last.Length > 0)
            args.Add(last);

        return args;
    }

    private enum CtorValueKind
    {
        Computed,
        Int,
        Long,
        Float,
        Double,
        String,
        Null
    }

    private readonly record struct CtorDefaultValue(
        CtorValueKind Kind,
        long IntVal = 0,
        double FloatVal = 0,
        string? StrVal = null);

    private Dictionary<string, CtorDefaultValue> ExtractCtorDefaultsForChain(List<TypeRecord> chain)
    {
        var result = new Dictionary<string, CtorDefaultValue>(StringComparer.Ordinal);

        foreach (var type in chain)
        {
            var ctorToken = QueryParameterlessCtorToken(type.Id);
            if (ctorToken is null)
                continue;

            var peFile = GetAssemblyPeFile(type.Assembly);
            if (peFile is null)
                continue;

            MethodDefinitionHandle methodHandle;
            try
            {
                var handle = MetadataTokens.EntityHandle(ctorToken.Value);
                if (handle.Kind != HandleKind.MethodDefinition)
                    continue;
                methodHandle = (MethodDefinitionHandle)handle;
            }
            catch
            {
                continue;
            }

            if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out _, out var instructions, out _))
                continue;

            for (var i = 0; i < instructions.Count; i++)
            {
                var instr = instructions[i];
                if (instr.OpCode != ILOpCode.Stfld)
                    continue;

                var fieldName = ResolveFieldNameFromToken(peFile.Metadata, instr.TokenOperand);
                if (fieldName is null)
                    continue;

                if (TryExtractConstantBeforeStfld(peFile.Metadata, instructions, i, out var constant))
                {
                    result[fieldName] = constant;
                }
                else
                {
                    result[fieldName] = new CtorDefaultValue(CtorValueKind.Computed);
                }
            }
        }

        return result;
    }

    private static bool TryExtractConstantBeforeStfld(
        MetadataReader metadata,
        List<IlBodyHasher.DecodedInstruction> instructions,
        int stfldIndex,
        out CtorDefaultValue value)
    {
        value = default;
        if (stfldIndex < 2)
            return false;

        var valIdx = stfldIndex - 1;
        if (IsNumericConversion(instructions[valIdx].OpCode))
        {
            valIdx--;
            if (valIdx < 1)
                return false;
        }

        var ldargIdx = valIdx - 1;
        if (!IsLdarg0(instructions[ldargIdx]))
            return false;

        var valInstr = instructions[valIdx];
        switch (valInstr.OpCode)
        {
            case ILOpCode.Ldc_i4_m1:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: -1);
                return true;
            case ILOpCode.Ldc_i4_0:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 0);
                return true;
            case ILOpCode.Ldc_i4_1:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 1);
                return true;
            case ILOpCode.Ldc_i4_2:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 2);
                return true;
            case ILOpCode.Ldc_i4_3:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 3);
                return true;
            case ILOpCode.Ldc_i4_4:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 4);
                return true;
            case ILOpCode.Ldc_i4_5:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 5);
                return true;
            case ILOpCode.Ldc_i4_6:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 6);
                return true;
            case ILOpCode.Ldc_i4_7:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 7);
                return true;
            case ILOpCode.Ldc_i4_8:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: 8);
                return true;
            case ILOpCode.Ldc_i4_s:
            case ILOpCode.Ldc_i4:
                value = new CtorDefaultValue(CtorValueKind.Int, IntVal: valInstr.IntOperand);
                return true;
            case ILOpCode.Ldc_i8:
                value = new CtorDefaultValue(CtorValueKind.Long, IntVal: valInstr.IntOperand);
                return true;
            case ILOpCode.Ldc_r4:
                value = new CtorDefaultValue(CtorValueKind.Float, FloatVal: valInstr.FloatOperand);
                return true;
            case ILOpCode.Ldc_r8:
                value = new CtorDefaultValue(CtorValueKind.Double, FloatVal: valInstr.FloatOperand);
                return true;
            case ILOpCode.Ldstr:
                try
                {
                    var str = metadata.GetUserString(MetadataTokens.UserStringHandle(valInstr.TokenOperand));
                    value = new CtorDefaultValue(CtorValueKind.String, StrVal: str);
                    return true;
                }
                catch
                {
                    return false;
                }
            case ILOpCode.Ldnull:
                value = new CtorDefaultValue(CtorValueKind.Null);
                return true;
            default:
                return false;
        }
    }

    private static bool IsLdarg0(IlBodyHasher.DecodedInstruction instr) =>
        instr.OpCode == ILOpCode.Ldarg_0 ||
        (instr.OpCode is ILOpCode.Ldarg_s or ILOpCode.Ldarg && instr.IntOperand == 0);

    private static bool IsNumericConversion(ILOpCode opCode) =>
        opCode is ILOpCode.Conv_i1 or ILOpCode.Conv_i2 or ILOpCode.Conv_i4 or ILOpCode.Conv_i8
            or ILOpCode.Conv_u1 or ILOpCode.Conv_u2 or ILOpCode.Conv_u4 or ILOpCode.Conv_u8
            or ILOpCode.Conv_r4 or ILOpCode.Conv_r8 or ILOpCode.Conv_r_un;

    private static string? ResolveFieldNameFromToken(MetadataReader metadata, int token)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            return handle.Kind switch
            {
                HandleKind.FieldDefinition => metadata.GetString(metadata.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
                HandleKind.MemberReference => metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)handle).Name),
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private string FormatDefaultValue(CtorDefaultValue value, string effectiveTypeId, XmlFieldKind kind)
    {
        switch (value.Kind)
        {
            case CtorValueKind.Computed:
                return "computed / see .ctor";
            case CtorValueKind.Null:
                return "null";
            case CtorValueKind.String:
                return $"\"{value.StrVal}\"";
            case CtorValueKind.Float:
                return ((float)value.FloatVal).ToString(CultureInfo.InvariantCulture);
            case CtorValueKind.Double:
                return value.FloatVal.ToString(CultureInfo.InvariantCulture);
            case CtorValueKind.Long:
                return value.IntVal.ToString(CultureInfo.InvariantCulture);
            case CtorValueKind.Int:
                if (effectiveTypeId == "T:System.Boolean")
                    return value.IntVal != 0 ? "true" : "false";
                if (kind == XmlFieldKind.Enum &&
                    TryGetEnumValueName(effectiveTypeId, value.IntVal, out var enumName))
                {
                    return enumName;
                }
                return value.IntVal.ToString(CultureInfo.InvariantCulture);
            default:
                return "computed / see .ctor";
        }
    }

    private bool TryGetEnumValueName(string enumTypeId, long numericValue, out string name)
    {
        if (!_enumValueNamesCache.TryGetValue(enumTypeId, out var map))
        {
            map = LoadEnumValueMap(enumTypeId);
            _enumValueNamesCache[enumTypeId] = map;
        }

        return map.TryGetValue(numericValue, out name!);
    }

    private Dictionary<long, string> LoadEnumValueMap(string enumTypeId)
    {
        var map = new Dictionary<long, string>();
        var enumType = FindTypeById(enumTypeId);
        if (enumType is null)
            return map;

        var peFile = GetAssemblyPeFile(enumType.Assembly);
        if (peFile is null)
            return map;

        var metadata = peFile.Metadata;
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT name, metadata_token
                FROM members
                WHERE type_id = $tid AND kind = 'field' AND is_static = 1 AND name != 'value__';
                """;
            cmd.Parameters.AddWithValue("$tid", enumTypeId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var fieldName = reader.GetString(0);
                var token = reader.GetInt32(1);
                try
                {
                    var handle = MetadataTokens.EntityHandle(token);
                    if (handle.Kind != HandleKind.FieldDefinition)
                        continue;

                    var fieldDef = metadata.GetFieldDefinition((FieldDefinitionHandle)handle);
                    var constHandle = fieldDef.GetDefaultValue();
                    if (constHandle.IsNil)
                        continue;

                    var constant = metadata.GetConstant(constHandle);
                    var blob = metadata.GetBlobReader(constant.Value);
                    long val = constant.TypeCode switch
                    {
                        ConstantTypeCode.SByte => blob.ReadSByte(),
                        ConstantTypeCode.Byte => blob.ReadByte(),
                        ConstantTypeCode.Int16 => blob.ReadInt16(),
                        ConstantTypeCode.UInt16 => blob.ReadUInt16(),
                        ConstantTypeCode.Int32 => blob.ReadInt32(),
                        ConstantTypeCode.UInt32 => blob.ReadUInt32(),
                        ConstantTypeCode.Int64 => blob.ReadInt64(),
                        ConstantTypeCode.UInt64 => unchecked((long)blob.ReadUInt64()),
                        _ => 0
                    };

                    map.TryAdd(val, fieldName);
                }
                catch
                {
                }
            }

            if (map.Count > 0)
                break;
        }

        return map;
    }

    private TypeRecord? FindTypeById(string typeId)
    {
        if (_typeCache.TryGetValue(typeId, out var cached))
            return cached;

        TypeRecord? found = null;
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, assembly, namespace, name, full_name, kind, is_abstract, base_type_id, declaring_type_id
                FROM types
                WHERE id = $id
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", typeId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                found = ReadTypeRecord(reader);
                break;
            }
        }

        _typeCache[typeId] = found;
        return found;
    }

    private TypeRecord? FindTypeByFullName(string fullName)
    {
        if (_typeByFullNameCache.TryGetValue(fullName, out var cached))
            return cached;

        TypeRecord? found = null;
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, assembly, namespace, name, full_name, kind, is_abstract, base_type_id, declaring_type_id
                FROM types
                WHERE full_name = $full_name COLLATE NOCASE
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$full_name", fullName);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                found = ReadTypeRecord(reader);
                _typeCache.TryAdd(found.Id, found);
                break;
            }
        }

        _typeByFullNameCache[fullName] = found;
        return found;
    }

    private TypeRecord? FindTypeByShortName(string name)
    {
        if (_typeByShortNameCache.TryGetValue(name, out var cached))
            return cached;

        var candidates = new List<TypeRecord>();
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, assembly, namespace, name, full_name, kind, is_abstract, base_type_id, declaring_type_id
                FROM types
                WHERE name = $name COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$name", name);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var record = ReadTypeRecord(reader);
                _typeCache.TryAdd(record.Id, record);
                candidates.Add(record);
            }
        }

        var found = candidates.Count == 0
            ? null
            : candidates
                .OrderBy(c => NamespaceRank(c.Namespace))
                .ThenBy(c => c.FullName, StringComparer.Ordinal)
                .First();
        _typeByShortNameCache[name] = found;
        return found;
    }

    private static int NamespaceRank(string ns) =>
        ns switch
        {
            "Verse" => 0,
            "RimWorld" => 1,
            "Verse.AI" => 2,
            "RimWorld.Planet" => 3,
            _ when ns.StartsWith("Verse.", StringComparison.Ordinal) => 4,
            _ when ns.StartsWith("RimWorld.", StringComparison.Ordinal) => 5,
            _ => 6
        };

    private static TypeRecord ReadTypeRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6) != 0,
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8));

    private List<MemberFieldRow> QueryInstanceFields(string typeId)
    {
        var list = new List<MemberFieldRow>();
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, return_type_id, return_type_name, source_file, start_line
                FROM members
                WHERE type_id = $tid AND kind = 'field' AND is_static = 0
                ORDER BY metadata_token;
                """;
            cmd.Parameters.AddWithValue("$tid", typeId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new MemberFieldRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5)));
            }

            if (list.Count > 0)
                break;
        }

        return list;
    }

    private IReadOnlyList<string> GetEnumValues(string enumTypeId)
    {
        if (_enumValuesCache.TryGetValue(enumTypeId, out var cached))
            return cached;

        var values = new List<string>();
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT name
                FROM members
                WHERE type_id = $tid AND kind = 'field' AND is_static = 1 AND name != 'value__'
                ORDER BY metadata_token;
                """;
            cmd.Parameters.AddWithValue("$tid", enumTypeId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                values.Add(reader.GetString(0));

            if (values.Count > 0)
                break;
        }

        _enumValuesCache[enumTypeId] = values;
        return values;
    }

    private sealed record FieldAttrInfo(
        IReadOnlyList<string> LoadAliases,
        bool IsUnsaved,
        bool IsNoTranslate,
        bool IsMustTranslate,
        string? DefaultValue);

    private Dictionary<string, FieldAttrInfo> QueryFieldAttributesBatch(IReadOnlyList<string> memberIds)
    {
        var result = new Dictionary<string, FieldAttrInfo>(StringComparer.Ordinal);
        if (memberIds.Count == 0)
            return result;

        var builders = new Dictionary<string, (List<string> Aliases, bool IsUnsaved, bool IsNoTranslate, bool IsMustTranslate, string? DefaultValue)>(StringComparer.Ordinal);
        const int batchSize = 500;

        foreach (var conn in _connections)
        {
            for (var offset = 0; offset < memberIds.Count; offset += batchSize)
            {
                var count = Math.Min(batchSize, memberIds.Count - offset);
                using var cmd = conn.CreateCommand();
                var placeholders = new string[count];
                for (var i = 0; i < count; i++)
                {
                    var name = $"$m{i}";
                    placeholders[i] = name;
                    cmd.Parameters.AddWithValue(name, memberIds[offset + i]);
                }

                cmd.CommandText = $"""
                    SELECT target_id, attribute_type_id, arguments_json
                    FROM attributes
                    WHERE target_id IN ({string.Join(", ", placeholders)});
                    """;

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var targetId = reader.GetString(0);
                    var attrTypeId = reader.GetString(1);
                    var argsJson = reader.GetString(2);

                    if (!builders.TryGetValue(targetId, out var state))
                        state = ([], false, false, false, null);

                    switch (attrTypeId)
                    {
                        case "T:Verse.LoadAliasAttribute":
                            ExtractStringArguments(argsJson, state.Aliases);
                            break;
                        case "T:Verse.UnsavedAttribute":
                            state.IsUnsaved = true;
                            break;
                        case "T:Verse.NoTranslateAttribute":
                            state.IsNoTranslate = true;
                            break;
                        case "T:Verse.MustTranslateAttribute":
                            state.IsMustTranslate = true;
                            break;
                        case "T:System.ComponentModel.DefaultValueAttribute":
                            state.DefaultValue ??= ExtractFirstDefaultAttributeValue(argsJson);
                            break;
                    }

                    builders[targetId] = state;
                }
            }
        }

        foreach (var (targetId, state) in builders)
            result[targetId] = new FieldAttrInfo(state.Aliases, state.IsUnsaved, state.IsNoTranslate, state.IsMustTranslate, state.DefaultValue);

        return result;
    }

    private static void ExtractStringArguments(string argsJson, List<string> target)
    {
        if (string.IsNullOrWhiteSpace(argsJson) || argsJson == "{}")
            return;

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty("fixed", out var fixedArr) &&
                fixedArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var elem in fixedArr.EnumerateArray())
                {
                    if (elem.ValueKind == JsonValueKind.String)
                    {
                        var val = elem.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            target.Add(val);
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static string? ExtractFirstDefaultAttributeValue(string argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson) || argsJson == "{}")
            return null;

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty("fixed", out var fixedArr) &&
                fixedArr.ValueKind == JsonValueKind.Array &&
                fixedArr.GetArrayLength() > 0)
            {
                var first = fixedArr[0];
                return first.ValueKind switch
                {
                    JsonValueKind.String => $"\"{first.GetString()}\"",
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => first.GetRawText(),
                    JsonValueKind.Null => "null",
                    _ => null
                };
            }
        }
        catch
        {
        }

        return null;
    }

    private int? QueryParameterlessCtorToken(string typeId)
    {
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT metadata_token
                FROM members
                WHERE type_id = $tid AND kind = 'constructor' AND name = '.ctor' AND signature = '.ctor()'
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$tid", typeId);
            var scalar = cmd.ExecuteScalar();
            if (scalar is not null && scalar != DBNull.Value)
                return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        }

        return null;
    }

    private PEFile? GetAssemblyPeFile(string assemblyName)
    {
        if (_peFileCache.TryGetValue(assemblyName, out var cached))
            return cached;

        var path = FindAssemblyPath(assemblyName);
        PEFile? peFile = null;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                peFile = PeFiles.Open(path);
            }
            catch
            {
                peFile = null;
            }
        }

        _peFileCache[assemblyName] = peFile;
        return peFile;
    }

    private string? FindAssemblyPath(string assemblyName)
    {
        if (_assemblyPathCache.TryGetValue(assemblyName, out var cached))
            return cached;

        string? path = null;
        foreach (var conn in _connections)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT path FROM assemblies WHERE name = $name LIMIT 1;";
            cmd.Parameters.AddWithValue("$name", assemblyName);
            path = cmd.ExecuteScalar() as string;
            if (!string.IsNullOrWhiteSpace(path))
                break;
        }

        _assemblyPathCache[assemblyName] = path;
        return path;
    }
}
