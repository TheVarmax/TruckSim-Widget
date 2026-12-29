using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

public sealed class SpeedAssistTests
{
    [Theory]
    [InlineData("Free", false)]
    [InlineData(null, false)]
    [InlineData("Supporter", true)]
    [InlineData("tester", true)]
    [InlineData("developer", true)]
    public void LimiterRequiresSupporterOrHigher(string? plan, bool allowed)
    {
        Assert.Equal(allowed, LicenseManager.IncludesSpeedLimiter(plan));
        var now = DateTime.UtcNow;
        Assert.False(LicenseManager.IsEntitled("active", true, now.AddDays(-1), now,
            LicenseManager.IncludesSpeedLimiter(plan), now));
    }

    [Fact]
    public void ExistingSettingsDefaultToAutoAndSyncIndependently()
    {
        var state = System.Text.Json.JsonSerializer.Deserialize<MainWindow.AppState>("{}")!;
        Assert.True(state.SpeedWarningAuto);
        Assert.True(state.SpeedLimiterAuto);
        state.SpeedWarningAuto = false;
        var payload = MainWindow.BuildCloudSyncPayload(state);
        Assert.False((bool)payload["SpeedWarningAuto"]!);
        Assert.True((bool)payload["SpeedLimiterAuto"]!);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, false)]
    public void DrivingContext(bool driving, bool freight, bool auto, bool manual)
    {
        var context = new SpeedAssistContext(driving, freight);
        Assert.Equal(auto, context.Allows(true));
        Assert.Equal(manual, context.Allows(false));
    }

    [Theory]
    [InlineData("vehicle.future.model", null, null, true)]
    [InlineData("vehicle.man.lions_24", null, null, true)]
    [InlineData("scania.touring_23", null, null, true)]
    [InlineData("volvo.9700_23", null, null, true)]
    [InlineData("ford.f150_23", null, null, true)]
    [InlineData(null, "Bronco", null, true)]
    [InlineData("custom", null, "passengers", true)]
    [InlineData("volvo.fh", null, "cars", false)]
    [InlineData("kenworth.t680", null, "passenger_cars", false)]
    public void ExcludesPassengerTripsButKeepsVehicleCargo(string? id, string? name, string? cargo, bool expected)
    {
        var catalog = new HashSet<string> { "vehicle.future.model" };
        Assert.Equal(expected, SpeedAssistContext.IsExcluded(id, name, cargo, null, catalog));
    }
}
