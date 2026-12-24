using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PsbbnManager;

/// <summary>Small message windows in the app's own look.</summary>
public static class Dialogs
{
    public static void Error(Window owner, string title, string detail) =>
        Show(owner, title, detail, L.T("Schließen", "Close"), null, false);

    public static void Info(Window owner, string title, string detail) =>
        Show(owner, title, detail, "OK", null, false);

    public static bool Confirm(Window owner, string title, string detail, string action, bool danger = false, string? cancel = null) =>
        Show(owner, title, detail, action, cancel ?? L.T("Abbrechen", "Cancel"), danger);

    private static bool Show(Window owner, string title, string detail, string action, string? cancel, bool danger)
    {
        var window = new Window
        {
            Owner = owner.IsVisible ? owner : null,
            Title = "PSBBN Manager",
            Style = (Style)Application.Current.Resources["AppWindow"],
            SizeToContent = SizeToContent.Height,
            Width = 480,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        Win32.DarkTitleBar(window);

        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        panel.Children.Add(new TextBlock
        {
            Text = title, Style = (Style)Application.Current.Resources["H2"], TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = detail, Style = (Style)Application.Current.Resources["Body"],
            Foreground = (Brush)Application.Current.Resources["Muted"], Margin = new Thickness(0, 10, 0, 0),
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0),
        };
        bool result = false;
        if (cancel != null)
        {
            var no = new Button { Content = cancel, IsCancel = true, Margin = new Thickness(0, 0, 8, 0), MinWidth = 96 };
            buttons.Children.Add(no);
        }
        var yes = new Button
        {
            Content = action, IsDefault = !danger, MinWidth = 96,
            Style = (Style)Application.Current.Resources[danger ? "DangerButton" : "Primary"],
            IsCancel = cancel == null,
        };
        yes.Click += (_, _) => { result = true; window.Close(); };
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);

        window.Content = panel;
        window.ShowDialog();
        return result;
    }
}
