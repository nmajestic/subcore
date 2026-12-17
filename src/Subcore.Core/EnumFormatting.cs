using System.Text.Json;
using Subcore.Core.Hosts;

namespace Subcore.Core;

internal static class EnumFormatting
{
    public static string Snake(Enum value) => value switch
    {
        InstallMethod.AppImage => "appimage",
        _ => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()),
    };
}
