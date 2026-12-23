using System.Windows;
using System.Windows.Data;

namespace Shamsa.Views;

/// <summary>
/// Persian windows with the usual caption: the content runs right to left, the close, maximise and minimise buttons
/// stay on the right. A window that is itself right-to-left gets a mirrored caption with the buttons on the left.
/// </summary>
internal static class RtlWindow
{
    private static readonly DependencyProperty RootProperty = DependencyProperty.RegisterAttached("Root", typeof(object), typeof(RtlWindow),
        new PropertyMetadata(null, (_, e) =>
        {
            if (e.NewValue is FrameworkElement root && root.ReadLocalValue(FrameworkElement.FlowDirectionProperty) == DependencyProperty.UnsetValue)
                root.FlowDirection = FlowDirection.RightToLeft;
        }));

    /// <summary>Works for content set before or after this call; content that chose its own direction keeps it.</summary>
    public static T Use<T>(T window) where T : Window
    {
        window.FlowDirection = FlowDirection.LeftToRight;
        BindingOperations.SetBinding(window, RootProperty, new Binding(nameof(Window.Content)) { Source = window, Mode = BindingMode.OneWay });
        return window;
    }
}
