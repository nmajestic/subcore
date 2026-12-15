using System.CommandLine;
using System.CommandLine.Parsing;
using Subcore.Core.Configuration;
using Subcore.Core.Link;

namespace Subcore.Cli.Commands;

/// <summary><c>subcore capture</c> commands for capturing visual PNGs from a running RimWorld 1.7 test game.</summary>
public static class CaptureCommand
{
    private const int DefaultTimeoutSeconds = 30;
    private const int DefaultDefSize = 256;

    public static Command Create()
    {
        var profileOpt = new Option<string?>("--profile")
        {
            Description = "The test setup to use when connecting to an active game.",
            HelpName = "name",
            Recursive = true,
        };
        var socketOpt = new Option<string?>("--socket")
        {
            Description = "Path to a Subcore Link Unix socket.",
            HelpName = "path",
            Recursive = true,
        };
        var timeoutOpt = new Option<int>("--timeout")
        {
            Description = "RPC timeout in seconds.",
            HelpName = "seconds",
            DefaultValueFactory = _ => DefaultTimeoutSeconds,
            Recursive = true,
        };
        timeoutOpt.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, out var seconds) && seconds <= 0)
                result.AddError("--timeout must be more than 0 seconds.");
        });

        var command = new Command("capture", "Capture visual PNGs from a running RimWorld 1.7 test game through Subcore Link.")
        {
            profileOpt,
            socketOpt,
            timeoutOpt,
        };

        command.Subcommands.Add(CreateWindows(profileOpt, socketOpt, timeoutOpt));
        command.Subcommands.Add(CreateScreen(profileOpt, socketOpt, timeoutOpt));
        command.Subcommands.Add(CreateWindow(profileOpt, socketOpt, timeoutOpt));
        command.Subcommands.Add(CreateDef(profileOpt, socketOpt, timeoutOpt));
        command.Subcommands.Add(CreateMap(profileOpt, socketOpt, timeoutOpt));

        return command;
    }

    private static Command CreateWindows(
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt)
    {
        var sub = new Command("windows", "List open RimWorld windows.");
        sub.SetAction(args => Run(args, profileOpt, socketOpt, timeoutOpt, async (client, service, reporter, ct) =>
        {
            var windows = await service.ListWindowsAsync(client, ct).ConfigureAwait(false);
            var text = windows.Count == 0
                ? "No open windows."
                : string.Join('\n', windows.Select(w =>
                    $"[{w.Index}] {w.Type} ({w.PixelWidth}x{w.PixelHeight} at {w.PixelX},{w.PixelY})"));

            return reporter.Finish(text, new { Windows = windows });
        }));
        return sub;
    }

    private static Command CreateScreen(
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt)
    {
        var outOpt = OutOption();
        var maxWidthOpt = MaxWidthOption();
        var sub = new Command("screen", "Capture the full game screen to PNG.") { outOpt, maxWidthOpt };

        sub.SetAction(args => Run(args, profileOpt, socketOpt, timeoutOpt, async (client, service, reporter, ct) =>
        {
            var result = await service.CaptureScreenAsync(
                client,
                outputPath: args.GetValue(outOpt),
                maxWidth: args.GetValue(maxWidthOpt),
                includeBase64: false,
                ct: ct).ConfigureAwait(false);

            return ReportCapture(reporter, result);
        }));
        return sub;
    }

    private static Command CreateWindow(
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt)
    {
        var windowArg = new Argument<string?>("window")
        {
            Description = "Window type or name to capture (defaults to the topmost window).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var outOpt = OutOption();
        var maxWidthOpt = MaxWidthOption();
        var sub = new Command("window", "Capture an open RimWorld window to PNG.") { windowArg, outOpt, maxWidthOpt };

        sub.SetAction(args => Run(args, profileOpt, socketOpt, timeoutOpt, async (client, service, reporter, ct) =>
        {
            var result = await service.CaptureWindowAsync(
                client,
                window: args.GetValue(windowArg),
                outputPath: args.GetValue(outOpt),
                maxWidth: args.GetValue(maxWidthOpt),
                includeBase64: false,
                ct: ct).ConfigureAwait(false);

            return ReportCapture(reporter, result);
        }));
        return sub;
    }

    private static Command CreateDef(
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt)
    {
        var defArg = new Argument<string>("defName")
        {
            Description = "The ThingDef or PawnKindDef defName to render.",
        };
        var rotationOpt = new Option<string?>("--rotation")
        {
            Description = "Cardinal rotation to render (south, north, east, west).",
            HelpName = "dir",
        };
        rotationOpt.AcceptOnlyFromAmong("south", "north", "east", "west");

        var allRotationsOpt = new Option<bool>("--all-rotations")
        {
            Description = "Render all four cardinal rotations.",
        };
        var sizeOpt = new Option<int>("--size")
        {
            Description = "Output image size in pixels.",
            HelpName = "n",
            DefaultValueFactory = _ => DefaultDefSize,
        };
        var outOpt = OutOption();

        var sub = new Command("def", "Render a ThingDef or PawnKindDef to PNG.")
        {
            defArg,
            rotationOpt,
            allRotationsOpt,
            sizeOpt,
            outOpt,
        };

        sub.SetAction(args => Run(args, profileOpt, socketOpt, timeoutOpt, async (client, service, reporter, ct) =>
        {
            var result = await service.CaptureDefAsync(
                client,
                defName: args.GetValue(defArg) ?? string.Empty,
                rotation: args.GetValue(rotationOpt),
                allRotations: args.GetValue(allRotationsOpt),
                size: args.GetValue(sizeOpt),
                outputPath: args.GetValue(outOpt),
                includeBase64: false,
                ct: ct).ConfigureAwait(false);

            return ReportCapture(reporter, result);
        }));
        return sub;
    }

    private static Command CreateMap(
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt)
    {
        var xOpt = new Option<int?>("--x") { Description = "Map cell X coordinate to center on.", HelpName = "x" };
        var zOpt = new Option<int?>("--z") { Description = "Map cell Z coordinate to center on.", HelpName = "z" };
        var zoomOpt = new Option<float?>("--zoom") { Description = "Camera zoom level.", HelpName = "f" };
        var outOpt = OutOption();
        var maxWidthOpt = MaxWidthOption();

        var sub = new Command("map", "Capture the current map view to PNG.")
        {
            xOpt,
            zOpt,
            zoomOpt,
            outOpt,
            maxWidthOpt,
        };

        sub.SetAction(args => Run(args, profileOpt, socketOpt, timeoutOpt, async (client, service, reporter, ct) =>
        {
            var result = await service.CaptureMapAsync(
                client,
                x: args.GetValue(xOpt),
                z: args.GetValue(zOpt),
                zoom: args.GetValue(zoomOpt),
                outputPath: args.GetValue(outOpt),
                maxWidth: args.GetValue(maxWidthOpt),
                includeBase64: false,
                ct: ct).ConfigureAwait(false);

            return ReportCapture(reporter, result);
        }));
        return sub;
    }

    private static Option<string?> OutOption() => new("--out")
    {
        Description = "Output PNG file path.",
        HelpName = "path",
    };

    private static Option<int> MaxWidthOption() => new("--max-width")
    {
        Description = "Maximum output image width in pixels.",
        HelpName = "n",
        DefaultValueFactory = _ => VisualCaptureService.DefaultMaxWidth,
    };

    private static int Run(
        ParseResult args,
        Option<string?> profileOpt,
        Option<string?> socketOpt,
        Option<int> timeoutOpt,
        Func<LinkClient, VisualCaptureService, Reporter, CancellationToken, Task<int>> action)
    {
        var commandName = args.CommandResult.Command.Name;
        var mode = WantsJson(args) ? OutputMode.Json : OutputMode.Full;
        var reporter = new Reporter(commandName, mode);

        try
        {
            var timeout = TimeSpan.FromSeconds(args.GetValue(timeoutOpt));
            using var cts = new CancellationTokenSource(timeout);

            return RunAsync(
                args.GetValue(profileOpt),
                args.GetValue(socketOpt),
                timeout,
                reporter,
                action,
                cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception e) when (Reporter.IsExpected(e))
        {
            return reporter.Error(e.Message);
        }
    }

    private static async Task<int> RunAsync(
        string? profile,
        string? socketPath,
        TimeSpan timeout,
        Reporter reporter,
        Func<LinkClient, VisualCaptureService, Reporter, CancellationToken, Task<int>> action,
        CancellationToken ct)
    {
        var host = HostEnvironment.Current;
        await using var client = !string.IsNullOrWhiteSpace(socketPath)
            ? await LinkClient.ConnectAsync(socketPath, timeout, ct).ConfigureAwait(false)
            : await LinkClient.ConnectActiveAsync(host, profile, timeout, ct).ConfigureAwait(false);

        var service = new VisualCaptureService(host);
        return await action(client, service, reporter, ct).ConfigureAwait(false);
    }

    private static int ReportCapture(Reporter reporter, VisualCaptureResult result)
    {
        var lines = new List<string> { result.Summary };
        foreach (var img in result.Images)
        {
            var prefix = string.IsNullOrWhiteSpace(img.Label) ? string.Empty : $"{img.Label}: ";
            lines.Add($"{prefix}{img.Path} ({img.Width}x{img.Height}, {img.Bytes} bytes)");
        }

        return reporter.Finish(
            string.Join('\n', lines),
            new
            {
                result.Kind,
                result.Summary,
                result.CaptureMode,
                Images = result.Images.Select(img => new
                {
                    img.Path,
                    img.Width,
                    img.Height,
                    img.Bytes,
                    img.Label,
                }),
            },
            result.Ok ? ExitCodes.Success : ExitCodes.Failure,
            result.Ok ? null : result.Summary);
    }

    private static bool WantsJson(ParseResult args)
    {
        if (GlobalOptions.WantsJson(args))
            return true;

        return args.GetResult("--json") is OptionResult jsonResult && jsonResult.GetValueOrDefault<bool>();
    }
}
