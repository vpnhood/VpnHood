using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using VpnHood.AppUi.Avalonia.Classic.Controls;

namespace VpnHood.AppUi.Test.Tests;

// The box that draws a page smaller where it has less height than the page needs.
[TestClass]
public class FitBoxTest : UiTestBase
{
    [TestMethod]
    [DataRow(800, 0, 1.0, 800, DisplayName = "room to spare")]
    [DataRow(400, 0, 1.0, 400, DisplayName = "just enough")]
    [DataRow(200, 0, 0.5, 400, DisplayName = "half of what it needs")]
    [DataRow(400, 100, 0.8, 500, DisplayName = "no headroom")]
    [DataRow(0, 0, 1.0, 400, DisplayName = "a hidden window")]
    public Task A_child_is_drawn_smaller_only_where_it_needs_more_height(double height, double headroom, double share, double childHeight)
    {
        return RunUi(() => {
            var child = new Border { MinHeight = 400 };
            var box = new FitBox { Headroom = headroom, Child = child };
            box.Measure(new Size(300, height));
            box.Arrange(new Rect(0, 0, 300, height));

            Assert.AreEqual(share, (child.RenderTransform as ScaleTransform)?.ScaleY ?? 1, 0.001);
            Assert.AreEqual(childHeight, child.Bounds.Height, 0.001);
            Assert.AreEqual(300 / share, child.Bounds.Width, 0.001, "The child does not fill the width.");
            return Task.CompletedTask;
        });
    }
}
