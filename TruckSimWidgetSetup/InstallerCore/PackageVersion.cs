using System.Text.RegularExpressions;

namespace TruckSimWidgetSetup.InstallerCore;

internal static partial class PackageVersion
{
    [GeneratedRegex(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPattern();

    internal static int? CompareToInstalled(string candidate, string installed)
    {
        var next = Parse(candidate) ?? throw new InvalidOperationException("Payload version is invalid.");
        var current = Parse(installed);
        // Windows file versions may include a trailing zero revision.
        if (current is null && Version.TryParse(installed, out var fileVersion) && fileVersion.Revision == 0)
            current = (new Version(fileVersion.Major, fileVersion.Minor, fileVersion.Build), null);
        return current is null ? null : Compare(next, current.Value);
    }

    internal static bool IsDowngrade(string candidate, string installed) =>
        CompareToInstalled(candidate, installed) < 0;

    private static (Version Numeric, string? Prerelease)? Parse(string text)
    {
        var match = VersionPattern().Match(text.Trim());
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var major)
            || !int.TryParse(match.Groups[2].Value, out var minor)
            || !int.TryParse(match.Groups[3].Value, out var patch)) return null;
        string? prerelease = match.Groups[4].Success ? match.Groups[4].Value : null;
        if (prerelease?.Split('.').Any(id => id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit)) == true)
            return null;
        return (new Version(major, minor, patch), prerelease);
    }

    private static int Compare((Version Numeric, string? Prerelease) a, (Version Numeric, string? Prerelease) b)
    {
        int numeric = a.Numeric.CompareTo(b.Numeric);
        if (numeric != 0) return numeric;
        if (a.Prerelease is null) return b.Prerelease is null ? 0 : 1;
        if (b.Prerelease is null) return -1;
        var first = a.Prerelease.Split('.');
        var second = b.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(first.Length, second.Length); i++)
        {
            bool firstNumber = first[i].All(char.IsAsciiDigit);
            bool secondNumber = second[i].All(char.IsAsciiDigit);
            if (firstNumber != secondNumber) return firstNumber ? -1 : 1;
            // Numeric identifiers have no leading zeros and can be larger than Int32.
            int order = firstNumber && first[i].Length != second[i].Length
                ? first[i].Length.CompareTo(second[i].Length)
                : string.CompareOrdinal(first[i], second[i]);
            if (order != 0) return order;
        }
        return first.Length.CompareTo(second.Length);
    }
}
