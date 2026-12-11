using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>A small modal message with one or more buttons; the first one is the default, the last one also answers Escape.</summary>
public sealed class MessageWindow : Window
{
    private MessageWindow(string title, string text, IImage? picture, string[] buttons)
    {
        Title = title;
        Width = picture != null ? 600 : 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            int answer = i;
            var button = new Button { Content = buttons[i], MinWidth = 80, IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            button.Click += (_, _) => Close(answer);
            row.Children.Add(button);
        }
        Control body = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (picture != null)
        {
            // The picture in the top left corner, the text to the right of it.
            var image = new Image { Source = picture, Width = 128, Height = 128, VerticalAlignment = VerticalAlignment.Top };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            body.Margin = new Thickness(20, 0, 0, 0);
            Grid.SetColumn(body, 1);
            grid.Children.Add(image);
            grid.Children.Add(body);
            body = grid;
        }
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 14,
            Children = { body, row },
        };
    }

    /// <summary>Shows a message and waits for OK.</summary>
    public static Task Show(Window owner, string title, string text)
    {
        return Choose(owner, title, text, "OK");
    }

    /// <summary>Shows a message with a picture in its top left corner and waits for OK.</summary>
    public static Task Show(Window owner, string title, string text, IImage picture)
    {
        return new MessageWindow(title, text, picture, new[] { "OK" }).ShowDialog<int?>(owner);
    }

    /// <summary>Asks for a line of text; the text, or null if the user cancelled.</summary>
    public static async Task<string?> AskText(Window owner, string title, string label, string initial)
    {
        var box = new TextBox { Text = initial };
        var window = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) => window.Close(box.Text ?? "");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => window.Close(null);
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = label },
                box,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { ok, cancel },
                },
            },
        };
        window.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return await window.ShowDialog<string?>(owner);
    }

    /// <summary>Asks a question; true if the user pressed OK.</summary>
    public static async Task<bool> Ask(Window owner, string title, string text, string noButton)
    {
        return await Choose(owner, title, text, "OK", noButton) == 0;
    }

    /// <summary>Asks which of the buttons to take; the index of the button, or the last one if the window was closed.</summary>
    public static async Task<int> Choose(Window owner, string title, string text, params string[] buttons)
    {
        int? answer = await new MessageWindow(title, text, null, buttons).ShowDialog<int?>(owner);
        return answer ?? buttons.Length - 1;
    }
}
