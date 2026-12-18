using System.Reflection;

namespace Subcore.Link;

internal static class HarmonyReflectionBridge
{
    public static Type? FindHarmonyType() => FindLoadedType("HarmonyLib.Harmony");

    public static Type? FindHarmonyMethodType(Type? harmonyType) =>
        harmonyType is not null
            ? harmonyType.Assembly.GetType("HarmonyLib.HarmonyMethod", throwOnError: false)
            : FindLoadedType("HarmonyLib.HarmonyMethod");

    public static (Type? HarmonyType, Type? HarmonyMethodType) FindHarmonyTypes()
    {
        Type? harmonyType = null;
        Type? harmonyMethodType = null;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            harmonyType ??= assembly.GetType("HarmonyLib.Harmony", throwOnError: false);
            harmonyMethodType ??= assembly.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
            if (harmonyType is not null && harmonyMethodType is not null)
                break;
        }

        return (harmonyType, harmonyMethodType);
    }

    public static bool IsHarmonyLoaded()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, "0Harmony", StringComparison.OrdinalIgnoreCase))
                return true;

            if (assembly.GetType("HarmonyLib.Harmony", throwOnError: false) is not null)
                return true;
        }

        return false;
    }

    public static Type? FindLoadedType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType(fullName, throwOnError: false);
            if (type is not null)
                return type;
        }

        return null;
    }

    public static MethodInfo? FindPatchMethod(Type harmonyType, Type harmonyMethodType, int minParams)
    {
        var requiredHarmonyMethodParams = Math.Min(Math.Max(minParams - 1, 0), 4);
        MethodInfo? best = null;

        foreach (var method in harmonyType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!string.Equals(method.Name, "Patch", StringComparison.Ordinal))
                continue;

            var parameters = method.GetParameters();
            if (parameters.Length < minParams || parameters[0].ParameterType != typeof(MethodBase))
                continue;

            var matches = true;
            for (var i = 1; i <= requiredHarmonyMethodParams; i++)
            {
                if (parameters[i].ParameterType != harmonyMethodType)
                {
                    matches = false;
                    break;
                }
            }

            if (matches && (best is null || parameters.Length > best.GetParameters().Length))
                best = method;
        }

        return best;
    }

    public static object? CreateHarmonyMethod(Type harmonyMethodType, MethodInfo method, int? priority = null)
    {
        var hm = Activator.CreateInstance(harmonyMethodType, method);
        if (hm is null || priority is not int priorityValue)
            return hm;

        var priorityField = harmonyMethodType.GetField("priority", BindingFlags.Public | BindingFlags.Instance);
        if (priorityField is not null && priorityField.FieldType == typeof(int))
        {
            priorityField.SetValue(hm, priorityValue);
        }
        else
        {
            var priorityProp = harmonyMethodType.GetProperty("priority", BindingFlags.Public | BindingFlags.Instance);
            if (priorityProp is not null && priorityProp.CanWrite && priorityProp.PropertyType == typeof(int))
                priorityProp.SetValue(hm, priorityValue);
        }

        return hm;
    }

    public static object? GetMemberValue(object instance, string name)
    {
        var type = instance.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (prop is not null)
            return prop.GetValue(instance);

        var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.GetValue(instance);
    }
}
