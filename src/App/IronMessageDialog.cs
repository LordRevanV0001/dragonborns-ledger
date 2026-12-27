using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DragonbornsLedger.App;

/// <summary>
/// Styled forged-iron replacement for the standard Windows MessageBox so dialogs match the rest of the app.
/// </summary>
public static class IronMessageDialog
{
    public static void Show(Window? owner, string title, string message)
        => ShowDialogCore(owner, title, message, "OK", null);

    public static bool ShowConfirm(Window? owner, string title, string message, string primaryText, string cancelText)
        => ShowDialogCore(owner, title, message, primaryText, cancelText);

    private static bool ShowDialogCore(Window? owner, string title, string message, string primaryText, string? cancelText)
    {
        var confirmed = false;
        var dialog = new Window
        {
            Title = title,
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 460,
            Background = new SolidColorBrush(Color.FromRgb(0x26, 0x29, 0x2a)),
            ShowInTaskbar = false
        };

        var outer = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x53, 0x5a, 0x5e)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = new SolidColorBrush(Color.FromRgb(0xee, 0xf0, 0xf1)),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        });

        stack.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromRgb(0xb4, 0xba, 0xbd)),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        if (!string.IsNullOrEmpty(cancelText))
        {
            var cancelBtn = new Button
            {
                Content = cancelText,
                MinWidth = 90,
                Margin = new Thickness(0, 0, 8, 0),
                Style = Application.Current.TryFindResource("IronTopButton") as Style,
                IsCancel = true,
                ToolTip = "Close this dialog without making changes."
            };
            cancelBtn.Click += (_, _) => dialog.Close();
            buttons.Children.Add(cancelBtn);
        }

        var primaryBtn = new Button
        {
            Content = primaryText,
            MinWidth = 90,
            Style = Application.Current.TryFindResource("IronTopButton") as Style,
            IsDefault = true,
            IsCancel = string.IsNullOrEmpty(cancelText),
            ToolTip = string.IsNullOrEmpty(cancelText) ? "Close this message." : $"Confirm: {primaryText}."
        };
        primaryBtn.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };
        buttons.Children.Add(primaryBtn);

        stack.Children.Add(buttons);
        outer.Child = stack;
        dialog.Content = outer;
        dialog.ShowDialog();
        return confirmed;
    }
}
