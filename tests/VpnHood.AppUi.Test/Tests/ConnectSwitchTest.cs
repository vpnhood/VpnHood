using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.Controls;

namespace VpnHood.AppUi.Test.Tests;

// The large switch that connects: a tap switches it, and so does a finger that takes its knob past the middle, once each.
[TestClass]
public class ConnectSwitchTest : UiTestBase
{
    [TestMethod]
    [DataRow("none", 0, 0, 1, DisplayName = "a tap")]
    [DataRow("none", 90, 90, 1, DisplayName = "all the way")]
    [DataRow("none", 60, 60, 1, DisplayName = "past the middle")]
    [DataRow("none", 30, 30, 0, DisplayName = "a little way")]
    [DataRow("none", 90, 10, 0, DisplayName = "there and back")]
    [DataRow("connected", -90, -90, 1, DisplayName = "down again")]
    [DataRow("connected", 60, 60, 0, DisplayName = "up, where it is already")]
    public Task It_switches_once(string phase, double furthest, double end, int expected)
    {
        return RunUi(async () => {
            CreateApp();
            await StartUi(); // the look's shapes come with the UI
            var clickCount = 0;
            var control = new ConnectSwitch { Phase = phase };
            control.Click += (_, _) => clickCount++;
            var window = new Window { Width = 300, Height = 400, Content = control };
            window.Show();
            Settle();
            try {
                var knob = control.Knob.TranslatePoint(new Rect(control.Knob.Bounds.Size).Center, window) ??
                           throw new InvalidOperationException("The switch is in no window.");

                window.MouseDown(knob, MouseButton.Left);
                window.MouseMove(knob - new Point(0, furthest));
                window.MouseMove(knob - new Point(0, end));
                window.MouseUp(knob - new Point(0, end), MouseButton.Left);
                Settle();
                Assert.AreEqual(expected, clickCount);
            }
            finally {
                window.Close();
            }
        });
    }
}
