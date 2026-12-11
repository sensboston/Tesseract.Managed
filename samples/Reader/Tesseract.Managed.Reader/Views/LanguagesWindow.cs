using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tesseract.Managed.Reader.Settings;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// The languages the text may contain: a list of the installed models with a check box each, remembered between sessions.
/// "Auto" lets the program choose among the ticked ones (among all if none is ticked); otherwise the ticked ones are used as
/// they are, for example rus+eng.
/// </summary>
public sealed class LanguagesWindow : Window
{
    private readonly AppSettings settings_;
    private readonly List<CheckBox> boxes_ = new();
    private readonly RadioButton auto_ = new() { GroupName = "mode" };
    private readonly RadioButton manual_ = new() { GroupName = "mode", Content = "Use the ticked languages as they are" };

    public LanguagesWindow(AppSettings settings, IReadOnlyList<string> installed, string detected)
    {
        settings_ = settings;
        Title = "Languages";
        Width = 420;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var list = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        foreach (string language in installed)
        {
            // The content is a TextBlock: a plain string would treat "_" in chi_sim as an access key mark.
            var box = new CheckBox { Content = new TextBlock { Text = language }, IsChecked = settings.ExpectedLanguages.Contains(language), Tag = language };
            boxes_.Add(box);
            list.Children.Add(box);
        }
        if (installed.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = "No models found. Choose the tessdata folder in Settings.", TextWrapping = TextWrapping.Wrap });
        }
        auto_.Content = new TextBlock
        {
            Text = "Auto: detect the language among the ticked ones (among all installed if none is ticked)",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
        };
        auto_.IsChecked = settings.AutoLanguage;
        manual_.IsChecked = !settings.AutoLanguage;

        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => Close(false);

        var scroll = new ScrollViewer { Content = list };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel },
        };
        var top = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "The text may contain these languages", FontWeight = FontWeight.SemiBold },
                auto_,
                manual_,
                new TextBlock { Text = detected.Length == 0 ? "" : "Detected for this book: " + detected, Opacity = 0.7 },
            },
        };
        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0), Child = scroll });
        Content = root;
    }

    private void Accept()
    {
        settings_.ExpectedLanguages = boxes_.Where(b => b.IsChecked == true).Select(b => (string)b.Tag!).ToList();
        settings_.AutoLanguage = auto_.IsChecked == true;
        settings_.Save();
        Close(true);
    }
}
