using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// Full position cycle on real windows of this desktop: place the card at a screen edge, hide to
// the tray, show again, change the HUD width, then a cold start that reads the saved state.
// Windows stay fully transparent and are never activated. With TSW_POSITION_REPORT set, the
// coordinates of every step are written to that file.
[Collection(SharedStateCollection.Name)]
public sealed class WindowPositionCycleTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const double HudScale = 1.15;   // BASE_SCALE at 100 %
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tsw-position-" + Guid.NewGuid().ToString("N"));
    private readonly StringBuilder _report = new();

    private static readonly JsonSerializerOptions StateJson = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = true
    };

    public WindowPositionCycleTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        string report = Environment.GetEnvironmentVariable("TSW_POSITION_REPORT") ?? "";
        if (report.Length > 0) File.AppendAllText(report, _report.ToString());
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ---------- harness ----------

    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Any)!.SetValue(target, value);
    private static object? Get(object target, string name) => target.GetType().GetField(name, Any)!.GetValue(target);
    private static void Call(object target, string name) => target.GetType().GetMethod(name, Any)!.Invoke(target, null);

    /// <summary>The widget's main window object without its UI, telemetry or user files.</summary>
    private MainWindow CreateMain()
    {
        var main = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        foreach (var name in new[] { "_savedMainLeft", "_savedMainTop", "_savedHudLeft", "_savedHudTop", "_savedHudCenterLeft", "_savedSettingsLeft", "_savedSettingsTop" })
            Set(main, name, double.NaN);
        foreach (var name in new[] { "_hudShowCurrentSpeed", "_hudShowMaxSpeed", "_hudShowDeliveryType" })
            Set(main, name, true);
        Set(main, "_uiMode", "hud");
        Set(main, "uiLanguage", "en");
        Set(main, "_cancelledJobs", new HashSet<string>());
        Set(main, "_jobStates", new Dictionary<string, MainWindow.JobState>());
        Set(main, "<SavedCustomAccents>k__BackingField", new Dictionary<string, string>());
        Set(main, "appLogFilePath", Path.Combine(_dir, "app_log.txt"));
        Set(main, "stateFilePath", Path.Combine(_dir, "state.dat"));
        main._gameStateRootOverride = _dir;
        return main;
    }

    private static HudWindow CreateHud(MainWindow main)
    {
        var hud = new HudWindow(main) { ShowActivated = false, ShowInTaskbar = false };
        hud.SetScale(HudScale);
        Set(main, "_hudWindow", hud);
        return hud;
    }

    private static void Pump() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private static Rect HudCard(HudWindow hud)
    {
        var at = hud.DataContainer.TransformToAncestor(hud).Transform(new Point(0, 0));
        return new Rect(hud.Left + at.X * 1, hud.Top + at.Y, hud.DataContainer.ActualWidth * HudScale, hud.DataContainer.ActualHeight * HudScale);
    }

    private string StateFile => Path.Combine(_dir, "state.dat");
    private MainWindow.AppState ReadState() => JsonSerializer.Deserialize<MainWindow.AppState>(File.ReadAllText(StateFile), StateJson)!;

    private void Log(string step, HudWindow hud)
    {
        var card = HudCard(hud);
        _report.AppendLine($"HUD  {step,-44} window {hud.Left,8:0.0},{hud.Top,7:0.0}  card {card.Left,8:0.0},{card.Top,7:0.0} {card.Width,5:0.0}x{card.Height,4:0.0}  centre {hud.GetTrueCenterLeft(),8:0.0}");
    }

    private void Log(string step, Window window, FrameworkElement card)
    {
        var at = card.TransformToAncestor(window).Transform(new Point(0, 0));
        _report.AppendLine($"MAIN {step,-44} window {window.Left,8:0.0},{window.Top,7:0.0}  card {window.Left + at.X,8:0.0},{window.Top + at.Y,7:0.0}");
    }

    private void LogSaved(string step, MainWindow.AppState state) =>
        _report.AppendLine($"     {step,-44} saved  main {state.Left:0.0},{state.Top:0.0}  hud {state.HudLeft:0.0},{state.HudTop:0.0} centre {state.HudCenterLeft:0.0}");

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
        if (error != null) ExceptionDispatchInfo.Capture(error is TargetInvocationException t && t.InnerException != null ? t.InnerException : error).Throw();
    }

    [Fact]
    public void SliderBurst_SavesOnceAndImmediateSaveFlushes()
    {
        RunSta(() =>
        {
            var main = CreateMain();
            for (int i = 0; i <= 85; i++)
            {
                Set(main, "windowOpacity", i / 100.0);
                Call(main, "ScheduleOpacitySave");
            }
            Assert.False(File.Exists(StateFile));
            RenderFor(400);
            Assert.Equal(0.85, ReadState().WindowOpacity);
            Set(main, "windowOpacity", 0.63);
            Call(main, "ScheduleOpacitySave");
            Call(main, "SaveState");
            Assert.False(((System.Windows.Threading.DispatcherTimer)Get(main,"_opacitySaveTimer")!).IsEnabled);
            Assert.Equal(0.63, ReadState().WindowOpacity);
        });
    }

    private static void RenderFor(int ms)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void HudTransitions_SettleAfterRapidChanges()
    {
        RunSta(() =>
        {
            var main = CreateMain();
            var hud = CreateHud(main);
            hud.Opacity = 0;
            hud.Show();
            var ticks = new List<double>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            void Frame(object? sender, EventArgs e) => ticks.Add(watch.Elapsed.TotalMilliseconds);
            try
            {
                RenderFor(90);
                CompositionTarget.Rendering += Frame;
                for (int i = 0; i < 32; i++)
                {
                    Set(main, "_hudShowCurrentSpeed", i % 2 == 1);
                    Set(main, "_hudShowMaxSpeed", i % 4 >= 2);
                    Set(main, "_hudShowDeliveryType", i % 8 >= 4);
                    hud.ApplyVisibilitySettings(true);
                    hud.UpdateData("In Menu", Brushes.White, $"{i} / 200 mi", i.ToString(), Brushes.White,
                        "50", "REAL", Brushes.Green);
                    RenderFor(45);
                }
                RenderFor(450);
                foreach (string id in new[] { "SpeedContainer", "MaxSpeedContainer", "TypeContainer" })
                {
                    var item = (FrameworkElement)hud.FindName(id);
                    Assert.Equal(Visibility.Visible, item.Visibility);
                    Assert.Equal(1, item.Opacity);
                    Assert.True(double.IsNaN(item.Width));
                    Assert.True(item.ActualWidth > 0);
                }
                Assert.Equal("31", ((TextBlock)hud.FindName("SpeedValue")).Text);
                var intervals = ticks.Zip(ticks.Skip(1), (a,b) => b-a).Order().ToArray();
                if (intervals.Length > 0)
                    _report.AppendLine($"HUD frames {ticks.Count}, median {intervals[intervals.Length/2]:0.0}ms, p95 {intervals[(int)(intervals.Length * 0.95)]:0.0}ms, max {intervals.Last():0.0}ms");
            }
            finally
            {
                CompositionTarget.Rendering -= Frame;
                hud.MarkClosingFromMainWindow();
                hud.Close();
            }
        });
    }

    [Fact]
    public void ReversedHudTransition_RestoresNaturalWidthAndOpacity()
    {
        RunSta(() =>
        {
            var main = CreateMain();
            var hud = CreateHud(main);
            hud.Opacity = 0;
            hud.Show();
            try
            {
                RenderFor(50);
                foreach (bool visible in new[] {false,true,false,true})
                {
                    Set(main, "_hudShowCurrentSpeed", visible);
                    hud.ApplyVisibilitySettings(true);
                    RenderFor(75);
                }
                RenderFor(400);
                var speed = (FrameworkElement)hud.FindName("SpeedContainer");
                Assert.Equal(Visibility.Visible, speed.Visibility);
                Assert.Equal(1, speed.Opacity);
                Assert.True(double.IsNaN(speed.Width));
                Assert.Equal(25, ((FrameworkElement)hud.FindName("SpeedSeparator")).Width);
                Set(main, "_hudShowCurrentSpeed", false);
                hud.ApplyVisibilitySettings(true);
                RenderFor(65);
                Set(main, "_hudShowCurrentSpeed", true);
                hud.ApplyVisibilitySettings(false);
                RenderFor(330);
                Assert.Equal(Visibility.Visible, speed.Visibility);
                Assert.True(speed.ActualWidth > 0);
            }
            finally { hud.MarkClosingFromMainWindow(); hud.Close(); }
        });
    }

    [Fact]
    public void ReversedCardTransition_EndsAtRequestedHeight()
    {
        RunSta(() =>
        {
            var main = CreateMain();
            Set(main, "_sectionTransitions", new Dictionary<FrameworkElement,System.Windows.Media.Animation.DoubleAnimation>());
            var card = new Grid { Children = { new Border { Height = 85 } } };
            var section = new StackPanel { Children = { card } };
            Set(main, "CollapsibleSection", section);
            var host = new Window { Width = 260, Height = 180, Content = section, ShowActivated = false,
                ShowInTaskbar = false, Opacity = 0 };
            host.Show();
            try
            {
                var method = typeof(MainWindow).GetMethod("AnimateElementVisibility", Any)!;
                void Show(bool visible) => method.Invoke(main, new object[]{card,visible,true,new Thickness(0,0,0,6),false});
                RenderFor(60);
                Show(false);
                RenderFor(140);
                Assert.InRange(card.ActualHeight, 0.1, 84.9);
                double previous = card.ActualHeight;
                Show(true);
                Assert.InRange(Math.Abs(card.ActualHeight - previous),0,1);
                RenderFor(405);
                Assert.Equal(Visibility.Visible, card.Visibility);
                Assert.Equal(85, card.ActualHeight);
                Assert.True(double.IsNaN(card.Height));
                Assert.Equal(1, card.Opacity);
                Assert.False(card.ClipToBounds);
                Show(false);
                RenderFor(400);
                Assert.Equal(Visibility.Collapsed, card.Visibility);
            }
            finally { host.Close(); }
        });
    }

    // ---------- loading ----------

    [Fact]
    public void Load_KeepsPositionsWhoseFrameIsOffScreenButCardIsOn()
    {
        // HUD card flush to the left edge: frame at -16 * 1.15. Main card flush to the top-left corner: frame at -16,-16.
        var saved = MainWindow.ReadSavedPositions(new MainWindow.AppState
        {
            Left = -16, Top = -16, HudLeft = -18.4, HudTop = 1000, HudCenterLeft = 296.3
        });

        Assert.Equal(-16, saved.MainLeft);
        Assert.Equal(-16, saved.MainTop);
        Assert.Equal(-18.4, saved.HudLeft);
        Assert.Equal(1000, saved.HudTop);
        Assert.Equal(296.3, saved.HudCenterLeft);

        // A position on a monitor that is not connected now is kept too (checked when shown).
        var faraway = MainWindow.ReadSavedPositions(new MainWindow.AppState { Left = 5000, Top = 300, HudLeft = 4800, HudTop = 900, HudCenterLeft = 5100 });
        Assert.Equal(5000, faraway.MainLeft);
        Assert.Equal(5100, faraway.HudCenterLeft);

        // Only non-numbers are dropped.
        var broken = MainWindow.ReadSavedPositions(new MainWindow.AppState { Left = double.NaN, Top = 10, HudLeft = double.NaN, HudTop = double.NaN, HudCenterLeft = 12 });
        Assert.True(double.IsNaN(broken.MainLeft));
        Assert.True(double.IsNaN(broken.HudCenterLeft));
    }

    [Fact]
    public void LegacyStateFile_MainPosition_IsKeptThroughJsonSaveAndRestart()
    {
        // Oldest state format: planned|driven|maxSpeed|race|left|top|...
        string legacy = string.Join("|", new[] { "500", "12.5", "90", "False", (-16.0).ToString(), (412.5).ToString(), "x", "y", "False", "" });
        File.WriteAllText(StateFile, legacy);

        // Load (as LoadState does for this format).
        Assert.True(MainWindow.TryReadLegacyPosition(File.ReadAllText(StateFile).Split('|'), out double left, out double top));
        var main = CreateMain();
        Set(main, "_savedMainLeft", left);
        Set(main, "_savedMainTop", top);
        _report.AppendLine($"MAIN legacy state.dat read                        position {left:0.0},{top:0.0}");

        // Saved as JSON.
        Call(main, "SaveState");
        Assert.StartsWith("{", File.ReadAllText(StateFile).TrimStart());
        var state = ReadState();
        LogSaved("legacy -> JSON saved", state);

        // Started again: the JSON state gives the same main window position.
        var again = MainWindow.ReadSavedPositions(state);
        _report.AppendLine($"MAIN legacy -> JSON -> restart                     position {again.MainLeft:0.0},{again.MainTop:0.0}");
        Assert.Equal(-16, again.MainLeft, 3);
        Assert.Equal(412.5, again.MainTop, 3);

        // Broken legacy values are not taken.
        Assert.False(MainWindow.TryReadLegacyPosition("1|2|3|4|left|top".Split('|'), out _, out _));
        Assert.False(MainWindow.TryReadLegacyPosition("1|2|3".Split('|'), out _, out _));
    }

    // ---------- HUD ----------

    [Fact]
    public void Hud_EdgePosition_SurvivesTray_WidthChange_AndColdAutostart()
    {
        RunSta(() =>
        {
            var wa = SystemParameters.WorkArea;
            _report.AppendLine($"Work area {wa.Left:0.0},{wa.Top:0.0} {wa.Width:0.0}x{wa.Height:0.0} DIP, DPI scale {VisualTreeHelper.GetDpi(new Border()).DpiScaleX:0.##}");

            // 1. First start, no saved position: HUD at the default place.
            var main = CreateMain();
            var hud = CreateHud(main);
            Call(main, "ShowHudAtSavedPosition");
            Log("1 first show, default", hud);

            // 2. The user drags the card flush to the bottom-left corner of the work area.
            var card = HudCard(hud);
            hud.Left += wa.Left - card.Left;
            hud.Top += wa.Bottom - card.Bottom;
            hud.KeepCurrentCenter();
            Call(main, "CommitHudPosition");          // end of the drag
            Log("2 user placed card at bottom-left edge", hud);
            // Windows sit on whole device pixels: within one physical pixel of the edge.
            Assert.InRange(HudCard(hud).Left - wa.Left, -0.75, 0.75);
            var saved = ReadState();
            LogSaved("2 saved after the drag", saved);
            Assert.True(saved.HudLeft < wa.Left);       // the frame is off screen, the card is not
            string savedJson = File.ReadAllText(StateFile);

            // From here on nothing moves the window by hand: only hide, content and show.
            double pixel = 1.0 / VisualTreeHelper.GetDpi(hud).DpiScaleX;   // one physical pixel in DIP
            var placedCard = HudCard(hud);
            string speedText = hud.SpeedValue.Text, distanceText = hud.DistanceInfo.Text;

            // 3. Hidden to the tray.
            hud.Hide();
            Call(main, "SaveState");                  // saving while hidden changes nothing
            Assert.Equal(savedJson, File.ReadAllText(StateFile));

            // 3b. While hidden the content gets wider.
            hud.SpeedValue.Text = "188";
            hud.DistanceInfo.Text = "1234 / 2345 km";

            // 4. Shown again (tray menu, double click or game start: one code path). The wider
            //    card stays on screen at the edge; the chosen centre is still the saved one.
            Call(main, "ShowHudAtSavedPosition");
            Pump();
            Log("4 shown from tray, wider content", hud);
            Assert.InRange(HudCard(hud).Left - wa.Left, -pixel, pixel);
            Assert.InRange(HudCard(hud).Bottom - wa.Bottom, -pixel, pixel);
            Assert.InRange(hud.TargetCenterLeft - saved.HudCenterLeft, -pixel, pixel);

            // 5. The content narrows back to what it was when the user placed the HUD: the card
            //    is exactly where the user put it again.
            hud.SpeedValue.Text = speedText;
            hud.DistanceInfo.Text = distanceText;
            hud.UpdateLayout();
            Pump();
            Log("5 narrowed back to the placed width", hud);
            Assert.InRange(HudCard(hud).Left - placedCard.Left, -pixel, pixel);
            Assert.InRange(HudCard(hud).Width - placedCard.Width, -pixel, pixel);
            Assert.InRange(hud.GetTrueCenterLeft() - saved.HudCenterLeft, -pixel, pixel);
            Assert.InRange(hud.Left - saved.HudLeft, -pixel, pixel);
            Call(main, "SaveState");
            Assert.Equal(savedJson, File.ReadAllText(StateFile));

            // 5b. The same away from the edge: the chosen centre is kept exactly.
            hud.PlaceAtCenter(wa.Left + wa.Width / 2, hud.Top);
            hud.UpdateLayout();
            double centre = hud.GetTrueCenterLeft();
            double width = HudCard(hud).Width;
            Log("5b moved to the middle (by the app)", hud);
            hud.DistanceInfo.Text = "12345 / 23456 km (detour)";
            hud.UpdateLayout();
            Pump();
            Log("5b width grew in the middle", hud);
            Assert.NotEqual(width, HudCard(hud).Width, 0);
            Assert.Equal(centre, hud.GetTrueCenterLeft(), 0);
            hud.DistanceInfo.Text = "0 / 0 km";
            hud.UpdateLayout();
            Pump();
            Log("5b width shrank in the middle", hud);
            Assert.Equal(centre, hud.GetTrueCenterLeft(), 0);
            Call(main, "SaveState");
            Assert.Equal(savedJson, File.ReadAllText(StateFile));   // app moves are never saved
            hud.MarkClosingFromMainWindow(); hud.Close();

            // 6. Cold start with --autostart: state read from disk, HUD shown from the tray later.
            var restarted = CreateMain();
            var loaded = MainWindow.ReadSavedPositions(ReadState());
            Set(restarted, "_savedHudLeft", loaded.HudLeft);
            Set(restarted, "_savedHudTop", loaded.HudTop);
            Set(restarted, "_savedHudCenterLeft", loaded.HudCenterLeft);
            var hud2 = CreateHud(restarted);
            Call(restarted, "ShowHudAtSavedPosition");
            Pump();
            Log("6 after cold --autostart, shown", hud2);
            Assert.Equal(saved.HudCenterLeft, hud2.GetTrueCenterLeft(), 0);
            Assert.InRange(HudCard(hud2).Left - wa.Left, -0.75, 0.75);
            Assert.False((bool)Get(restarted, "_hudPlacedTemporarily")!);
            Assert.Equal(wa.Bottom, HudCard(hud2).Bottom, 0);
            hud2.MarkClosingFromMainWindow(); hud2.Close();
        });
    }

    [Fact]
    public void Hud_SavedOnMissingMonitor_ShownOnPrimaryForNow_SavedPositionKept()
    {
        RunSta(() =>
        {
            var wa = SystemParameters.WorkArea;
            var main = CreateMain();
            // Saved on a second monitor to the right that is not connected at sign-in.
            double savedCentre = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 900;
            Set(main, "_savedHudCenterLeft", savedCentre);
            Set(main, "_savedHudLeft", savedCentre - 300);
            Set(main, "_savedHudTop", 700.0);
            var hud = CreateHud(main);

            Call(main, "ShowHudAtSavedPosition");
            Pump();
            Log("missing monitor: shown for now", hud);
            Assert.True(HudCard(hud).Left >= wa.Left && HudCard(hud).Right <= wa.Right + 0.5);
            Assert.True((bool)Get(main, "_hudPlacedTemporarily")!);

            // Saving (any SaveState in the app) keeps the position chosen on the other monitor.
            Call(main, "SaveState");
            var state = ReadState();
            LogSaved("missing monitor: saved", state);
            Assert.Equal(savedCentre, state.HudCenterLeft, 1);
            Assert.Equal(700, state.HudTop, 1);

            // Width changes keep the temporary place stable too.
            double centre = hud.GetTrueCenterLeft();
            hud.DistanceInfo.Text = "1234 / 2345 km";
            hud.UpdateLayout();
            Assert.Equal(centre, hud.GetTrueCenterLeft(), 0);
            hud.MarkClosingFromMainWindow(); hud.Close();
        });
    }

    // ---------- main window ----------

    /// <summary>Same structure as the main window: transparent window, card with a 16 px margin.</summary>
    private static (Window window, Border card) CreateMainLike()
    {
        var card = new Border { Width = 342, Height = 260, Margin = new Thickness(16), Background = Brushes.DimGray };
        var window = new Window
        {
            Content = card, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None,
            AllowsTransparency = true, Background = Brushes.Transparent, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        WindowGuard.Attach(window, card);
        return (window, card);
    }

    [Fact]
    public void MainWindow_EdgePosition_SurvivesTray_AndColdAutostart()
    {
        RunSta(() =>
        {
            var wa = SystemParameters.WorkArea;
            // Card flush to the top-right corner of the work area.
            double savedLeft = wa.Right - 342 - 16, savedTop = wa.Top - 16;
            var state = new MainWindow.AppState { Left = savedLeft, Top = savedTop };
            var saved = MainWindow.ReadSavedPositions(state);
            LogSaved("main: saved (card at top-right edge)", state);

            var (window, card) = CreateMainLike();
            var fix = WindowGuard.ShowAt(window, saved.MainLeft, saved.MainTop, () => WindowGuard.CenterOnPrimary(window));
            Log("main: start, shown", window, card);
            Assert.Equal(WindowGuard.PositionFix.None, fix);
            Assert.Equal(savedLeft, window.Left, 1);

            window.Hide();                                   // to the tray
            fix = WindowGuard.ShowAt(window, saved.MainLeft, saved.MainTop, () => WindowGuard.CenterOnPrimary(window));
            Log("main: shown from tray", window, card);
            Assert.Equal(WindowGuard.PositionFix.None, fix);
            Assert.Equal(savedLeft, window.Left, 1);
            Assert.Equal(savedTop, window.Top, 1);
            window.Close();

            // Cold start with --autostart in the tray, then shown.
            var cold = MainWindow.ReadSavedPositions(JsonSerializer.Deserialize<MainWindow.AppState>(JsonSerializer.Serialize(state, StateJson), StateJson)!);
            var (window2, card2) = CreateMainLike();
            fix = WindowGuard.ShowAt(window2, cold.MainLeft, cold.MainTop, () => WindowGuard.CenterOnPrimary(window2));
            Log("main: after cold --autostart, shown", window2, card2);
            Assert.Equal(WindowGuard.PositionFix.None, fix);
            Assert.Equal(savedLeft, window2.Left, 1);
            Assert.Equal(savedTop, window2.Top, 1);
            window2.Close();
        });
    }

    [Fact]
    public void MainWindow_SavedOnMissingMonitor_ShownOnPrimary_SavedPositionKept()
    {
        RunSta(() =>
        {
            var wa = SystemParameters.WorkArea;
            double farLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 600;
            var (window, card) = CreateMainLike();
            var fix = WindowGuard.ShowAt(window, farLeft, 200, () => WindowGuard.CenterOnPrimary(window));
            Log("main: missing monitor, shown for now", window, card);
            Assert.Equal(WindowGuard.PositionFix.Reset, fix);
            Assert.True(window.Left + 16 >= wa.Left && window.Left + 16 + 342 <= wa.Right + 0.5);
            window.Close();

            // The widget keeps the saved value: only a drag (CommitMainPosition) changes it.
            var main = CreateMain();
            Set(main, "_savedMainLeft", farLeft);
            Set(main, "_savedMainTop", 200.0);
            Set(main, "_mainPlacedTemporarily", true);
            Call(main, "SaveState");
            var state = ReadState();
            LogSaved("main: missing monitor, saved", state);
            Assert.Equal(farLeft, state.Left, 1);
            Assert.Equal(200, state.Top, 1);
        });
    }
}
