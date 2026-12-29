using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// Loads the real windows (without showing them) to check the regrouped settings, the autostart
// panel and the "Minimize to tray" command, and creates a real tray icon for a moment.
[Collection(SharedStateCollection.Name)]
public sealed class SettingsLayoutAndTraySmokeTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed class FakeRegistry : IStartupRegistry
    {
        public string? Run;
        public byte[]? Approved;
        public string? GetRunCommand(string valueName) => Run;
        public void SetRunCommand(string valueName, string command) => Run = command;
        public void DeleteRunCommand(string valueName) => Run = null;
        public byte[]? GetStartupApproved(string valueName) => Approved;
        public void DeleteStartupApproved(string valueName) => Approved = null;
        public bool IsRunListBlockedByPolicy() => false;
    }

    private static MainWindow CreateMainWindow(FakeRegistry registry)
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        Set(window, "_uiMode", "full");
        Set(window, "uiLanguage", "en");
        Set(window, "_startupRegistry", registry);
        Set(window, "_startupStatus", new StartupStatus { State = StartupEntryState.Missing });
        Set(window, "_trayPolicy", new TrayAutomationPolicy());
        Set(window, "<SavedCustomAccents>k__BackingField", new Dictionary<string, string>());
        Set(window, "<ActiveTheme>k__BackingField", "classic");
        Set(window, "<ActiveAccent>k__BackingField", "teal");
        Set(window, "<ActiveCardStyle>k__BackingField", "standard");
        Set(window, "<ActiveAccentMode>k__BackingField", "standard");
        Set(window, "appLogFilePath", System.IO.Path.Combine(AppContext.BaseDirectory, "settings-smoke-test.log"));
        Set(window, "stateFilePath", System.IO.Path.Combine(AppContext.BaseDirectory, "settings-smoke-test-state.dat"));
        return window;
    }

    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Any)!.SetValue(target, value);
    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new Xunit.Sdk.XunitException($"'{name}' not found as {typeof(T).Name}");

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (DependencyObject? current = element; current != null; current = LogicalTreeHelper.GetParent(current))
            if (ReferenceEquals(current, container)) return true;
        return false;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpeedAutoControlsShowIndependentValuesAndLocalizedDescriptions(bool uk)
    {
        RunSta(() =>
        {
            var main = CreateMainWindow(new FakeRegistry());
            Set(main, "<SpeedWarningAuto>k__BackingField", true);
            Set(main, "<SpeedLimiterAuto>k__BackingField", false);
            var settings = new SettingsWindow(main);
            settings.UpdateLocalization(uk);
            Assert.True(Find<ToggleButton>(settings, "SpeedWarningAutoToggle").IsChecked);
            Assert.False(Find<ToggleButton>(settings, "SpeedLimiterAutoToggle").IsChecked);
            foreach (var prefix in new[] {"SpeedWarning", "SpeedLimiter"})
            {
                Assert.Equal(uk ? "Авто" : "Auto", Find<TextBlock>(settings, prefix+"AutoLabel").Text);
                Assert.Contains(uk ? "замовлення" : "active job", Find<TextBlock>(settings, prefix+"AutoDescription").Text);
            }

        });
    }

    [Theory]
    [InlineData(true, true, true, 110, true)]
    [InlineData(true, true, true, 90, false)]
    [InlineData(true, false, true, 110, false)]
    [InlineData(true, false, false, 110, true)]
    [InlineData(false, true, false, 110, false)]
    [InlineData(false, false, true, 110, false)]
    public void SpeedWarningStopsTimerOnLossOfCargoOrExcludedVehicle(bool driving, bool cargo, bool auto, int speed, bool keepsPlaying)
    {
        RunSta(() =>
        {
            var main = CreateMainWindow(new FakeRegistry());
            Set(main, "SpeedValue", new TextBlock());
            Set(main, "_speedWarningEts", 98);
            Set(main, "<SpeedWarningAuto>k__BackingField", auto);
            Set(main, "_speedContext", new SpeedAssistContext(driving, cargo));
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            Set(main, "_speedWarningSoundTimer", timer);
            timer.Start();
            try {
                typeof(MainWindow).GetMethod("ApplySpeedWarningColor", Any, null, new[] {typeof(int)}, null)!.Invoke(main, new object[] {speed});
                Assert.Equal(keepsPlaying, timer.IsEnabled);
            } finally { timer.Stop(); }
        });
    }

    [Fact]
    public void EverySetting_HasOnePlace_InItsGroup()
    {
        RunSta(() =>
        {
            var settings = new SettingsWindow(CreateMainWindow(new FakeRegistry()));
            var general = Find<FrameworkElement>(settings, "TabGeneralContent");
            var appearance = Find<FrameworkElement>(settings, "TabAppearanceContent");
            var cloud = Find<FrameworkElement>(settings, "TabCloudContent");
            var logbook = Find<FrameworkElement>(settings, "TabLogbookContent");

            // General: startup and tray, in-game assistance, application.
            foreach (var name in new[] { "GroupStartupTitle", "AutostartRunToggle", "AutostartTrayToggle", "AutostartShowToggle", "AutostartHideToggle",
                         "GroupAssistTitle", "BtnSpeedWarningConfig", "SpeedLimiterPanel", "BtnSpeedLimiterConfig",
                         "GroupAppTitle", "LanguageSelector", "BtnCheckUpdate", "BetaUpdatesContainer" })
                Assert.True(IsInside(Find<FrameworkElement>(settings, name), general), $"{name} must be on the General tab");

            var groups = (StackPanel)((ScrollViewer)general).Content;
            var assistance = Find<TextBlock>(settings, "GroupAssistTitle");
            var startup = Find<TextBlock>(settings, "GroupStartupTitle");
            var application = Find<TextBlock>(settings, "GroupAppTitle");
            Assert.True(groups.Children.IndexOf(assistance) < groups.Children.IndexOf(startup));
            Assert.True(groups.Children.IndexOf(startup) < groups.Children.IndexOf(application));
            Assert.Null(settings.FindName("AutostartPopup"));

            // Appearance: widget mode, look.
            foreach (var name in new[] { "GroupModeTitle", "UIModeSelector", "CustomModeConfigBtn", "HudModeConfigBtn", "AutoHideToggle",
                         "GroupLookTitle", "ScaleSelector", "BtnOpacityConfig", "ThemeSelector", "CardStyleSelector",
                         "AccentModeSelector", "GlobalAccentSelector", "BtnCustomizeTileColors" })
                Assert.True(IsInside(Find<FrameworkElement>(settings, name), appearance), $"{name} must be on the Appearance tab");

            foreach (var name in new[] { "CloudSyncToggle", "BtnCloudSyncNow", "BtnCloudDownload", "BtnCloudUpload", "BtnCloudDelete" })
                Assert.True(IsInside(Find<FrameworkElement>(settings, name), cloud), $"{name} must be on the Cloud tab");
            foreach (var name in new[] { "LogbookTripsList", "LogbookDetailPanel", "BtnExportCsv", "BtnExportJson" })
                Assert.True(IsInside(Find<FrameworkElement>(settings, name), logbook), $"{name} must be on the Logbook tab");

            // Subscription and support stay in the common part of the window.
            foreach (var name in new[] { "BtnManageLicense", "LicenseStatusText", "BtnDonate" })
            {
                var element = Find<FrameworkElement>(settings, name);
                Assert.False(IsInside(element, general) || IsInside(element, appearance) || IsInside(element, cloud) || IsInside(element, logbook),
                    $"{name} must stay outside the tabs");
            }
        });
    }

    [Theory]
    [InlineData(false, "STARTUP AND TRAY", "Start with Windows", "Start in the tray", "Game options require Supporter")]
    [InlineData(true, "ЗАПУСК І ТРЕЙ", "Запускати з Windows", "Запускати в треї", "Ігрові опції доступні з Supporter")]
    public void GroupsAndAutostartPanel_AreLocalized(bool ukrainian, string group, string row, string trayOption, string badge)
    {
        RunSta(() =>
        {
            var settings = new SettingsWindow(CreateMainWindow(new FakeRegistry()));

            settings.UpdateLocalization(ukrainian);

            Assert.Equal(group, Find<TextBlock>(settings, "GroupStartupTitle").Text);
            Assert.Equal(row, Find<TextBlock>(settings, "AutostartRunLabel").Text);
            Assert.Equal(trayOption, Find<TextBlock>(settings, "AutostartTrayLabel").Text);
            Assert.Equal(badge, Find<TextBlock>(settings, "AutostartShowBadge").Text);
            Assert.NotEqual("", Find<TextBlock>(settings, "GroupAssistTitle").Text);
            Assert.NotEqual("", Find<TextBlock>(settings, "GroupAppTitle").Text);
            Assert.NotEqual("", Find<TextBlock>(settings, "GroupModeTitle").Text);
            Assert.NotEqual("", Find<TextBlock>(settings, "GroupLookTitle").Text);
        });
    }

    [Fact]
    public void AutostartPanel_ShowsRealState_KeepsChildValues_AndLocksSubscriptionOptionsWithoutTheRight()
    {
        RunSta(() =>
        {
            var registry = new FakeRegistry();
            var main = CreateMainWindow(registry);
            // Saved choices: everything on. No licence in this test, so the two game options are locked.
            Set(main, "_autostartEnabled", true);
            Set(main, "_startInTray", true);
            Set(main, "_showOnGameStart", true);
            Set(main, "_hideOnGameExit", true);
            var settings = new SettingsWindow(main);
            settings.UpdateLocalization(false);

            var run = Find<ToggleButton>(settings, "AutostartRunToggle");
            var tray = Find<ToggleButton>(settings, "AutostartTrayToggle");
            var show = Find<ToggleButton>(settings, "AutostartShowToggle");
            var hide = Find<ToggleButton>(settings, "AutostartHideToggle");
            var status = Find<TextBlock>(settings, "AutostartStateText");

            // Wanted, but Windows has no entry: the row says so and a retry is offered.
            Assert.True(run.IsChecked);
            Assert.Equal("The startup entry is missing in Windows.", status.Text);
            Assert.Equal(Visibility.Visible, Find<FrameworkElement>(settings, "AutostartStateRow").Visibility);
            Assert.Equal(Visibility.Visible, Find<Button>(settings, "BtnAutostartRetry").Visibility);

            // Subscription options are visible, labelled, keep their values and cannot be used.
            Assert.True(show.IsChecked);
            Assert.True(hide.IsChecked);
            Assert.False(show.IsEnabled);
            Assert.False(hide.IsEnabled);
            Assert.Equal(Visibility.Visible, Find<TextBlock>(settings, "AutostartShowBadge").Visibility);
            Assert.True(tray.IsEnabled);

            // Parent off: the child is disabled but its saved value stays.
            run.IsChecked = false;
            Assert.False(main.AutostartEnabled);
            Assert.False(tray.IsEnabled);
            Assert.True(tray.IsChecked);
            Assert.True(main.StartInTray);
            Assert.Equal(Visibility.Collapsed, Find<FrameworkElement>(settings, "AutostartStateRow").Visibility);

            // Keyboard: every switch of the panel can take focus.
            foreach (var toggle in new[] { run, tray, show, hide }) Assert.True(toggle.Focusable);
        });
    }

    [Fact]
    public void WindowsDisabledEntry_IsShownAsItIs()
    {
        RunSta(() =>
        {
            string exe = Environment.ProcessPath!;
            var registry = new FakeRegistry { Run = $"\"{exe}\" --autostart", Approved = new byte[] { 3, 0, 0 } };
            var main = CreateMainWindow(registry);
            Set(main, "_autostartEnabled", true);
            var settings = new SettingsWindow(main);
            settings.UpdateLocalization(false);

            Assert.StartsWith("Switched off in Windows", Find<TextBlock>(settings, "AutostartStateText").Text);
            Assert.Equal(Visibility.Collapsed, Find<Button>(settings, "BtnAutostartRetry").Visibility);

            registry.Approved = new byte[] { 2, 0, 0 };
            settings.SyncAutostartPanel();
            Assert.Equal(Visibility.Collapsed, Find<FrameworkElement>(settings, "AutostartStateRow").Visibility);
        });
    }

    [Fact]
    public void HeaderAndHud_HaveTheMinimizeToTrayCommand()
    {
        RunSta(() =>
        {
            var main = CreateMainWindow(new FakeRegistry());

            var header = new HeaderOverlayWindow(main);
            header.SetTrayCommandText("Згорнути в трей");
            var headerButton = Find<Button>(header, "BtnTray");
            Assert.Equal("Згорнути в трей", headerButton.ToolTip);
            Assert.Equal("Згорнути в трей", System.Windows.Automation.AutomationProperties.GetName(headerButton));

            var hud = new HudWindow(main);
            hud.SetTrayCommandText("Minimize to tray");
            var hudButton = Find<Button>(hud, "BtnTray");
            Assert.Equal("Minimize to tray", hudButton.ToolTip);
            Assert.Equal("Minimize to tray", System.Windows.Automation.AutomationProperties.GetName(hudButton));
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string? windowName);

    /// <summary>The notification area exists only in an interactive session with Explorer running.</summary>
    private static bool ShellHasNotificationArea() => FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero;

    [Fact]
    public void TrayIcon_IsCreatedOnce_AndRemoved_OrReportedUnavailableWithoutAShell()
    {
        RunSta(() =>
        {
            var log = new List<string>();
            var tray = new TrayIconService(log.Add) { MenuText = () => ("Show widget", "Exit") };
            try
            {
                bool created = tray.EnsureIcon();
                if (ShellHasNotificationArea())
                {
                    Assert.True(created, string.Join(" | ", log));
                    Assert.True(tray.IsAvailable);
                    Assert.True(tray.EnsureIcon());      // asking again does not add a second icon
                    tray.SetToolTip("TruckSim Widget");
                }
                else
                {
                    // Service session, sandbox, no Explorer: no icon, no exception. The widget
                    // then stays visible (TrayAutomationPolicy.ShouldStartHidden, HideToTray).
                    Assert.False(created);
                    Assert.False(tray.IsAvailable);
                    Assert.NotEmpty(log);
                }
            }
            finally
            {
                tray.Dispose();
            }
            Assert.False(tray.IsAvailable);
            Assert.False(tray.EnsureIcon());         // gone for good after shutdown
        });
    }
}
