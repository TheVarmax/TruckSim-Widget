using System.IO;
using ETSOverlay.ScsArchive;

namespace ETSOverlay;

internal readonly record struct SpeedAssistContext(bool CanDrive, bool ActiveFreight)
{
    internal bool Allows(bool auto) => CanDrive && (!auto || ActiveFreight);

    internal static bool IsExcluded(string? id, string? model, string? cargoId, string? cargoName,
        IReadOnlySet<string> passengerVehicles) =>
        (id != null && passengerVehicles.Contains(id)) ||
        IsPassengerVehicle(id) || IsPassengerVehicle(model) ||
        IsPassengerLoad(cargoId) || IsPassengerLoad(cargoName);

    // Fallback while the catalog loads or if the game files are unavailable.
    private static bool IsPassengerVehicle(string? value) =>
        value is not null && (
            value.StartsWith("bus.", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("car.", StringComparison.OrdinalIgnoreCase) ||
            Has(value, "coach") || Has(value, "man.lions_24") || Has(value, "touring") ||
            Has(value, "9700") || Has(value, "bronco") || Has(value, "mustang") ||
            Has(value, "f150") || Has(value, "f-150") || Has(value, "victoria") ||
            value.Equals("bus", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("car", StringComparison.OrdinalIgnoreCase));

    private static bool IsPassengerLoad(string? value) =>
        value is not null && (Has(value, "passengers") ||
            value.Equals("passenger", StringComparison.OrdinalIgnoreCase) ||
            Has(value, "пасажир") || Has(value, "пассажир"));

    private static bool Has(string value, string part) =>
        value.Contains(part, StringComparison.OrdinalIgnoreCase);
}

// The bundled SDK gives us a vehicle ID but no class. Read the class from
// the game definitions once per launch, outside the UI and telemetry threads.
internal static class PassengerVehicleCatalog
{
    internal static IReadOnlySet<string> Load()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReadGame(CityTranslationExtractor.Ets2AppId, "Euro Truck Simulator 2", "bus", ids);
        ReadGame(CityTranslationExtractor.AtsAppId, "American Truck Simulator", "car", ids);
        return ids;
    }

    private static void ReadGame(int appId, string name, string kind, HashSet<string> ids)
    {
        string? path = CityTranslationExtractor.FindGameInstallation(appId, name);
        if (path == null) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "dlc_*.scs"))
            {
                try
                {
                    using var archive = new ScsArchiveReader(file);
                    var root = $"def/vehicle/{kind}";
                    if (!archive.IsValid || archive.GetDirectoryListing(root) is not { } models) continue;
                    foreach (var model in models)
                    {
                        if (!archive.FileExists($"{root}/{model}/data.sii")) continue;
                        ids.Add(model);
                        ids.Add("vehicle." + model);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Skipping {file}: {ex.Message}"); }
            }
        }
        catch (IOException ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        catch (UnauthorizedAccessException ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }
}
