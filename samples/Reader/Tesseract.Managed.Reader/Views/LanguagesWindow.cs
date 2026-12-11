using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tesseract.Managed.Reader.Settings;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// All the installed languages with a check box each, by name, with a filter for long lists. The ticked ones are either the
/// languages the automatic choice picks from (all installed if none is ticked) or the languages to use as they are, in the
/// order they were ticked: the first one is the main language of the text.
/// </summary>
public sealed class LanguagesWindow : Window
{
    private readonly AppSettings settings_;
    private readonly List<CheckBox> boxes_ = new();
    private readonly List<string> ticked_;
    private readonly RadioButton auto_ = new() { GroupName = "mode" };
    private readonly RadioButton manual_ = new() { GroupName = "mode" };

    public LanguagesWindow(AppSettings settings, IReadOnlyList<string> installed, string detected)
    {
        settings_ = settings;
        Title = "Languages";
        Width = 440;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        ticked_ = (settings.AutoLanguage ? settings.ExpectedLanguages : settings.ManualLanguages).Where(installed.Contains).ToList();
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        foreach (string language in installed.OrderBy(LanguageNames.Of, StringComparer.CurrentCultureIgnoreCase))
        {
            // The content is a TextBlock: a plain string would treat "_" in chi_sim as an access key mark.
            var box = new CheckBox
            {
                Content = new TextBlock { Text = $"{LanguageNames.Of(language)}  ({language})" },
                IsChecked = ticked_.Contains(language),
                Tag = language,
            };
            box.IsCheckedChanged += (_, _) =>
            {
                ticked_.Remove(language);
                if (box.IsChecked == true)
                {
                    ticked_.Add(language);
                }
            };
            boxes_.Add(box);
            list.Children.Add(box);
        }
        if (installed.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = "No models found. Choose the tessdata folder in Settings.", TextWrapping = TextWrapping.Wrap });
        }

        var filter = new TextBox { PlaceholderText = "Find a language" };
        filter.TextChanged += (_, _) =>
        {
            string text = filter.Text?.Trim() ?? "";
            foreach (CheckBox box in boxes_)
            {
                box.IsVisible = text.Length == 0 ||
                                ((TextBlock)box.Content!).Text!.Contains(text, StringComparison.CurrentCultureIgnoreCase);
            }
        };

        auto_.Content = new TextBlock { Text = "Autoselect from the ticked languages (from all if none is ticked)", TextWrapping = TextWrapping.Wrap };
        manual_.Content = new TextBlock { Text = "Use the ticked languages, the first ticked is the main one", TextWrapping = TextWrapping.Wrap };
        auto_.IsChecked = settings.AutoLanguage;
        manual_.IsChecked = !settings.AutoLanguage;

        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => Close(false);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { ok, cancel },
        };
        var top = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8), Children = { auto_, manual_ } };
        if (detected.Length > 0)
        {
            top.Children.Add(new TextBlock { Text = "Detected for this book: " + detected, Opacity = 0.7 });
        }
        top.Children.Add(filter);
        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Child = new ScrollViewer { Content = list } });
        Content = root;
    }

    private void Accept()
    {
        if (auto_.IsChecked == true)
        {
            settings_.AutoLanguage = true;
            settings_.ExpectedLanguages = ticked_.ToList();
        }
        else
        {
            if (ticked_.Count == 0)
            {
                // Nothing to use: the window stays open.
                return;
            }
            settings_.ChooseManual(ticked_);
        }
        settings_.Save();
        Close(true);
    }
}
