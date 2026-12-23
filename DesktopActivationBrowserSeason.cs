using System;
using System.IO;
using System.Text.Json;

namespace ETSOverlay;

// Embedded snapshots of Web62's artwork/CSS exports from the approved website 956e592.
// No network, cross-origin script, browsing context, or asset URL is consulted here.
internal static class DesktopActivationBrowserSeason
{
    // 18 Dec 2026 00:00 through 7 Jan 2027 00:00 Europe/Dublin; GMT across this window.
    internal const long Starts = 1797552000000;
    internal const long Ends = 1799280000000;
    private const string ResourcePrefix = "TruckSim.BrowserActivation.Winter.";
    private const string SnowUrlPlaceholder = "url('/activation-assets/winter-snowfield.svg')";
    private static readonly Lazy<ApprovedWinter> Approved = new(LoadApproved);

    private sealed record ApprovedWinter(string Banner, string Trail, string Snow, string Css);

    internal sealed record Fragment(string Banner, string Trail, string Snow, string Css, string Clock)
    {
        internal bool HasArt => Snow.Length > 0;
        internal static Fragment Empty { get; } = new("", "", "", "", "");
    }

    internal static Fragment Render(DateTimeOffset now, bool ukrainian)
    {
        var epoch = now.ToUnixTimeMilliseconds();
        if (epoch >= Ends) return Fragment.Empty;
        var approved = Approved.Value;
        var visible = epoch >= Starts;
        string Initial(string markup) => visible
            ? markup.Replace(" hidden data-activation-season", " data-activation-season", StringComparison.Ordinal)
            : markup;
        string banner = ukrainian
            ? approved.Banner.Replace("Happy holidays", "Зі святами", StringComparison.Ordinal)
                             .Replace("Christmas on the road", "Різдво в дорозі", StringComparison.Ordinal)
            : approved.Banner;
        string clock = $$"""
            (() => {
                const starts = {{Starts}}, ends = {{Ends}};
                const layers = Array.from(document.querySelectorAll('[data-activation-season]'));
                let timer;
                const sync = () => {
                    if (timer !== undefined) window.clearTimeout(timer);
                    const now = Date.now();
                    const visible = now >= starts && now < ends;
                    for (const layer of layers) layer.hidden = !visible;
                    const next = now < starts ? starts : now < ends ? ends : undefined;
                    timer = next === undefined ? undefined : window.setTimeout(sync, Math.min(next - now, 2147483647));
                };
                sync();
                document.addEventListener('visibilitychange', sync);
            })();
            """;
        return new(Initial(banner), Initial(approved.Trail), Initial(approved.Snow), approved.Css, clock);
    }

    private static ApprovedWinter LoadApproved()
    {
        using var manifest = JsonDocument.Parse(ReadResource("approved-winter-art.json"));
        var root = manifest.RootElement;
        if (root.GetProperty("starts").GetInt64() != Starts || root.GetProperty("ends").GetInt64() != Ends)
            throw new InvalidOperationException("The browser artwork does not match the approved seasonal window.");
        string css = ReadResource("activation-season.css");
        if (!css.Contains(SnowUrlPlaceholder, StringComparison.Ordinal))
            throw new InvalidOperationException("Expected local seasonal snow style is missing.");
        var snow = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(ReadResource("winter-snowfield.svg")));
        css = css.Replace(SnowUrlPlaceholder, "url('data:image/svg+xml;base64," + snow + "')", StringComparison.Ordinal);
        if (css.Contains("/activation-assets/", StringComparison.Ordinal) || css.Contains("@import", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unverified seasonal asset dependency.");
        return new(root.GetProperty("banner").GetString()!, root.GetProperty("trail").GetString()!,
            root.GetProperty("snow").GetString()!, css);
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(DesktopActivationBrowserSeason).Assembly
            .GetManifestResourceStream(ResourcePrefix + name) ??
            throw new InvalidOperationException("Embedded activation browser asset is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
