using DeskDeck.Agent;
using Xunit;

public class WindowMoverTests
{
    // the MacBook's own screen (main, with the menu bar) and an external monitor to its left, a little higher
    private static readonly DeskDisplay Laptop = new("1", "Built-in Retina Display", true, 0, 0, 1440, 900);
    private static readonly DeskDisplay External = new("2", "24B1W1G5", false, -1920, -254, 1920, 1080);

    [Fact]
    public void Place_KeepsTheDistanceFromTheTopLeftCorner()
    {
        var placed = WindowMover.Place((100, 120, 900, 600), Laptop, External);
        Assert.Equal((-1820, -134, 900, 600), placed);
    }

    [Fact]
    public void Place_StaysBelowTheMenuBarOnTheMainDisplay()
    {
        var placed = WindowMover.Place((-1920, -254, 900, 600), External, Laptop, top: 25);
        Assert.Equal((0, 25, 900, 600), placed);
    }

    [Fact]
    public void Place_ShrinksAWindowBiggerThanTheTarget()
    {
        // a full-size window on the 1920×1080 monitor goes onto the 1440×900 screen whole
        var placed = WindowMover.Place((-1920, -224, 1920, 1050), External, Laptop, top: 25);
        Assert.Equal((0, 25, 1440, 875), placed);
    }

    [Fact]
    public void Place_PullsAWindowBackOnScreen()
    {
        // near the right edge of the big monitor: on the smaller one it is pulled in so it stays whole
        var placed = WindowMover.Place((-400, 700, 600, 300), External, Laptop, top: 25);
        Assert.Equal((840, 600, 600, 300), placed);
    }

    [Theory]
    [InlineData(100, 100, 400, 300, "1")]
    [InlineData(-1500, 0, 800, 600, "2")]
    [InlineData(-300, 100, 600, 400, "1")]   // across the edge: its centre is on the laptop
    [InlineData(5000, 5000, 100, 100, "1")]  // off every monitor: the nearest one
    public void DisplayOf_IsTheMonitorUnderTheWindowsCentre(int x, int y, int w, int h, string expected) =>
        Assert.Equal(expected, WindowMover.DisplayOf([Laptop, External], x, y, w, h)?.Id);
}
