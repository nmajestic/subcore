namespace Subcore.Core;

internal static class TextHelpers
{
    public static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
