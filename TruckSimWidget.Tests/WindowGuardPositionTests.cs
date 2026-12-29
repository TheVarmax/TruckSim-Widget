using System.Collections.Generic;
using System.Windows;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

// Rects are the visible card (not the transparent window around it), in DIPs.
public sealed class WindowGuardPositionTests
{
    private static readonly Rect Primary = new(0, 0, 1920, 1080);     // full monitor incl. taskbar
    private static readonly Rect Secondary = new(1920, 0, 2560, 1440); // second monitor to the right

    private static readonly List<Rect> OneMonitor = new() { Primary };
    private static readonly List<Rect> TwoMonitors = new() { Primary, Secondary };

    [Fact]
    public void FullyVisibleCard_IsLeftAlone()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(300, 200, 400, 300), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.None, fix);
        Assert.Equal(new Point(300, 200), pos);
    }

    [Theory]
    [InlineData(0, 0)]       // top-left corner
    [InlineData(1520, 0)]    // top-right corner
    [InlineData(0, 780)]     // bottom-left corner
    [InlineData(1520, 780)]  // bottom-right corner
    [InlineData(760, 0)]     // top edge
    public void CardFlushToEdge_IsLeftAlone_NoGap(double left, double top)
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(left, top, 400, 300), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.None, fix);
        Assert.Equal(new Point(left, top), pos);
    }

    [Fact]
    public void CardAFewPixelsPastTopEdge_IsMovedFlushToEdge()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(500, -3, 400, 300), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.Clamped, fix);
        Assert.Equal(new Point(500, 0), pos);
    }

    [Fact]
    public void CardPastTopLeftCorner_IsMovedFlushToCorner_NotReset()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(-8, -8, 400, 300), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.Clamped, fix);
        Assert.Equal(new Point(0, 0), pos);
    }

    [Fact]
    public void CardOverlappingBottomRight_IsMovedInside()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(1700, 900, 400, 300), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.Clamped, fix);
        Assert.Equal(new Point(1520, 780), pos);
    }

    [Fact]
    public void HudAtResetPositionOverlappingTaskbar_StaysUnchanged()
    {
        // ResetHudPosition: window Top = PrimaryScreenHeight - height - 20, card ~18 DIP inside.
        var hud = new Rect((1920 - 750) / 2.0, 1080 - 20 - 18 - 44, 750, 44);

        var fix = WindowGuard.SanitizeBounds(hud, OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.None, fix);
        Assert.Equal(hud.TopLeft, pos);
    }

    [Fact]
    public void HudFlushToBottomEdge_StaysUnchanged()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(600, 1080 - 44, 600, 44), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.None, fix);
        Assert.Equal(new Point(600, 1036), pos);
    }

    [Fact]
    public void CardSpanningTwoMonitors_IsMovedToTheOneItOverlapsMost()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(1800, 100, 400, 300), TwoMonitors, out var pos);

        Assert.Equal(WindowGuard.PositionFix.Clamped, fix);
        Assert.Equal(new Point(1920, 100), pos);
    }

    [Fact]
    public void CardFlushToSharedEdgeOnSecondMonitor_IsLeftAlone()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(1920, 0, 400, 300), TwoMonitors, out var pos);

        Assert.Equal(WindowGuard.PositionFix.None, fix);
        Assert.Equal(new Point(1920, 0), pos);
    }

    [Fact]
    public void CardOnDisconnectedMonitor_IsReset()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(3000, 200, 400, 300), OneMonitor, out _);

        Assert.Equal(WindowGuard.PositionFix.Reset, fix);
    }

    [Fact]
    public void HudPushedFarOffScreen_IsReset()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(-2500, 980, 600, 60), OneMonitor, out _);

        Assert.Equal(WindowGuard.PositionFix.Reset, fix);
    }

    [Theory]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.NaN)]
    [InlineData(double.PositiveInfinity, 100)]
    public void NonFinitePosition_IsReset(double left, double top)
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(left, top, 400, 300), OneMonitor, out _);

        Assert.Equal(WindowGuard.PositionFix.Reset, fix);
    }

    [Fact]
    public void CardLargerThanMonitor_IsAlignedToTopLeft()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(100, 100, 2400, 1200), OneMonitor, out var pos);

        Assert.Equal(WindowGuard.PositionFix.Clamped, fix);
        Assert.Equal(new Point(0, 0), pos);
    }

    [Fact]
    public void NoMonitors_IsReset()
    {
        var fix = WindowGuard.SanitizeBounds(new Rect(100, 100, 400, 300), new List<Rect>(), out _);

        Assert.Equal(WindowGuard.PositionFix.Reset, fix);
    }

    // ClampOffset is also what the drag (WM_MOVING) uses, in physical pixels.
    [Theory]
    [InlineData(100, 100, 0, 0)]      // inside: no shift
    [InlineData(0, 0, 0, 0)]          // flush to corner: no shift
    [InlineData(-5, 100, 5, 0)]       // past left edge
    [InlineData(100, -12, 0, 12)]     // past top edge
    [InlineData(1600, 100, -80, 0)]   // past right edge (card 400 wide)
    [InlineData(100, 800, 0, -20)]    // past bottom edge (card 300 tall)
    [InlineData(-30, -30, 30, 30)]    // past corner
    public void ClampOffset_KeepsCardInsideMonitor(double left, double top, double dx, double dy)
    {
        var offset = WindowGuard.ClampOffset(new Rect(left, top, 400, 300), Primary);

        Assert.Equal(dx, offset.X);
        Assert.Equal(dy, offset.Y);
    }
}
