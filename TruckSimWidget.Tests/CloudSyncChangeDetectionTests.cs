using System.Collections.Generic;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

public sealed class CloudSyncChangeDetectionTests
{
    private static string HashOf(MainWindow.AppState state) =>
        MainWindow.ComputeCloudSyncHash(MainWindow.BuildCloudSyncPayload(state));

    [Fact]
    public void SameSettings_GiveSameHash()
    {
        Assert.Equal(HashOf(new MainWindow.AppState()), HashOf(new MainWindow.AppState()));
    }

    [Fact]
    public void ChangingSyncedValue_ChangesHash()
    {
        var before = new MainWindow.AppState { SpeedLimiterThresholdKmh = 90 };
        var after = new MainWindow.AppState { SpeedLimiterThresholdKmh = 85 };

        Assert.NotEqual(HashOf(before), HashOf(after));
    }

    [Fact]
    public void ChangingValueAndBack_IsNoChange()
    {
        var state = new MainWindow.AppState { SavedTheme = "classic", SpeedLimiterEnabled = false };
        string original = HashOf(state);

        state.SavedTheme = "dark";
        state.SpeedLimiterEnabled = true;
        Assert.NotEqual(original, HashOf(state));

        state.SavedTheme = "classic";
        state.SpeedLimiterEnabled = false;
        Assert.Equal(original, HashOf(state));
    }

    [Theory]
    [InlineData(nameof(MainWindow.AppState.SpeedLimiterEnabled))]
    [InlineData(nameof(MainWindow.AppState.SpeedLimiterBrakeKey))]
    [InlineData(nameof(MainWindow.AppState.SpeedWarningEts))]
    [InlineData(nameof(MainWindow.AppState.SavedAccent))]
    [InlineData(nameof(MainWindow.AppState.WindowOpacity))]
    [InlineData(nameof(MainWindow.AppState.UIMode))]
    public void SyncedSettings_ArePartOfPayload(string property)
    {
        Assert.Contains(property, MainWindow.BuildCloudSyncPayload(new MainWindow.AppState()).Keys);
    }

    [Fact]
    public void LocalOnlyFields_DoNotAffectHash()
    {
        var a = new MainWindow.AppState();
        var b = new MainWindow.AppState
        {
            Left = 123,
            Top = 456,
            HudLeft = 10,
            SettingsTop = 20,
            CloudSyncRevision = 7,
            CloudSyncStatus = "Available",
            CloudSyncUploadedHash = "ABC",
            LicenseStatus = "active",
            LastCityExtraction = "Berlin",
        };

        Assert.Equal(HashOf(a), HashOf(b));
        Assert.DoesNotContain(nameof(MainWindow.AppState.CloudSyncUploadedHash), MainWindow.BuildCloudSyncPayload(b).Keys);
    }

    [Fact]
    public void PayloadKeyOrder_DoesNotAffectHash()
    {
        var first = new Dictionary<string, object> { ["A"] = 1, ["B"] = "x" };
        var second = new Dictionary<string, object> { ["B"] = "x", ["A"] = 1 };

        Assert.Equal(MainWindow.ComputeCloudSyncHash(first), MainWindow.ComputeCloudSyncHash(second));
    }

    [Fact]
    public void CustomAccentOrder_DoesNotAffectHash()
    {
        var a = new MainWindow.AppState { CustomCardAccents = new() { ["speed"] = "#FF0000", ["route"] = "#00FF00" } };
        var b = new MainWindow.AppState { CustomCardAccents = new() { ["route"] = "#00FF00", ["speed"] = "#FF0000" } };

        Assert.Equal(HashOf(a), HashOf(b));
    }

    [Fact]
    public void FirstLaunch_HasNoRecordedHash_SoItIsTreatedAsChanged()
    {
        var state = new MainWindow.AppState();

        Assert.Equal("", state.CloudSyncUploadedHash);
        Assert.NotEqual(state.CloudSyncUploadedHash, HashOf(state));
    }
}
