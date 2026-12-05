using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Shamsa.Views;

/// <summary>Small modal prompt for one value (a password, a page list…). Returns null when cancelled.</summary>
internal static class InputDialog
{
    public static string? Ask(string title, string prompt, string initial = "", bool password = false, bool confirm = false)
    {
        var w = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowInTaskbar = true
        };
        ToolUi.Style(w);
        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(ToolUi.Label(prompt, 13.5));

        Control field;
        PasswordBox? pass = null, pass2 = null;
        TextBox? text = null;
        if (password)
        {
            pass = NewPassword();
            field = pass;
        }
        else
        {
            text = ToolUi.Input(initial);
            text.FlowDirection = FlowDirection.LeftToRight;
            field = text;
        }
        field.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(field);
        if (password && confirm)
        {
            stack.Children.Add(ToolUi.Label("تکرار رمز:", 12.5, ToolUi.Muted));
            pass2 = NewPassword();
            pass2.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(pass2);
        }
        var error = ToolUi.Label(string.Empty, 12, ToolUi.Danger);
        error.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(error);

        string? result = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        void Accept()
        {
            string value = password ? pass!.Password : text!.Text.Trim();
            if (value.Length == 0) { error.Text = "مقداری وارد نشده است."; return; }
            if (pass2 != null && pass2.Password != value) { error.Text = "دو رمز یکی نیستند."; return; }
            result = value;
            w.DialogResult = true;
        }
        buttons.Children.Add(ToolUi.Button("تأیید", primary: true, (_, _) => Accept()));
        buttons.Children.Add(ToolUi.Button("انصراف", onClick: (_, _) => w.DialogResult = false));
        stack.Children.Add(buttons);
        w.Content = stack;
        w.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
            else if (e.Key == Key.Escape) { e.Handled = true; w.DialogResult = false; }
        };
        w.Loaded += (_, _) => { field.Focus(); text?.SelectAll(); };
        return w.ShowDialog() == true ? result : null;
    }

    private static PasswordBox NewPassword() => new()
    {
        Padding = new Thickness(8, 6, 8, 6),
        Background = ToolUi.SurfaceHi,
        Foreground = ToolUi.Text,
        CaretBrush = ToolUi.Text,
        BorderBrush = ToolUi.Border,
        FlowDirection = FlowDirection.LeftToRight
    };
}
