using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Tesseract.Managed.Reader.Settings;

namespace Tesseract.Managed.Reader;

// The size and the place of the window: the first start takes most of the working area of the main screen (the screen
// without the task bar or the dock), so that the caption is always visible; later starts bring back what the user left.
public partial class MainWindow
{
    // The share of the working area on the first start; the height is the inside of the window, the caption comes on top.
    private const double FirstWidthShare = 0.8;
    private const double FirstHeightShare = 0.72;

    // About the height of the caption and the menu frame, in units of the window: the window is centered with it.
    private const double CaptionGuess = 32;

    // The bounds of the window when it was last neither maximized nor minimized.
    private PixelPoint normalPosition_;
    private Size normalSize_;
    private DispatcherTimer? saveTimer_;

    private void PlaceWindow()
    {
        if (options_.Screenshot != null || options_.Batch)
        {
            // Screenshots are compared between runs, so they keep the size of the XAML.
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }
        WindowPlacement? saved = WindowPlacement.Load();
        if (saved == null || !Restore(saved))
        {
            PlaceFirstTime();
        }
        normalPosition_ = Position;
        normalSize_ = new Size(Width, Height);
        // The placement is also written a moment after each change, not only on close: a process that is ended from outside
        // does not close its window.
        saveTimer_ = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        saveTimer_.Tick += (_, _) =>
        {
            saveTimer_.Stop();
            // A minimized window would lose whether it was maximized; it is written when it comes back.
            if (WindowState != WindowState.Minimized)
            {
                SavePlacement();
            }
        };
        // A maximize moves and resizes the window before its state changes, so the bounds are taken a moment later.
        PositionChanged += (_, _) => PlacementChanged();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ClientSizeProperty || e.Property == WindowStateProperty)
            {
                PlacementChanged();
            }
        };
    }

    private bool Restore(WindowPlacement saved)
    {
        // The window comes back only if its caption is on a screen; a screen that was unplugged moves it to the first place.
        var caption = new PixelPoint(saved.X + 100, saved.Y + 10);
        Screen? screen = Screens.All.FirstOrDefault(s => s.WorkingArea.Contains(caption));
        if (screen == null)
        {
            return false;
        }
        PixelRect area = screen.WorkingArea;
        Width = Math.Max(MinWidth, Math.Min(saved.Width, area.Width / screen.Scaling));
        Height = Math.Max(MinHeight, Math.Min(saved.Height, area.Height / screen.Scaling));
        Position = new PixelPoint(saved.X, saved.Y);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (saved.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
        return true;
    }

    private void PlaceFirstTime()
    {
        Screen? screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen == null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }
        PixelRect area = screen.WorkingArea;
        double scaling = screen.Scaling;
        Width = Math.Max(MinWidth, area.Width * FirstWidthShare / scaling);
        Height = Math.Max(MinHeight, area.Height * FirstHeightShare / scaling);
        Position = new PixelPoint(area.X + (int)((area.Width - Width * scaling) / 2),
                                  area.Y + (int)((area.Height - (Height + CaptionGuess) * scaling) / 2));
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    private void PlacementChanged()
    {
        Dispatcher.UIThread.Post(RememberNormal, DispatcherPriority.Background);
        saveTimer_?.Stop();
        saveTimer_?.Start();
    }

    private void RememberNormal()
    {
        if (WindowState == WindowState.Normal && IsVisible)
        {
            normalPosition_ = Position;
            normalSize_ = ClientSize;
        }
    }

    private void SavePlacement()
    {
        if (options_.Screenshot != null || options_.Batch)
        {
            return;
        }
        new WindowPlacement
        {
            X = normalPosition_.X,
            Y = normalPosition_.Y,
            Width = normalSize_.Width,
            Height = normalSize_.Height,
            Maximized = WindowState == WindowState.Maximized,
        }.Save();
    }
}
