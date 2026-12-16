using System.Reflection;

namespace Subcore.Cli;

/// <summary>
/// A release build is one file that holds every assembly, and the runtime reads each assembly from that
/// path on first use. Once an update has replaced the file, anything not loaded yet can no longer be found.
/// </summary>
internal static class BundledAssemblies
{
    public static void LoadAll()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([typeof(BundledAssemblies).Assembly]);
        while (pending.TryDequeue(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (!seen.Add(reference.FullName))
                    continue;
                try
                {
                    pending.Enqueue(Assembly.Load(reference));
                }
                catch (Exception e) when (e is IOException or BadImageFormatException)
                {
                    // Some references are optional and not shipped, so nothing can use them after the update either.
                }
            }
        }
    }
}
