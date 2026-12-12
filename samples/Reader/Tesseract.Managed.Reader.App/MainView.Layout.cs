using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Tesseract.Managed.Reader;

// The layout for the width of the view. Wide (a desktop window): thumbnails, the page and its text side by side with a splitter.
// Narrow (a phone, or a narrow window): no thumbnails but back and forward under the page, the page or its text on the
// whole width (two tabs), the tool bar with icons only, and dialogs as wide as the screen.
public partial class MainView
{
    // Narrower than this, the view is laid out for a phone.
    private const double CompactWidth = 700;

    private Grid body_ = null!;
    private Control pagePane_ = null!, textPane_ = null!, thumbsPanel_ = null!, compactBar_ = null!, splitter_ = null!;
    private ToggleButton pageTab_ = null!, textTab_ = null!;
    private TextBlock pageNumber_ = null!;
    private bool compact_;

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private void SetUpLayout()
    {
        body_ = Find<Grid>("Body");
        pagePane_ = Find<Control>("PagePane");
        textPane_ = Find<Control>("TextPane");
        thumbsPanel_ = Find<Control>("ThumbsPanel");
        compactBar_ = Find<Control>("CompactBar");
        splitter_ = Find<GridSplitter>("Splitter");
        pageTab_ = Find<ToggleButton>("PageTab");
        textTab_ = Find<ToggleButton>("TextTab");
        pageNumber_ = Find<TextBlock>("PageNumber");

        Find<GridSplitter>("Splitter").DragCompleted += (_, _) =>
        {
            settings_.TextPanelWidth = Math.Round(body_.ColumnDefinitions[2].ActualWidth);
            settings_.Save();
        };
        pageTab_.Click += (_, _) => ShowTab(text: false);
        textTab_.Click += (_, _) => ShowTab(text: true);
        Find<Button>("PrevPageButton").Click += (_, _) => StepPage(-1);
        Find<Button>("NextPageButton").Click += (_, _) => StepPage(+1);
        SizeChanged += (_, e) => SetCompact(e.NewSize.Width < CompactWidth);
        SetCompact(false);
    }

    private void SetCompact(bool compact)
    {
        bool changed = compact != compact_;
        compact_ = compact;
        Classes.Set("compact", compact);
        thumbsPanel_.IsVisible = !compact;
        compactBar_.IsVisible = compact;
        splitter_.IsVisible = !compact;
        openFolderButton_.IsVisible = !compact;
        languageText_.IsVisible = !compact;
        // The colours of the blocks need no legend on a phone: the column stays narrow.
        legend_.IsVisible = !compact && showBlocks_.IsChecked == true;
        languageBox_.Width = compact ? 150 : 250;
        progress_.Width = compact ? 70 : 240;
        ShowTab(textTab_.IsChecked == true);
        if (changed)
        {
            // The items of the language box are as wide as the box.
            FillLanguageBox();
        }
    }

    // Wide: both panes, the text as wide as the user left it. Narrow: the chosen pane on the whole width.
    private void ShowTab(bool text)
    {
        pageTab_.IsChecked = !text;
        textTab_.IsChecked = text;
        ColumnDefinition page = body_.ColumnDefinitions[0];
        ColumnDefinition words = body_.ColumnDefinitions[2];
        if (!compact_)
        {
            pagePane_.IsVisible = true;
            textPane_.IsVisible = true;
            page.MinWidth = 300;
            page.Width = new GridLength(1, GridUnitType.Star);
            words.MinWidth = 220;
            words.Width = new GridLength(Math.Max(220, settings_.TextPanelWidth));
            return;
        }
        pagePane_.IsVisible = !text;
        textPane_.IsVisible = text;
        page.MinWidth = 0;
        words.MinWidth = 0;
        page.Width = text ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        words.Width = text ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void StepPage(int step)
    {
        if (book_ == null)
        {
            return;
        }
        int index = Math.Clamp(thumbs_.SelectedIndex + step, 0, book_.Items.Count - 1);
        thumbs_.SelectedIndex = index;
    }

    // "7 / 174" under the page on narrow screens.
    private void UpdatePageNumber()
    {
        pageNumber_.Text = book_ == null || shownPage_ < 0 ? "" : $"{shownPage_ + 1} / {book_.Items.Count}";
    }

    // A dialog is never wider or higher than the view (phones).
    private void FitDialog(Control dialog, ScrollViewer scroll)
    {
        dialog.MaxWidth = Math.Max(200, Bounds.Width - 72);
        scroll.MaxHeight = Math.Max(200, Bounds.Height - 120);
    }
}
