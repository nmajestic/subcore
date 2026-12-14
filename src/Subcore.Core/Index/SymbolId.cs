using System.Text;
using ICSharpCode.Decompiler.Documentation;
using ICSharpCode.Decompiler.TypeSystem;

namespace Subcore.Core.Index;

/// <summary>
/// Canonical cross-build stable symbol IDs based on C# XML DocIDs.
/// </summary>
public static class SymbolId
{
    /// <summary>Returns the canonical XML DocID for an entity (type, method, field, property, or event).</summary>
    public static string ForEntity(IEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!entity.MetadataToken.IsNil)
        {
            try
            {
                return IdStringProvider.GetIdString(entity);
            }
            catch (NotSupportedException)
            {
                // Fall through to deterministic synthetic DocID formatting (e.g. methods with function-pointer params).
            }
        }

        return FormatSyntheticEntityId(entity);
    }

    private static string FormatSyntheticEntityId(IEntity entity) =>
        entity switch
        {
            IType type => ForType(type),
            IMethod method => FormatSyntheticMethodId(method),
            IField field => $"F:{DeclaringPrefix(field)}{field.Name}",
            IProperty prop =>
                $"P:{DeclaringPrefix(prop)}{prop.Name}{(prop.Parameters.Count > 0 ? $"({string.Join(",", prop.Parameters.Select(p => FormatTypeBody(p.Type)))})" : "")}",
            IEvent ev => $"E:{DeclaringPrefix(ev)}{ev.Name}",
            _ => $"T:{entity.FullName}"
        };

    private static string FormatSyntheticMethodId(IMethod method)
    {
        var declaring = DeclaringPrefix(method);
        var name = method.Name.Replace('.', '#');
        var arity = method.TypeParameters.Count > 0 ? $"``{method.TypeParameters.Count}" : string.Empty;
        var parms = method.Parameters.Count > 0
            ? $"({string.Join(",", method.Parameters.Select(p => FormatTypeBody(p.Type)))})"
            : string.Empty;
        return $"M:{declaring}{name}{arity}{parms}";
    }

    private static string DeclaringPrefix(IMember member) =>
        member.DeclaringType is not null ? FormatTypeBody(member.DeclaringType) + "." : string.Empty;

    /// <summary>Returns the canonical XML DocID for a type.</summary>
    public static string ForType(IType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return "T:" + FormatTypeBody(type);
    }

    private static string FormatTypeBody(IType type)
    {
        if (type is IEntity entity && !entity.MetadataToken.IsNil)
        {
            try
            {
                return StripPrefix(IdStringProvider.GetIdString(entity));
            }
            catch (NotSupportedException)
            {
                // Fall through to deterministic formatting.
            }
        }

        return type switch
        {
            ParameterizedType pt =>
                $"{FormatTypeBody(pt.GenericType)}{{{string.Join(",", pt.TypeArguments.Select(FormatTypeBody))}}}",
            ArrayType at =>
                at.Dimensions <= 1
                    ? $"{FormatTypeBody(at.ElementType)}[]"
                    : $"{FormatTypeBody(at.ElementType)}[{new string(',', at.Dimensions - 1)}]",
            PointerType ptr => $"{FormatTypeBody(ptr.ElementType)}*",
            ByReferenceType byRef => $"{FormatTypeBody(byRef.ElementType)}@",
            FunctionPointerType fp =>
                $"fnptr({string.Join(",", fp.ParameterTypes.Select(FormatTypeBody))}=>{FormatTypeBody(fp.ReturnType)})",
            ITypeParameter tp => tp.OwnerType == SymbolKind.Method ? $"``{tp.Index}" : $"`{tp.Index}",
            _ => type.ReflectionName
        };
    }

    /// <summary>Returns true when <paramref name="value"/> has a canonical DocID kind prefix.</summary>
    public static bool IsCanonicalId(string? value) =>
        value is { Length: >= 2 } &&
        value[1] == ':' &&
        value[0] is 'T' or 'M' or 'F' or 'P' or 'E';

    /// <summary>Strips a leading 2-character DocID prefix such as <c>M:</c> or <c>T:</c> when present.</summary>
    public static string StripPrefix(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return IsCanonicalId(id) ? id[2..] : id;
    }

    /// <summary>
    /// Extracts a short, readable type name without namespaces for signatures,
    /// e.g. <c>System.Nullable{Verse.DamageInfo}</c> -> <c>DamageInfo?</c> or <c>Verse.Pawn</c> -> <c>Pawn</c>.
    /// </summary>
    public static string ShortTypeName(string fullTypeName)
    {
        if (string.IsNullOrWhiteSpace(fullTypeName))
            return fullTypeName ?? string.Empty;

        var trimmed = fullTypeName.Trim();
        if (trimmed.StartsWith("T:", StringComparison.Ordinal))
            trimmed = trimmed[2..];

        return FormatShortType(trimmed);
    }

    private static string FormatShortType(string typeName)
    {
        // Preserve trailing array / ref / pointer modifiers.
        var suffix = string.Empty;
        while (typeName.Length > 0)
        {
            if (typeName.EndsWith("[]", StringComparison.Ordinal))
            {
                suffix = "[]" + suffix;
                typeName = typeName[..^2];
            }
            else if (typeName[^1] is '@' or '&' or '*')
            {
                suffix = typeName[^1] + suffix;
                typeName = typeName[..^1];
            }
            else
            {
                break;
            }
        }

        var openIdx = IndexOfTopLevel(typeName, '{');
        var closeChar = '}';
        if (openIdx < 0)
        {
            openIdx = IndexOfTopLevel(typeName, '<');
            closeChar = '>';
        }

        if (openIdx >= 0 && typeName.EndsWith(closeChar))
        {
            var outer = typeName[..openIdx];
            var inner = typeName[(openIdx + 1)..^1];
            var args = SplitTopLevelArgs(inner);

            var shortOuter = SimpleSegment(StripArity(outer));
            if (shortOuter == "Nullable" && args.Count == 1)
                return $"{FormatShortType(args[0])}?{suffix}";

            var formattedArgs = args.Select(FormatShortType);
            return $"{shortOuter}<{string.Join(", ", formattedArgs)}>{suffix}";
        }

        return SimpleSegment(typeName) + suffix;
    }

    private static string SimpleSegment(string name)
    {
        var lastSep = name.LastIndexOfAny(['.', '+', '/']);
        return lastSep >= 0 ? name[(lastSep + 1)..] : name;
    }

    private static string StripArity(string name)
    {
        var tick = name.LastIndexOf('`');
        if (tick > 0 && tick < name.Length - 1 && name[(tick + 1)..].All(char.IsDigit))
            return name[..tick];
        return name;
    }

    private static int IndexOfTopLevel(string text, char target)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == target && depth == 0)
                return i;
            if (ch is '{' or '<')
                depth++;
            else if (ch is '}' or '>')
                depth--;
        }
        return -1;
    }

    private static List<string> SplitTopLevelArgs(string text)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var depth = 0;

        foreach (var ch in text)
        {
            if (ch is '{' or '<')
            {
                depth++;
                current.Append(ch);
            }
            else if (ch is '}' or '>')
            {
                depth--;
                current.Append(ch);
            }
            else if (ch == ',' && depth == 0)
            {
                args.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            args.Add(current.ToString().Trim());

        return args;
    }
}
