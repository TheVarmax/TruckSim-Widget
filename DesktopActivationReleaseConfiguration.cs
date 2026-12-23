using System;
using System.Linq;

namespace TruckSimActivationConfiguration;

// Compiled from the same source into Widget and Setup. Public activation is dormant by
// default. The explicit release build gate uses only this reviewed first-party tuple;
// the server still must advertise an exact matching capability before the app can offer it.
internal sealed record DesktopActivationReleaseConfiguration(string ApiOrigin, string Issuer, string ClientId, string Resource)
{
#if TRUCKSIM_PUBLIC_DESKTOP_ACTIVATION
    internal static DesktopActivationReleaseConfiguration? Configured { get; } = new(
        "https://api.trucksim.uk", "https://trucksim.uk/api/auth",
        "trucksim-widget-native", "https://api.trucksim.uk/desktop-activation");
#else
    internal static DesktopActivationReleaseConfiguration? Configured { get; } = null;
#endif

    internal static DesktopActivationReleaseConfiguration? Enabled =>
        Configured is { } configured && configured.IsValid ? configured : null;

    internal bool IsValid => IsFirstParty(ApiOrigin, "/") && IsFirstParty(Issuer, "/api/auth") &&
        IsFirstParty(Resource, "/desktop-activation") &&
        !string.IsNullOrEmpty(ClientId) && ClientId.Length <= 128 &&
        ClientId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static bool IsFirstParty(string? raw, string expectedPath)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath != expectedPath || !string.Equals(uri.AbsoluteUri.TrimEnd('/'), raw, StringComparison.Ordinal))
            return false;
        string host = uri.IdnHost;
        return host.Equals("trucksim.uk", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".trucksim.uk", StringComparison.OrdinalIgnoreCase);
    }
}
