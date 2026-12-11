using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>A small message with one or more buttons; the first one is the default, the last one also answers Escape.</summary>
public sealed class MessageDialog : Dialog
{
    private MessageDialog(string title, string text, IImage? picture, string[] buttons)
    {
        Title = title;
        Width = picture != null ? 600 : 520;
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
        Content = new StackPanel { Spacing = 14, Children = { body, row } };
    }

    /// <summary>Shows a message and waits for OK.</summary>
    public static Task Show(IDialogHost host, string title, string text)
    {
        return Choose(host, title, text, "OK");
    }

    /// <summary>Shows a message with a picture in its top left corner and waits for OK.</summary>
    public static Task Show(IDialogHost host, string title, string text, IImage picture)
    {
        return host.ShowDialogAsync(new MessageDialog(title, text, picture, new[] { "OK" }));
    }

    /// <summary>Asks for a line of text; the text, or null if the user cancelled.</summary>
    public static async Task<string?> AskText(IDialogHost host, string title, string label, string initial)
    {
        var box = new TextBox { Text = initial };
        var dialog = new Dialog { Title = title, Width = 460 };
        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) => dialog.Close(box.Text ?? "");
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Content = new StackPanel
        {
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
        dialog.AttachedToVisualTree += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return await host.ShowDialogAsync(dialog) as string;
    }

    /// <summary>Asks a question; true if the user pressed OK.</summary>
    public static async Task<bool> Ask(IDialogHost host, string title, string text, string noButton)
    {
        return await Choose(host, title, text, "OK", noButton) == 0;
    }

    /// <summary>Asks which of the buttons to take; the index of the button, or the last one if the dialog was closed otherwise.</summary>
    public static async Task<int> Choose(IDialogHost host, string title, string text, params string[] buttons)
    {
        object? answer = await host.ShowDialogAsync(new MessageDialog(title, text, null, buttons));
        return answer as int? ?? buttons.Length - 1;
    }
}
