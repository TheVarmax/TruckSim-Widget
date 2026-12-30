using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// Layout review of the settings window: the real window is shown fully transparent and without
// activation, every tab and panel is checked for clipped text, mixed control heights and
// misaligned columns, in Ukrainian and English, at a normal and at a small screen height.
// With TSW_SETTINGS_RENDER_DIR set, screenshots are written there as well.
// Never creates the application's main window, never reads or writes the user's data.
[Collection(SharedStateCollection.Name)]
public sealed class SettingsVisualReview
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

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

    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Any)!.SetValue(target, value);

    private static string RepoFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, name);
            if (File.Exists(candidate) && File.Exists(Path.Combine(dir.FullName, "TruckSim Widget.csproj"))) return candidate;
        }
        throw new FileNotFoundException(name);
    }

    /// <summary>The application resources (scroll bars) without creating the application or its main window.</summary>
    private static void EnsureApplicationResources()
    {
        if (Application.Current == null) _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (Application.Current!.Resources.Contains("SettingsVisualReviewLoaded")) return;
        string app = File.ReadAllText(RepoFile("App.xaml"));
        int a = app.IndexOf("<Application.Resources>", StringComparison.Ordinal) + "<Application.Resources>".Length;
        int b = app.IndexOf("</Application.Resources>", StringComparison.Ordinal);
        string dictionary = "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
            + app.Substring(a, b - a) + "</ResourceDictionary>";
        Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(dictionary));
        Application.Current.Resources["SettingsVisualReviewLoaded"] = true;
        ThemeManager.Instance.ApplyTheme("classic", "teal", "standard");
    }

    private static MainWindow CreateMainWindow(string language, string logbookDir)
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        Set(window, "_uiMode", "full");
        Set(window, "uiLanguage", language);
        Set(window, "_startupRegistry", new FakeRegistry { Run = $"\"{Environment.ProcessPath}\" --autostart" });
        Set(window, "_startupStatus", new StartupStatus { State = StartupEntryState.Missing });
        Set(window, "_trayPolicy", new TrayAutomationPolicy());
        Set(window, "<SavedCustomAccents>k__BackingField", new Dictionary<string, string>());
        Set(window, "<ActiveTheme>k__BackingField", "classic");
        Set(window, "<ActiveAccent>k__BackingField", "teal");
        Set(window, "<ActiveCardStyle>k__BackingField", "standard");
        Set(window, "<ActiveAccentMode>k__BackingField", "standard");
        Set(window, "_autostartEnabled", true);
        Set(window, "_startInTray", true);
        Set(window, "appLogFilePath", Path.Combine(logbookDir, "review.log"));
        Set(window, "stateFilePath", Path.Combine(logbookDir, "review-state.dat"));
        window._tripLogbookOverride = new TripLogbookService(logbookDir);
        Set(window, "_ets2CityTranslations", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
        Set(window, "_atsCityTranslations", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
        return window;
    }

    private static void WriteFixtureTrips(string dir)
    {
        var logbook = new TripLogbookService(dir);
        var now = DateTime.UtcNow;
        (string from, string to, string cargo, float km)[] trips =
        {
            ("Berlin", "Rotterdam", "Electronics", 712.4f),
            ("Kraków", "Wien", "Machine parts", 438.9f),
            ("Lyon", "Barcelona", "Fresh fruit", 641.2f),
        };
        for (int i = 0; i < trips.Length; i++)
        {
            var t = trips[i];
            logbook.SaveTrip(new TripRecord
            {
                Origin = t.from, Destination = t.to, CargoName = t.cargo, DistanceKm = t.km,
                StartTimeUtc = now.AddHours(-30 * (i + 1)), EndTimeUtc = now.AddHours(-30 * (i + 1) + 9),
                Duration = TimeSpan.FromHours(8.5), ActiveDurationTicks = TimeSpan.FromHours(8.5).Ticks,
                AverageSpeedKmh = 74, MaxSpeedKmh = 92, Income = 18450, TotalFuelConsumedL = 241,
                AvgFuelConsumptionLPer100Km = 33.8f, TruckBrand = "Scania", TruckName = "S 730",
                GameType = "ETS", PlayMode = "Singleplayer"
            });
        }
    }

    private static void Pump() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    /// <summary>Saves a window as laid out (shadow margin included), or any element.</summary>
    private static void SavePng(FrameworkElement element, string path, double scale)
    {
        // Wait for the switch thumb animations before capturing the final state.
        Pump();
        Thread.Sleep(200);
        Pump();
        Visual visual = element is Window win ? (Visual)VisualTreeHelper.GetChild(win, 0) : element;
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(40, 44, 52)), null, new Rect(size));
        bitmap.Render(background);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement ui && ui.Visibility != Visibility.Visible) continue;
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static string Describe(FrameworkElement e) =>
        string.IsNullOrEmpty(e.Name) ? $"{e.GetType().Name}('{(e as TextBlock)?.Text ?? (e as ContentControl)?.Content}')" : e.Name;

    /// <summary>Text that does not fit: cut horizontally, or wrapped lines hidden.</summary>
    private static List<string> FindClippedText(FrameworkElement root)
    {
        var problems = new List<string>();
        foreach (var tb in Descendants(root).OfType<TextBlock>())
        {
            if (tb.ActualWidth <= 0 || string.IsNullOrWhiteSpace(tb.Text)) continue;
            if (tb.TemplatedParent is ComboBox || IsInComboBoxSelection(tb)) continue;
            var probe = new TextBlock { Text = tb.Text, FontSize = tb.FontSize, FontWeight = tb.FontWeight, FontFamily = tb.FontFamily, TextWrapping = tb.TextWrapping };
            probe.Measure(new Size(tb.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : tb.ActualWidth, double.PositiveInfinity));
            if (tb.TextWrapping == TextWrapping.NoWrap && probe.DesiredSize.Width > tb.ActualWidth + 1)
                problems.Add($"cut: {Describe(tb)} needs {probe.DesiredSize.Width:0} has {tb.ActualWidth:0}");
            if (probe.DesiredSize.Height > tb.ActualHeight + 1 && tb.Inlines.Count <= 1)
                problems.Add($"lines hidden: {Describe(tb)} needs {probe.DesiredSize.Height:0} has {tb.ActualHeight:0}");
        }
        return problems;
    }

    private static bool IsInComboBoxSelection(DependencyObject d)
    {
        for (var p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p))
            if (p is ComboBox) return true;
        return false;
    }

    /// <summary>Controls of one kind must have one height.</summary>
    private static List<string> FindMixedHeights(FrameworkElement root, Style actionButton, Style smallButton, Style configToggle, Style switchToggle)
    {
        var problems = new List<string>();
        foreach (var e in Descendants(root).OfType<FrameworkElement>())
        {
            if (e.ActualHeight <= 0) continue;
            double expected = e switch
            {
                ComboBox => 32,
                ToggleButton t when t.Style == configToggle => 28,
                ToggleButton t when t.Style == switchToggle => 26,
                Button b when b.Style == smallButton => 28,
                Button b when b.Style != null && b.Style.BasedOn == actionButton || b.Style == actionButton => 32,
                RadioButton => 32,
                _ => -1
            };
            if (expected > 0 && Math.Abs(e.ActualHeight - expected) > 0.5)
                problems.Add($"height: {Describe(e)} is {e.ActualHeight:0}, expected {expected}");
        }
        return problems;
    }

    /// <summary>Everything starts on one of the column guides of the tab.</summary>
    private static List<string> FindOffGuide(FrameworkElement tabContent, IEnumerable<FrameworkElement> elements, double[] guides)
    {
        var problems = new List<string>();
        foreach (var e in elements)
        {
            if (e.ActualWidth <= 0 || !e.IsVisible) continue;
            double x = e.TransformToAncestor(tabContent).Transform(new Point(0, 0)).X;
            if (!guides.Any(g => Math.Abs(g - x) < 0.6))
                problems.Add($"guide: {Describe(e)} starts at {x:0.#}, guides {string.Join("/", guides.Select(g => g.ToString("0.#")))}");
        }
        return problems;
    }

    private static FrameworkElement DetachPanel(SettingsWindow settings, string popupName, out Border host)
    {
        var popup = (Popup)settings.FindName(popupName);
        var panel = (FrameworkElement)popup.Child;
        popup.Child = null;
        host = new Border { Child = panel, Padding = new Thickness(16), Background = (Brush)settings.FindResource("WindowBackgroundBrush") };
        return panel;
    }

    [Fact]
    public void SettingsWindow_IsAligned_FitsSmallScreens_AndHasNoClippedText()
    {
        string outDir = Environment.GetEnvironmentVariable("TSW_SETTINGS_RENDER_DIR") ?? "";
        var report = new StringBuilder();
        var problems = new List<string>();
        Exception? error = null;

        var thread = new Thread(() =>
        {
            string data = Path.Combine(Path.GetTempPath(), "tsw-settings-review-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            try
            {
                EnsureApplicationResources();
                WriteFixtureTrips(data);

                foreach (var lang in new[] { "uk", "en" })
                foreach (var screen in new[] { ("normal", 0.0), ("small", 576.0) })   // 576 DIP: 1366x768 at 125 %
                {
                    var main = CreateMainWindow(lang, data);
                    var settings = new SettingsWindow(main) { Opacity = 0, ShowActivated = false, Left = 80, Top = 20, ShowInTaskbar = false };
                    settings.UpdateLocalization(lang == "uk");
                    settings.SetLanguage(lang);
                    settings.SetVersionText($"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}");
                    settings.SetSpeedWarningText("0");
                    settings.Show();
                    if (screen.Item2 > 0) settings.MaxHeight = screen.Item2 + 40 - 16;
                    Pump();

                    var root = (FrameworkElement)settings.Content;
                    var actionButton = (Style)settings.FindResource("ActionButtonStyle");
                    var smallButton = (Style)settings.FindResource("SmallButtonStyle");
                    var configToggle = (Style)settings.FindResource("ConfigToggleStyle");
                    var switchToggle = (Style)settings.FindResource("ModernSwitchToggleStyle");
                    string tag = $"{lang}-{screen.Item1}";

                    foreach (var (tabButton, contentName) in new[] { ("TabGeneralBtn", "TabGeneralContent"), ("TabAppearanceBtn", "TabAppearanceContent"), ("TabCloudBtn", "TabCloudContent"), ("TabLogbookBtn", "TabLogbookContent") })
                    {
                        ((RadioButton)settings.FindName(tabButton)).IsChecked = true;
                        Pump();
                        var content = (FrameworkElement)settings.FindName(contentName);
                        string where = $"{tag}/{contentName}";

                        var footer = (FrameworkElement)settings.FindName("SubscriptionFooter");
                        Assert.Equal(72, footer.ActualHeight, 1);
                        foreach (var (buttonName, minWidth) in new[] { ("BtnManageLicense", 88.0), ("BtnDonate", 112.0) })
                        {
                            var button = (FrameworkElement)settings.FindName(buttonName);
                            Assert.True(button.ActualWidth >= minWidth - 0.5, $"{where}: {buttonName} width {button.ActualWidth:0.#} < {minWidth:0.#}");
                            Assert.Equal(32, button.ActualHeight, 1);
                        }
                        problems.AddRange(FindClippedText(footer).Select(p => $"{where}/SubscriptionFooter: {p}"));
                        if (contentName == "TabAppearanceContent")
                        {
                            foreach (var (leftName, rightName) in new[] {
                                ("UIModeLabel", "AutoHideLabel"),
                                ("ScaleLabel", "ThemeLabel"),
                                ("ScaleSelector", "ThemeSelector"),
                                ("OpacityLabel", "AccentModeLabel"),
                                ("BtnOpacityConfig", "AccentModeSelector") })
                            {
                                var left = (FrameworkElement)settings.FindName(leftName);
                                var right = (FrameworkElement)settings.FindName(rightName);
                                Assert.Equal(left.TransformToAncestor(content).Transform(new Point()).Y,
                                    right.TransformToAncestor(content).Transform(new Point()).Y, 1);
                            }
                        }


                        problems.AddRange(FindClippedText(content).Select(p => $"{where}: {p}"));
                        problems.AddRange(FindMixedHeights(content, actionButton, smallButton, configToggle, switchToggle).Select(p => $"{where}: {p}"));

                        // The visible card stays inside the (simulated) screen; the content scrolls.
                        double card = root.ActualHeight;
                        if (screen.Item2 > 0 && card > screen.Item2 - 16 + 0.5)
                            problems.Add($"{where}: card {card:0} is higher than the screen {screen.Item2 - 16:0}");
                        if (content is ScrollViewer sv)
                        {
                            report.AppendLine($"{where}: card {card:0} DIP, content {sv.ExtentHeight:0}, visible {sv.ViewportHeight:0}, scroll {(sv.ScrollableHeight > 0 ? "on" : "off")}");
                            var stack = (FrameworkElement)sv.Content;
                            double right = (stack.ActualWidth - 16) / 2 + 16;
                            var starts = Descendants(stack).OfType<FrameworkElement>()
                                .Where(e => e is TextBlock { Style: not null } || e is ComboBox || (e is Button b && b.Style != null) || e is ToggleButton { Style: not null } && ((ToggleButton)e).Style != configToggle && ((ToggleButton)e).Style != switchToggle)
                                .Where(e => e.Parent is StackPanel || e.Parent is Grid && Grid.GetColumn(e) == 0);
                            problems.AddRange(FindOffGuide(stack, starts, new[] { 0.0, right }).Select(p => $"{where}: {p}"));
                        }
                        else report.AppendLine($"{where}: card {card:0} DIP");

                        if (outDir.Length > 0 && (screen.Item1 == "normal" || contentName == "TabGeneralContent" || contentName == "TabAppearanceContent"))
                            SavePng(settings, Path.Combine(outDir, $"{tag}-{contentName.Replace("Tab", "").Replace("Content", "").ToLowerInvariant()}.png"), 1.5);
                    }

                    if (screen.Item1 == "normal")
                    {
                        ((RadioButton)settings.FindName("TabAppearanceBtn")).IsChecked = true;
                        settings.SetUIMode("hud");
                        Pump();
                        var appearance = (FrameworkElement)settings.FindName("TabAppearanceContent");
                        problems.AddRange(FindClippedText(appearance).Select(p => $"{tag}/hud: {p}"));
                        if (outDir.Length > 0)
                            SavePng(settings, Path.Combine(outDir, $"{tag}-appearance-hud.png"), 1.5);
                        settings.SetUIMode("full");
                    }

                    // Logbook detail view of the first fixture trip.
                    var detail = typeof(SettingsWindow).GetMethod("ShowTripDetail", Any)!;
                    var trips = (System.Collections.IList)typeof(SettingsWindow).GetField("_currentTrips", Any)!.GetValue(settings)!;
                    if (trips.Count > 0 && screen.Item1 == "normal")
                    {
                        detail.Invoke(settings, new[] { trips[0] });
                        Pump();
                        problems.AddRange(FindClippedText((FrameworkElement)settings.FindName("LogbookDetailView")).Select(p => $"{tag}/logbook-detail: {p}"));
                        if (outDir.Length > 0) SavePng(settings, Path.Combine(outDir, $"{tag}-logbook-detail.png"), 1.5);
                    }

                    // Panels: same width rules, right-aligned under their button; checked detached from the screen.
                    if (screen.Item1 == "normal")
                    {
                        ((RadioButton)settings.FindName("TabGeneralBtn")).IsChecked = true;
                        settings.SyncAutostartPanel();
                        foreach (var popup in new[] { "SpeedWarningPopup", "SpeedLimiterPopup", "OpacityPopup", "HudModePopup" })
                        {
                            var panel = DetachPanel(settings, popup, out var host);
                            var shot = new Window { Content = host, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = 80, Top = 20 };
                            shot.Resources.MergedDictionaries.Add(settings.Resources);
                            shot.Show();
                            Pump();
                            problems.AddRange(FindClippedText(panel).Select(p => $"{tag}/{popup}: {p}"));
                            problems.AddRange(FindMixedHeights(panel, actionButton, smallButton, configToggle, switchToggle).Select(p => $"{tag}/{popup}: {p}"));
                            report.AppendLine($"{tag}/{popup}: {panel.ActualWidth:0} x {panel.ActualHeight:0} DIP");
                            if (outDir.Length > 0) SavePng(shot, Path.Combine(outDir, $"{tag}-panel-{popup.Replace("Popup", "").ToLowerInvariant()}.png"), 1.5);
                            shot.Close();
                        }
                    }
                    settings.Hide();
                }

                // The inline switches with a Supporter entitlement, without accessing token files.
                var license = LicenseManager.Instance;
                var tokenField = typeof(LicenseManager).GetField("_deviceToken", Any)!;
                var features = (System.Collections.Concurrent.ConcurrentDictionary<string, byte>)
                    typeof(LicenseManager).GetField("_features", Any)!.GetValue(license)!;
                var status = typeof(LicenseManager).GetProperty(nameof(LicenseManager.Status))!;
                var lastValidation = typeof(LicenseManager).GetProperty(nameof(LicenseManager.LastValidationTime))!;
                var oldToken = tokenField.GetValue(license);
                var oldStatus = status.GetValue(license);
                var oldValidation = lastValidation.GetValue(license);
                var expiry = typeof(LicenseManager).GetProperty(nameof(LicenseManager.ExpiresAt))!;
                var oldExpiry = expiry.GetValue(license);
                bool added = features.TryAdd(MainWindow.TrayAutomationFeature, 0);
                try
                {
                    tokenField.SetValue(license, "visual-review-placeholder");
                    status.SetValue(license, "active");
                    lastValidation.SetValue(license, DateTime.Now);
                    expiry.SetValue(license, DateTime.UtcNow.AddDays(10));
                    foreach (var lang in new[] { "uk", "en" })
                    {
                        var main = CreateMainWindow(lang, data);
                        Set(main, "_showOnGameStart", true);
                        Set(main, "_autostartEnabled", false);
                        Set(main, "_startInTray", false);
                        var settings = new SettingsWindow(main) { Opacity = 0, ShowActivated = false, Left = 80, Top = 20, ShowInTaskbar = false };
                        settings.UpdateLocalization(lang == "uk");
                        settings.SetLanguage(lang);
                        settings.SetVersionText($"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}");
                        settings.Show();
                        settings.SyncAutostartPanel();
                        Pump();
                        Assert.True(((ToggleButton)settings.FindName("AutostartShowToggle")).IsEnabled);
                        Assert.True(((ToggleButton)settings.FindName("AutostartHideToggle")).IsEnabled);
                        Assert.True(((Button)settings.FindName("BtnManageLicense")).ActualWidth >= 87.5);
                        Assert.True(((Button)settings.FindName("BtnDonate")).ActualWidth >= 111.5);
                        var subscriptionText = (TextBlock)settings.FindName("LicenseStatusText");
                        Assert.True(subscriptionText.ActualHeight < 20, "The subscription expiry must fit on one line.");
                        problems.AddRange(FindClippedText((FrameworkElement)settings.FindName("SubscriptionFooter")).Select(p => $"{lang}-supporter/SubscriptionFooter: {p}"));
                        var panel = (FrameworkElement)settings.FindName("AutostartPanel");
                        problems.AddRange(FindClippedText(panel).Select(p => $"{lang}-supporter/AutostartPanel: {p}"));
                        if (outDir.Length > 0)
                            SavePng(settings, Path.Combine(outDir, $"{lang}-normal-general-supporter.png"), 1.5);
                        settings.Hide();
                    }
                }
                finally
                {
                    tokenField.SetValue(license, oldToken);
                    status.SetValue(license, oldStatus);
                    lastValidation.SetValue(license, oldValidation);
                    expiry.SetValue(license, oldExpiry);
                    if (added) features.TryRemove(MainWindow.TrayAutomationFeature, out _);
                }
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                try { Directory.Delete(data, recursive: true); } catch { }
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();

        if (outDir.Length > 0)
        {
            File.WriteAllText(Path.Combine(outDir, "layout-report.txt"), report + Environment.NewLine + "Problems:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Panels_OpenUnderTheirButton_RightAligned_OrAboveWhenNoRoom()
    {
        var placements = SettingsWindow.PlaceUnderTargetRightAligned(new Size(340, 220), new Size(28, 28), new Point());

        Assert.Equal(new Point(28 - 340, 28), placements[0].Point);     // below, right edges aligned
        Assert.Equal(new Point(28 - 340, -220), placements[1].Point);   // above, when the screen ends
    }
}
