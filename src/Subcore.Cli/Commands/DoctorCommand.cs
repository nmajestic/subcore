using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Commands;

internal static class DoctorCommand
{
    public static Command Create()
    {
        var command = new Command("doctor", "Check AI hosts, Subcore paths, and system prerequisites.");
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));

        var report = DoctorChecker.Run(host, config, overrides);
        var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;

        var lines = new List<string>();
        lines.AddRange(report.Hosts.Select(h => FormatLine(h.Id, h.Status, h.Detail, h.Fix)));
        lines.AddRange(report.Paths.Select(p => FormatLine(p.Name, p.Status, p.Detail, p.Fix)));
        lines.AddRange(report.Prerequisites.Select(p => FormatLine(p.Name, p.Status, p.Detail, p.Fix)));
        if (report.Link is { } linkItem)
            lines.Add(FormatLine(linkItem.Name, linkItem.Status, linkItem.Detail, linkItem.Fix));
        if (report.ModelRouting is { Count: > 0 } modelRouting)
            lines.AddRange(modelRouting.Select(m => FormatLine(m.Name, m.Status, m.Detail, m.Fix)));
        var text = string.Join('\n', lines);

        return Reporter.For(args).Finish(
            text,
            new
            {
                Hosts = report.Hosts.Select(h => new
                {
                    h.Id,
                    h.Name,
                    h.Found,
                    InstallMethod = Snake(h.InstallMethod),
                    Status = Snake(h.Status),
                    h.Registered,
                    h.UpToDate,
                    h.McpOk,
                    h.Path,
                    h.Detail,
                    h.Fix,
                }),
                Paths = report.Paths.Select(p => new
                {
                    p.Name,
                    Status = Snake(p.Status),
                    p.Detail,
                    p.Fix,
                }),
                Prerequisites = report.Prerequisites.Select(p => new
                {
                    p.Name,
                    Status = Snake(p.Status),
                    p.Detail,
                    p.Fix,
                }),
                Link = report.Link is { } link ? new
                {
                    link.Name,
                    Status = Snake(link.Status),
                    link.Detail,
                    link.Fix,
                } : null,
                ModelRouting = (report.ModelRouting ?? []).Select(m => new
                {
                    m.Name,
                    Status = Snake(m.Status),
                    m.Detail,
                    m.Fix,
                }),
            },
            exitCode,
            report.Ok ? null : "One or more doctor checks failed.");
    }

    private static string FormatLine(string name, CheckStatus status, string detail, string? fix) =>
        $"{name,-19}{Snake(status),-10}{detail}" + (fix is null ? string.Empty : $" — fix: {fix}");

    private static string Snake(CheckStatus status) => status switch
    {
        CheckStatus.Ok => "ok",
        CheckStatus.Warn => "warn",
        CheckStatus.Fail => "fail",
        CheckStatus.NotFound => "not_found",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static string Snake(InstallMethod method) => method switch
    {
        InstallMethod.Unknown => "unknown",
        InstallMethod.Official => "official",
        InstallMethod.Aur => "aur",
        InstallMethod.AppImage => "appimage",
        InstallMethod.Tarball => "tarball",
        _ => method.ToString().ToLowerInvariant(),
    };
}
