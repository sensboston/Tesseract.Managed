using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Tesseract.Managed.Reader;

// The window of the desktop head: it shows the MainView (the Reader itself), puts the menu of the view on itself and keeps
// its size and place between sessions (MainWindow.Placement.cs).
public partial class MainWindow : Window
{
    private readonly StartupOptions options_;
    private readonly MainView view_;

    // For the XAML previewer.
    public MainWindow() : this(new StartupOptions())
    {
    }

    public MainWindow(StartupOptions options)
    {
        options_ = options;
        AvaloniaXamlLoader.Load(this);
        view_ = new MainView(options);
        Content = view_;
        if (view_.Menu != null)
        {
            NativeMenu.SetMenu(this, view_.Menu);
        }
        PlaceWindow();
        if (options.Size is (int width, int height))
        {
            MinWidth = 200;
            Width = width;
            Height = height;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        SavePlacement();
        view_.Shutdown();
        base.OnClosed(e);
    }
}
