using System.Reflection;

namespace Subcore.Core;

public static class SubcoreVersion
{
    public static string Current { get; } =
        typeof(SubcoreVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
}
