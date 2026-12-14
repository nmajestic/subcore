using System.Text.RegularExpressions;
using Subcore.Core.Configuration;

namespace Subcore.Core.Logs;

/// <summary>Removes private details from log text. Use it on every piece of game output before showing it.</summary>
public static partial class LogScrubber
{
    private static readonly Regex Home = new(
        $@"{Regex.Escape(HostEnvironment.Current.Home.TrimEnd('/'))}(?=/)", RegexOptions.Compiled);

    private static readonly Regex MachineName = new(
        $@"(?<![\w.-]){Regex.Escape(Environment.MachineName)}(?![\w-])", RegexOptions.Compiled);

    /// <summary>Replaces home folders, the game's command line, the machine name and Steam ids.</summary>
    public static string Scrub(string text)
    {
        text = MachineName.Replace(Home.Replace(text, "~"), "<machine>");
        text = HomeFolder().Replace(text, "~");
        text = PrivateLine().Replace(text, "$1<hidden>");
        return SteamId().Replace(text, "<steam id>");
    }

    // Also other people's, which are in the source paths of mods built with debug symbols.
    [GeneratedRegex(@"(?<![\w.~])(?:(?:/var)?/home|/Users)/[^/\s:""'<>]+|\b[A-Za-z]:[\\/]Users[\\/][^\\/\n]+")]
    private static partial Regex HomeFolder();

    [GeneratedRegex(@"^(\s*(?:Command|Machine Name):\s*)\S.*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PrivateLine();

    [GeneratedRegex(@"\b7656119\d{10}\b|\bSTEAM_\d:[01]:\d+|\[U:1:\d+\]")]
    private static partial Regex SteamId();
}
