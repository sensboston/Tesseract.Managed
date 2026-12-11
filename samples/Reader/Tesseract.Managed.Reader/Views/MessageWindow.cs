using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tesseract.Managed.Reader.Views;

/// <summary>A small modal message with one or more buttons; the first one is the default, the last one also answers Escape.</summary>
public sealed class MessageWindow : Window
{
    private MessageWindow(string title, string text, string[] buttons)
    {
        Title = title;
        Width = 520;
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
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 14,
            Children = { new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, row },
        };
    }

    /// <summary>Shows a message and waits for OK.</summary>
    public static Task Show(Window owner, string title, string text)
    {
        return Choose(owner, title, text, "OK");
    }

    /// <summary>Asks a question; true if the user pressed OK.</summary>
    public static async Task<bool> Ask(Window owner, string title, string text, string noButton)
    {
        return await Choose(owner, title, text, "OK", noButton) == 0;
    }

    /// <summary>Asks which of the buttons to take; the index of the button, or the last one if the window was closed.</summary>
    public static async Task<int> Choose(Window owner, string title, string text, params string[] buttons)
    {
        int? answer = await new MessageWindow(title, text, buttons).ShowDialog<int?>(owner);
        return answer ?? buttons.Length - 1;
    }
}
