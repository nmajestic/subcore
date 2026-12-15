using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public sealed record ProviderAvailabilitySnapshot(
    IReadOnlySet<string> AvailableProviders,
    IReadOnlySet<string> DisabledInT3,
    IReadOnlyDictionary<string, string> DisabledInHost,
    IReadOnlyList<DetectedHost> DetectedHosts)
{
    public bool IsProviderAvailable(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return true;

        var canonical = T3CodeSettings.CanonicalProviderKey(provider);
        return string.IsNullOrEmpty(canonical)
            || string.Equals(canonical, "inherit", StringComparison.Ordinal)
            || AvailableProviders.Contains(canonical);
    }

    public string? GetUnavailableReason(string? provider)
    {
        if (IsProviderAvailable(provider))
            return null;

        var canonical = T3CodeSettings.CanonicalProviderKey(provider!);
        if (DisabledInT3.Contains(canonical))
            return "disabled in T3 Code settings.json";
        if (DisabledInHost.TryGetValue(canonical, out var reason))
            return reason;
        return "not installed/detected";
    }
}

public static class ModelRoutingDiagnostics
{
    public static ProviderAvailabilitySnapshot InspectProviders(
        HostEnvironment host,
        SubcoreConfig config,
        SystemPaths? system = null)
    {
        var sys = system ?? SystemPaths.For(host);
        var detected = HostDetector.DetectAll(host, config, sys);
        var (available, disabledInT3, disabledInHost, _) = DoctorChecker.CollectProviderAvailability(host, detected);

        var hostReasons = new Dictionary<string, string>(disabledInHost.Count, StringComparer.Ordinal);
        foreach (var (key, value) in disabledInHost)
            hostReasons[key] = value.Reason;

        return new ProviderAvailabilitySnapshot(available, disabledInT3, hostReasons, detected);
    }

    public static IReadOnlyList<DoctorItem> CheckModelRoutingOnly(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides? overrides = null,
        SystemPaths? system = null)
    {
        var sys = system ?? SystemPaths.For(host);
        var detected = HostDetector.DetectAll(host, config, sys);
        var expectedMcp = TryResolveMcp(host, config, sys);

        return DoctorChecker.CheckModelRouting(
            host,
            config,
            overrides ?? new PathOverrides(),
            detected,
            expectedMcp);
    }

    public static IReadOnlyList<HostDoctorItem> InspectHostsWithoutMcpProbe(
        HostEnvironment host,
        SubcoreConfig config,
        SystemPaths? system = null)
    {
        var sys = system ?? SystemPaths.For(host);
        var detected = HostDetector.DetectAll(host, config, sys);
        var expectedMcp = TryResolveMcp(host, config, sys);

        var hostCheckConfig = config;
        if (config.Models is { Enabled: true })
        {
            try
            {
                _ = ModelRoutingResolver.Resolve(config);
            }
            catch (SubcoreException)
            {
                hostCheckConfig = config with { Models = null };
            }
        }

        return DoctorChecker.CheckHosts(
            host,
            hostCheckConfig,
            detected,
            expectedMcp,
            _ => new McpProbeResult(true, 0, "skipped in TUI"),
            skipMcpProbe: true);
    }

    private static McpServerCommand? TryResolveMcp(HostEnvironment host, SubcoreConfig config, SystemPaths sys)
    {
        try
        {
            return McpServerLocator.Resolve(host, config, system: sys);
        }
        catch (Exception ex) when (ex is SubcoreException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
