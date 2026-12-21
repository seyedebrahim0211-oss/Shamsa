using System.Windows;
using System.Windows.Controls;
using Shamsa.Views;
using Xunit;

namespace Shamsa.Tests;

public class LessonTests
{
    [Fact]
    public void BrowseSearchAndMoveSample()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var hub = new MainHubWindow(new HubActions { CreateDashboard = () => throw new InvalidOperationException() });
                hub.Navigate("lessons");
                var host = (ContentControl)typeof(MainHubWindow).GetField("_host", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(hub)!;
                var scroll = Assert.IsType<ScrollViewer>(host.Content);
                var root = Assert.IsType<StackPanel>(scroll.Content);
                root.Measure(new Size(650, double.PositiveInfinity));
                root.Arrange(new Rect(root.DesiredSize));
                var search = (TextBox)root.Children[1];
                var topics = (WrapPanel)root.Children[2];
                var body = (StackPanel)root.Children[3];
                Assert.Equal(9, topics.Children.Count);
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (Button item in topics.Children) Click(item);
                search.Text = "لوگو";
                Assert.Single(topics.Children.Cast<Button>());
                var lesson = (StackPanel)((Border)body.Children[0]).Child;
                var example = (StackPanel)lesson.Children[2];
                var frame = (Grid)example.Children[0];
                var positions = (WrapPanel)example.Children[2];
                var mark = (TextBlock)frame.Children[2];
                Assert.Equal(HorizontalAlignment.Right, mark.HorizontalAlignment);
                Click((Button)positions.Children[4]);
                Assert.Equal(HorizontalAlignment.Center, mark.HorizontalAlignment);
                search.Text = "xyz123";
                Assert.Empty(topics.Children.Cast<Button>());
                Click((Button)body.Children[1]);
                Assert.Equal(9, topics.Children.Count);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(error);
    }
}
