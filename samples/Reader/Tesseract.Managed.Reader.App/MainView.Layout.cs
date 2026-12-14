using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;

namespace Tesseract.Managed.Reader;

// The layout for the width of the view.
//
// Wide (a desktop window, a tablet): the menu and the tool bar, thumbnails on the left, the page and its text side by side with
// a splitter between them.
//
// Narrow (a phone): a menu button, Open and the name of the book at the top, then three tabs: Pages (the thumbnails as a grid;
// a tap opens the page), Page and Text (one page on the whole width; a swipe goes to the next or the previous page). At the
// bottom one big button for what comes next: open a book, recognize it, stop, export.
public partial class MainView
{
    // Narrower than this, the view is laid out for a phone.
    private const double CompactWidth = 700;

    private enum Tab { Pages, Page, Text }

    private Grid body_ = null!;
    private Control pagePane_ = null!, textPane_ = null!, thumbsPanel_ = null!, splitter_ = null!;
    private Control menuBar_ = null!, toolbar_ = null!, compactTop_ = null!, actionBar_ = null!;
    private ToggleButton pagesTab_ = null!, pageTab_ = null!, textTab_ = null!;
    private Button? actionButton_;
    private TextBlock pageNumber_ = null!, bookName_ = null!;
    private bool compact_;
    private Tab tab_ = Tab.Page;

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private void SetUpLayout()
    {
        body_ = Find<Grid>("Body");
        pagePane_ = Find<Control>("PagePane");
        textPane_ = Find<Control>("TextPane");
        thumbsPanel_ = Find<Control>("ThumbsPanel");
        splitter_ = Find<GridSplitter>("Splitter");
        menuBar_ = Find<Control>("MenuBar");
        toolbar_ = Find<Control>("Toolbar");
        compactTop_ = Find<Control>("CompactTop");
        actionBar_ = Find<Control>("ActionBar");
        pagesTab_ = Find<ToggleButton>("PagesTab");
        pageTab_ = Find<ToggleButton>("PageTab");
        textTab_ = Find<ToggleButton>("TextTab");
        actionButton_ = Find<Button>("ActionButton");
        pageNumber_ = Find<TextBlock>("PageNumber");
        bookName_ = Find<TextBlock>("BookName");

        Find<GridSplitter>("Splitter").DragCompleted += (_, _) =>
        {
            settings_.TextPanelWidth = Math.Round(body_.ColumnDefinitions[2].ActualWidth);
            settings_.Save();
        };
        pagesTab_.Click += (_, _) => ShowTab(Tab.Pages);
        pageTab_.Click += (_, _) => ShowTab(Tab.Page);
        textTab_.Click += (_, _) => ShowTab(Tab.Text);
        Find<Button>("CompactOpenButton").Click += async (_, _) => await OpenFileAsync();
        Find<Button>("MenuButton").Click += (sender, _) => ShowPhoneMenu((Control)sender!);
        actionButton_.Click += async (_, _) => await RunActionAsync();
        // A tap on a thumbnail of the Pages tab opens that page.
        thumbs_.Tapped += (_, _) =>
        {
            if (compact_ && tab_ == Tab.Pages && thumbs_.SelectedIndex >= 0)
            {
                ShowTab(Tab.Page);
            }
        };
        if (App.TouchSwipes)
        {
            // The browser head reports the swipes (from the touch events of the page): on the page and on its text.
            App.Swiped = direction => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                // Not while a zoomed page is dragged around.
                if (tab_ == Tab.Text || (tab_ == Tab.Page && zoom_.Scale <= 1))
                {
                    StepPage(-direction);
                }
            });
        }
        else
        {
            zoom_.Swiped += direction => StepPage(-direction);
            AddSwipe(textPane_);
        }
        // A tap on the upper half of the page goes back, on the lower half forward.
        zoom_.Tapped += down => StepPage(down < 0.5 ? -1 : +1);
        Find<Button>("PreviousPageButton").Click += (_, _) => StepPage(-1);
        Find<Button>("NextPageButton").Click += (_, _) => StepPage(+1);
        SizeChanged += (_, e) => SetCompact(e.NewSize.Width < CompactWidth);
        ApplyLayout();
    }

    private void SetCompact(bool compact)
    {
        if (compact == compact_)
        {
            return;
        }
        compact_ = compact;
        ApplyLayout();
        // The items of the language box are as wide as the box.
        FillLanguageBox();
    }

    private void ApplyLayout()
    {
        menuBar_.IsVisible = !compact_;
        toolbar_.IsVisible = !compact_;
        compactTop_.IsVisible = compact_;
        actionBar_.IsVisible = compact_;
        splitter_.IsVisible = !compact_;
        // The colours of the blocks need no legend on a phone: the column of the page stays narrow.
        legend_.IsVisible = !compact_ && showBlocks_.IsChecked == true;
        // The theme gives a progress bar a minimum width of 200 (MinWidth is 0 in the view). On a phone the bar takes what the
        // short status leaves of the row; on the desktop it stands at the right, 240 wide.
        progress_.Width = compact_ ? double.NaN : 240;
        progress_.HorizontalAlignment = compact_ ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        // Some air between the status and the bar of a phone.
        status_.Margin = new Thickness(0, 0, compact_ ? 28 : 12, 0);
        // The thumbnails: a column on the desktop, a grid of the whole width on a phone.
        thumbs_.ItemsPanel = compact_
            ? new FuncTemplate<Panel?>(() => new WrapPanel { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center })
            : new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        ShowTab(tab_);
        UpdateAction();
    }

    private void ShowTab(Tab tab)
    {
        tab_ = tab;
        pagesTab_.IsChecked = tab == Tab.Pages;
        pageTab_.IsChecked = tab == Tab.Page;
        textTab_.IsChecked = tab == Tab.Text;
        ColumnDefinition page = body_.ColumnDefinitions[0];
        ColumnDefinition words = body_.ColumnDefinitions[2];
        if (!compact_)
        {
            thumbsPanel_.IsVisible = true;
            thumbsPanel_.Width = 124;
            DockPanel.SetDock(thumbsPanel_, Dock.Left);
            body_.IsVisible = true;
            pagePane_.IsVisible = true;
            textPane_.IsVisible = true;
            page.MinWidth = 300;
            page.Width = new GridLength(1, GridUnitType.Star);
            words.MinWidth = 220;
            words.Width = new GridLength(Math.Max(220, settings_.TextPanelWidth));
            return;
        }
        thumbsPanel_.IsVisible = tab == Tab.Pages;
        thumbsPanel_.Width = double.NaN;
        // On top, so that the grid of the thumbnails takes the whole width.
        DockPanel.SetDock(thumbsPanel_, Dock.Top);
        body_.IsVisible = tab != Tab.Pages;
        pagePane_.IsVisible = tab == Tab.Page;
        textPane_.IsVisible = tab == Tab.Text;
        page.MinWidth = 0;
        words.MinWidth = 0;
        page.Width = tab == Tab.Page ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        words.Width = tab == Tab.Text ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void StepPage(int step)
    {
        if (book_ != null && compact_)
        {
            thumbs_.SelectedIndex = Math.Clamp(thumbs_.SelectedIndex + step, 0, book_.Items.Count - 1);
        }
    }

    // A swipe over the text of a page goes to the next or the previous page too (the text scrolls up and down).
    private void AddSwipe(Control control)
    {
        // As soon as the drag is long enough, not on the release: a phone browser may take the finger over and not report it.
        Point? start = null;
        control.AddHandler(PointerPressedEvent, (_, e) => start = e.GetPosition(control), handledEventsToo: true);
        control.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (start is Point from && compact_)
            {
                Vector moved = e.GetPosition(control) - from;
                if (Math.Abs(moved.X) > 60 && Math.Abs(moved.X) > 2 * Math.Abs(moved.Y))
                {
                    start = null;
                    StepPage(moved.X < 0 ? +1 : -1);
                }
            }
        }, handledEventsToo: true);
        control.AddHandler(PointerReleasedEvent, (_, e) => start = null, handledEventsToo: true);
    }

    // "7 / 174" at the bottom, and the name of the book at the top (phones).
    private void UpdatePageNumber()
    {
        pageNumber_.Text = book_ == null || shownPage_ < 0 ? "" : $"{shownPage_ + 1} / {book_.Items.Count}";
        bookName_.Text = book_ == null ? "Tesseract.Managed Reader" : bookTitle_;
    }

    // The big button of the phone layout: the next step for the book.
    private void UpdateAction()
    {
        if (actionButton_ == null)
        {
            return;
        }
        bool busy = recognizeCancel_ != null;
        actionButton_.Content = book_ == null ? "Open a book"
                                : busy ? "Stop"
                                : book_.Results.Count < book_.Items.Count ? "Recognize"
                                : "Export...";
        UpdatePageNumber();
    }

    private async System.Threading.Tasks.Task RunActionAsync()
    {
        if (book_ == null)
        {
            await OpenFileAsync();
        }
        else if (recognizeCancel_ != null)
        {
            recognizeCancel_.Cancel();
        }
        else if (book_.Results.Count < book_.Items.Count)
        {
            await RecognizeAllAsync();
        }
        else if (actionButton_ != null)
        {
            exportButton_.Flyout?.ShowAt(actionButton_);
        }
        UpdateAction();
    }

    // The menu of the desktop from one button: the same items, made into a flyout when it is opened (their state may change).
    // The View menu is left out: zoom and pages are gestures on a phone.
    private void ShowPhoneMenu(Control button)
    {
        if (Menu == null)
        {
            return;
        }
        var flyout = new MenuFlyout();
        foreach (NativeMenuItemBase top in Menu.Items)
        {
            if (top is NativeMenuItem { Menu: { } sub } group && group.Header != "View")
            {
                if (flyout.Items.Count > 0)
                {
                    flyout.Items.Add(new Separator());
                }
                foreach (object item in sub.Items.Select(ToMenuItem).OfType<MenuItem>())
                {
                    flyout.Items.Add(item);
                }
            }
        }
        flyout.ShowAt(button);
    }

    private object? ToMenuItem(NativeMenuItemBase native)
    {
        if (native is not NativeMenuItem item)
        {
            return null;
        }
        var menuItem = new MenuItem { Header = item.Header, IsEnabled = item.IsEnabled };
        if (item.Menu != null)
        {
            foreach (object? child in item.Menu.Items.Select(ToMenuItem))
            {
                if (child != null)
                {
                    menuItem.Items.Add(child);
                }
            }
        }
        else if (menuActions_.TryGetValue(item, out Action? run))
        {
            menuItem.Click += (_, _) => run();
        }
        return menuItem;
    }

    // A dialog is never wider or higher than the view (phones).
    private void FitDialog(Control dialog, ScrollViewer scroll)
    {
        dialog.MaxWidth = Math.Max(200, Bounds.Width - 72);
        scroll.MaxHeight = Math.Max(200, Bounds.Height - 120);
    }
}
