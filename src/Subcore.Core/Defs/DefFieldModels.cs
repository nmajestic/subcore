namespace Subcore.Core.Defs;

public enum XmlFieldKind
{
    Primitive,
    Enum,
    DefRef,
    Object,
    List,
    Dictionary,
    CustomXml,
    TypeRef,
    Unknown,
}

public sealed record DefFieldInfo(
    string MemberId,
    string Name,
    string DeclaringTypeFullName,
    string FieldTypeId,
    string FieldTypeName,
    XmlFieldKind Kind,
    string? ElementTypeId,
    string? ElementTypeName,
    string? KeyTypeId,
    string? KeyTypeName,
    bool ElementHasCustomXml,
    IReadOnlyList<string> LoadAliases,
    bool IsUnsaved,
    bool IsNoTranslate,
    bool IsMustTranslate,
    string? DefaultValue,
    IReadOnlyList<string>? EnumValues,
    string? Location);

public sealed record DefTypeSchema(
    string TypeId,
    string FullName,
    string Assembly,
    string? BaseTypeId,
    bool IsDefSubclass,
    string? RootDefTypeId,
    bool HasCustomXmlLoader,
    IReadOnlyList<DefFieldInfo> Fields,
    IReadOnlyDictionary<string, DefFieldInfo> FieldLookup);
