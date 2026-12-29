using Xunit;

namespace TruckSimWidget.Tests;

/// <summary>
/// Tests that change process-wide state (LicenseManager.Instance, DeviceTokenStorage.CustomStoragePath)
/// run one after another, never in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedStateCollection
{
    public const string Name = "Shared licence and token state";
}
