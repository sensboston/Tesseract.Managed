using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Tesseract.Managed.Reader.Settings;

namespace Tesseract.Managed.Reader.Views;

/// <summary>The settings: where the models are, fast or best, and how many pages are recognized at the same time.</summary>
public sealed class SettingsWindow : Window
{
    private readonly AppSettings settings_;
    private readonly TextBox folder_ = new() { MinWidth = 380, PlaceholderText = "Folder with the .traineddata files" };
    private readonly RadioButton fast_ = new() { Content = "Fast models (smaller, quicker)", GroupName = "kind" };
    private readonly RadioButton best_ = new() { Content = "Best models (slower, a little more accurate)", GroupName = "kind" };
    private readonly TextBlock kindNote_ = new() { Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480 };
    private readonly NumericUpDown threads_ = new() { Minimum = 0, Maximum = 256, Value = 0, FormatString = "0", Width = 140 };
    private readonly TextBlock found_ = new() { Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480 };

    public SettingsWindow(AppSettings settings)
    {
        settings_ = settings;
        Title = "Settings";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        folder_.Text = settings.TessdataDir;
        (settings.UseBestModels ? best_ : fast_).IsChecked = true;
        threads_.Value = settings.Threads;
        folder_.TextChanged += (_, _) => Refresh();

        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with the models" });
            string? path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (path != null)
            {
                folder_.Text = path;
            }
        };
        var ok = new Button { Content = "OK", MinWidth = 80, IsDefault = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true };
        cancel.Click += (_, _) => Close(false);

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Models (tessdata folder)", FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { folder_, browse } },
                found_,
                new TextBlock { Text = "Kind of models", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                fast_,
                best_,
                kindNote_,
                new TextBlock { Text = "Pages recognized at the same time", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { threads_, new TextBlock { Text = "0 = one per processor", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center } },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 10, 0, 0),
                    Children = { ok, cancel },
                },
            },
        };
        Refresh();
    }

    private void Refresh()
    {
        string dir = folder_.Text ?? "";
        bool both = ModelFolder.HasBothKinds(dir);
        fast_.IsEnabled = both;
        best_.IsEnabled = both;
        kindNote_.Text = both ? "" : "The folder has one kind of models only, so this choice does not apply. To choose, put the " +
                                     "folders tessdata_fast and tessdata_best into it.";
        string? models = ModelFolder.Resolve(dir, best_.IsChecked == true);
        if (models == null)
        {
            found_.Text = "No .traineddata files found. Get tessdata_fast from https://github.com/tesseract-ocr/tessdata_fast " +
                          "and choose the folder where you put it.";
        }
        else
        {
            IReadOnlyList<string> languages = ModelFolder.Languages(models);
            found_.Text = $"{languages.Count} languages: {string.Join(", ", languages.Take(14))}{(languages.Count > 14 ? " ..." : "")}";
        }
    }

    private void Accept()
    {
        settings_.TessdataDir = (folder_.Text ?? "").Trim();
        settings_.UseBestModels = best_.IsChecked == true;
        settings_.Threads = (int)(threads_.Value ?? 0);
        settings_.Save();
        Close(true);
    }
}
