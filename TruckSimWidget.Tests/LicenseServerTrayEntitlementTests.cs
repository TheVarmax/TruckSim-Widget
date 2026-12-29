using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// End-to-end check of the tray_automation right: the widget's real LicenseManager and cloud
// client talk to a licence server started locally (wrangler dev with a throw-away database),
// then the settings panel is built from the result.
//
// Runs only when TSW_LICENSE_SERVER (e.g. http://127.0.0.1:8799) and TSW_LICENSE_SEED (seed.json
// of the local check) are set; otherwise it returns at once. Requests never reach the production API.
[Collection(SharedStateCollection.Name)]
public sealed class LicenseServerTrayEntitlementTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed record SeedCase(string name, string licenseKey, SeedDevice existingDevice);
    private sealed record SeedDevice(string deviceToken, string hardwareHash);

    /// <summary>Sends every request meant for api.trucksim.uk to the local server instead.</summary>
    private sealed class LocalServerHandler : DelegatingHandler
    {
        private readonly Uri _server;
        public LocalServerHandler(Uri server) : base(new HttpClientHandler()) => _server = server;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri == null || request.RequestUri.Host != "api.trucksim.uk")
                throw new InvalidOperationException("Only licence API requests are allowed in this test.");
            request.RequestUri = new Uri(_server, request.RequestUri.PathAndQuery);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class FakeRegistry : IStartupRegistry
    {
        public string? Run;
        public string? GetRunCommand(string valueName) => Run;
        public void SetRunCommand(string valueName, string command) => Run = command;
        public void DeleteRunCommand(string valueName) => Run = null;
        public byte[]? GetStartupApproved(string valueName) => null;
        public void DeleteStartupApproved(string valueName) { }
        public bool IsRunListBlockedByPolicy() => false;
    }

    private sealed record PanelState(bool Entitled, bool RunEnabled, bool TrayEnabled, bool ShowEnabled, bool HideEnabled, bool BadgeVisible, bool ManualTrayCommandAvailable, string[] Features, string Status);

    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Any)!.SetValue(target, value);

    private static MainWindow CreateMainWindow()
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        Set(window, "_uiMode", "full");
        Set(window, "uiLanguage", "en");
        Set(window, "_startupRegistry", new FakeRegistry());
        Set(window, "_startupStatus", new StartupStatus { State = StartupEntryState.Missing });
        Set(window, "_trayPolicy", new TrayAutomationPolicy());
        Set(window, "<SavedCustomAccents>k__BackingField", new Dictionary<string, string>());
        Set(window, "<ActiveTheme>k__BackingField", "classic");
        Set(window, "<ActiveAccent>k__BackingField", "teal");
        Set(window, "<ActiveCardStyle>k__BackingField", "standard");
        Set(window, "<ActiveAccentMode>k__BackingField", "standard");
        Set(window, "appLogFilePath", Path.Combine(Path.GetTempPath(), "tsw-license-e2e.log"));
        Set(window, "stateFilePath", Path.Combine(Path.GetTempPath(), "tsw-license-e2e-state.dat"));
        // Every option chosen: what the panel allows then depends only on the licence.
        Set(window, "_autostartEnabled", true);
        Set(window, "_startInTray", true);
        Set(window, "_showOnGameStart", true);
        Set(window, "_hideOnGameExit", true);
        return window;
    }

    private static PanelState Run(Uri server, Action<LicenseManager> licence)
    {
        PanelState? state = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var manager = LicenseManager.Instance;
            var clientField = typeof(LicenseManager).GetField("_client", Any)!;
            object originalClient = clientField.GetValue(manager)!;
            // Windows built here subscribe to licence events; they must not outlive this run.
            var changedField = typeof(LicenseManager).GetField("OnLicenseChanged", Any)!;
            var validatedField = typeof(LicenseManager).GetField("OnFeaturesValidated", Any)!;
            object? originalChanged = changedField.GetValue(manager);
            object? originalValidated = validatedField.GetValue(manager);
            string tokenFile = Path.Combine(Path.GetTempPath(), $"tsw-license-e2e-{Guid.NewGuid():N}.dat");
            try
            {
                DeviceTokenStorage.CustomStoragePath = tokenFile;
                var http = new HttpClient(new LocalServerHandler(server)) { Timeout = TimeSpan.FromSeconds(15) };
                var ctor = typeof(TruckSimCloudClient).GetConstructor(Any, new[] { typeof(HttpClient), typeof(Action<string>) })!;
                clientField.SetValue(manager, ctor.Invoke(new object[] { http, (Action<string>)(_ => { }) }));

                licence(manager);

                var main = CreateMainWindow();
                var settings = new SettingsWindow(main);
                settings.UpdateLocalization(false);
                settings.SyncAutostartPanel();
                ToggleButton T(string name) => (ToggleButton)settings.FindName(name);
                state = new PanelState(
                    main.CanUseGameTrayAutomation,
                    T("AutostartRunToggle").IsEnabled,
                    T("AutostartTrayToggle").IsEnabled,
                    T("AutostartShowToggle").IsEnabled,
                    T("AutostartHideToggle").IsEnabled,
                    ((TextBlock)settings.FindName("AutostartShowBadge")).Visibility == Visibility.Visible,
                    // The manual tray command: shown in the header and the HUD, no licence check.
                    ManualTrayCommandIsLicenceFree(main),
                    manager.GetFeaturesList().ToArray(),
                    manager.Status);
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                clientField.SetValue(manager, originalClient);
                changedField.SetValue(manager, originalChanged);
                validatedField.SetValue(manager, originalValidated);
                try { File.Delete(tokenFile); } catch { }
                manager.Initialize("", null, DateTime.MinValue, "", "", "");
                DeviceTokenStorage.CustomStoragePath = null;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return state!;
    }

    /// <summary>
    /// Hiding by hand fails only for a missing tray icon. Here there is no icon on purpose, so the
    /// call must stop at that check and log it — never at a licence check.
    /// </summary>
    private static bool ManualTrayCommandIsLicenceFree(MainWindow main)
    {
        string log = (string)typeof(MainWindow).GetField("appLogFilePath", Any)!.GetValue(main)!;
        try { File.Delete(log); } catch { }
        bool hidden = main.HideToTray("manual command");
        string text = File.Exists(log) ? File.ReadAllText(log) : "";
        return !hidden && text.Contains("the tray icon is unavailable") && !text.Contains("licen", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A device that was activated before: its token is on disk, the widget only checks.</summary>
    private static void CheckExistingDevice(LicenseManager manager, SeedDevice device, List<string>? cachedFeatures = null)
    {
        DeviceTokenStorage.SaveToken(device.deviceToken);
        manager.Initialize(device.hardwareHash, cachedFeatures, DateTime.Now.AddDays(-1), "supporter", "stripe", "active");
        Task.Run(() => manager.ValidateLicenseAsync("1.6.7")).Wait();
    }

    private static void ActivateNewDevice(LicenseManager manager, SeedCase seed)
    {
        manager.Initialize($"local-check-{seed.name}", null, DateTime.MinValue, "", "", "");
        var (success, message) = Task.Run(() => manager.ActivateAsync(seed.licenseKey, "1.6.7")).Result;
        Assert.True(success, $"activation of {seed.name} failed: {message}");
    }

    [Fact]
    public void LocalLicenseServer_GivesTheRightToSupporterAndAbove_AndTheWidgetFollowsIt()
    {
        string server = Environment.GetEnvironmentVariable("TSW_LICENSE_SERVER") ?? "";
        string seedPath = Environment.GetEnvironmentVariable("TSW_LICENSE_SEED") ?? "";
        if (server.Length == 0 || seedPath.Length == 0) return;
        Assert.StartsWith("http://127.0.0.1:", server);   // never anything but the local test server

        var uri = new Uri(server);
        var seeds = JsonSerializer.Deserialize<List<SeedCase>>(File.ReadAllText(seedPath))!;
        SeedCase Seed(string name) => seeds.Find(s => s.name == name)!;
        var results = new Dictionary<string, PanelState>();

        foreach (var plan in new[] { "supporter", "tester", "developer" })
        {
            results[$"{plan}: activation"] = Run(uri, m => ActivateNewDevice(m, Seed(plan)));
            results[$"{plan}: check of an already activated device"] = Run(uri, m => CheckExistingDevice(m, Seed(plan).existingDevice));
        }
        results["free: check"] = Run(uri, m => CheckExistingDevice(m, Seed("free").existingDevice));
        // A stale cache that still lists the right must not keep it once the server refuses.
        foreach (var refused in new[] { "expired-supporter", "revoked-supporter", "canceled-supporter" })
            results[$"{refused}: check"] = Run(uri, m => CheckExistingDevice(m, Seed(refused).existingDevice,
                new List<string> { "cloud_sync", MainWindow.TrayAutomationFeature }));

        string report = Environment.GetEnvironmentVariable("TSW_LICENSE_REPORT") ?? "";
        if (report.Length > 0)
            File.WriteAllText(report, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));

        foreach (var (name, s) in results)
        {
            bool shouldHave = name.StartsWith("supporter") || name.StartsWith("tester") || name.StartsWith("developer");
            Assert.True(s.RunEnabled, name);           // basic autostart: everyone
            Assert.True(s.TrayEnabled, name);          // start in the tray: everyone
            Assert.True(s.ManualTrayCommandAvailable, name);
            Assert.Equal(shouldHave, s.Entitled);
            Assert.Equal(shouldHave, s.ShowEnabled);
            Assert.Equal(shouldHave, s.HideEnabled);
            Assert.Equal(!shouldHave, s.BadgeVisible);
            Assert.Equal(shouldHave, Array.IndexOf(s.Features, MainWindow.TrayAutomationFeature) >= 0);
        }
    }
}
