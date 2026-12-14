using System.Reflection;

namespace Subcore.Core;

public static class SubcoreVersion
{
    /// <summary>The Subcore version, as set in Directory.Build.props.</summary>
    public static string Current { get; } =
        typeof(SubcoreVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
}
