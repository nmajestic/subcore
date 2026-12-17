using ICSharpCode.Decompiler.Metadata;

namespace Subcore.Core.Index;

internal static class PeFiles
{
    /// <summary>
    /// Opens an assembly, and closes it again when it is not a valid one. The <see cref="PEFile"/>
    /// constructor that takes a path leaves the file open then, which locks it on Windows.
    /// </summary>
    public static PEFile Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            return new PEFile(path, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
