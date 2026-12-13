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
public sealed class SettingsDialog : Dialog
{
    private readonly AppSettings settings_;
    private readonly TextBox folder_ = new() { PlaceholderText = "Folder with the .traineddata files" };
    private readonly RadioButton fast_ = new() { Content = "Fast models (smaller, quicker, less accurate)", GroupName = "kind" };
    private readonly RadioButton best_ = new() { Content = "Best models (more accurate, slower)", GroupName = "kind" };
    private readonly TextBlock kindNote_ = new() { Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480 };
    private readonly NumericUpDown threads_ = new() { Minimum = 0, Maximum = 256, Value = 0, FormatString = "0", Width = 140 };
    private readonly CheckBox server_ = new()
    {
        Content = new TextBlock
        {
            Text = "Recognize on the server of this site (much faster; the page images are sent to it and not kept)",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 460,
        },
    };
    private readonly TextBlock found_ = new() { Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 480 };

    public SettingsDialog(AppSettings settings)
    {
        settings_ = settings;
        Title = "Settings";
        Width = 560;

        folder_.Text = settings.TessdataDir;
        server_.IsChecked = settings.UseServer;
        (settings.UseBestModels ? best_ : fast_).IsChecked = true;
        threads_.Value = settings.Threads;
        folder_.TextChanged += (_, _) => Refresh();

        var browse = new Button { Content = "Browse..." };
        browse.Click += async (_, _) =>
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage == null || !storage.CanPickFolder)
            {
                return;
            }
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with the models" });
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

        var threadsTitle = new TextBlock { Text = "Pages recognized at the same time", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        var threadsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { threads_, new TextBlock { Text = "0 = one per processor", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center } },
        };
        var panel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Kind of models", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) },
                fast_,
                best_,
                kindNote_,
                threadsTitle,
                threadsRow,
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
        // The browser recognizes on the server only (its .NET has one thread): the choice and the threads are for the desktop.
        if (OperatingSystem.IsBrowser())
        {
            panel.Children.Remove(threadsTitle);
            panel.Children.Remove(threadsRow);
        }
        else if (App.RemoteOcr != null)
        {
            panel.Children.Insert(0, server_);
            panel.Children.Insert(0, new TextBlock { Text = "Where to recognize", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        }
        // In the browser the models come from the site (fast with the page, best when chosen), so there is no folder to choose.
        if (!OperatingSystem.IsBrowser())
        {
            panel.Children.Insert(0, found_);
            panel.Children.Insert(0, FolderRow(browse));
            panel.Children.Insert(0, new TextBlock { Text = "Models (tessdata folder)", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        }
        Content = panel;
        Refresh();
    }

    // The folder box takes the width that the Browse button leaves.
    private DockPanel FolderRow(Button browse)
    {
        browse.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        return new DockPanel { Children = { browse, folder_ } };
    }

    private void Refresh()
    {
        string dir = folder_.Text ?? "";
        bool both = OperatingSystem.IsBrowser() || ModelFolder.HasBothKinds(dir);
        fast_.IsEnabled = both;
        best_.IsEnabled = both;
        kindNote_.Text = both ? "" : "The folder has one kind of models only, so this choice does not apply. To choose, put the " +
                                     "folders tessdata_fast and tessdata_best into it.";
        if (OperatingSystem.IsBrowser())
        {
            kindNote_.Text = "The pages are recognized on the server of this site; the best models are slower and a little more accurate.";
            return;
        }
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
        settings_.UseServer = server_.IsChecked == true;
        settings_.Threads = (int)(threads_.Value ?? 0);
        settings_.Save();
        Close(true);
    }
}
