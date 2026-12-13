using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Views;

namespace Tesseract.Managed.Reader;

// The menu of the main window. It is a NativeMenu: macOS shows it in the menu bar of the system, Windows and Linux in the
// window (the NativeMenuBar of MainView.axaml). The shortcuts use Cmd on macOS and Ctrl elsewhere. The menu bar of macOS
// handles the shortcuts itself; NativeMenuBar only shows them, so elsewhere each one is also a key binding of the window.
public partial class MainView
{
    // The items that need an open book, or that are off while the book is recognized.
    private readonly List<(NativeMenuItem Item, bool Book, bool Idle)> conditional_ = new();
    private NativeMenuItem? recognizeItem_;

    // The action of each item, for the menu of the phone layout (the same items, shown by a button).
    private readonly Dictionary<NativeMenuItem, Action> menuActions_ = new();
    private NativeMenuItem? cancelItem_;
    private NativeMenuItem? blocksItem_;

    /// <summary>The menu; the window puts it on itself (macOS shows it in the menu bar of the system).</summary>
    public NativeMenu? Menu { get; private set; }

    private static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private void BuildMenu()
    {
        var exportMenu = new NativeMenu
        {
            Item("FB2 (FictionBook)...", null, () => ExportAsync(ExportFormat.Fb2), book: true, idle: true),
            Item("EPUB...", null, () => ExportAsync(ExportFormat.Epub), book: true, idle: true),
            Item("DOCX (Word)...", null, () => ExportAsync(ExportFormat.Docx), book: true, idle: true),
            Item("Searchable PDF...", null, ExportPdfAsync, book: true, idle: true),
        };
        var export = new NativeMenuItem("Export") { Menu = exportMenu };
        conditional_.Add((export, true, true));

        var file = new NativeMenu
        {
            Item("Open...", new KeyGesture(Key.O, Command), OpenFileAsync, idle: true),
            Item("Open Folder...", new KeyGesture(Key.O, Command | KeyModifiers.Shift), OpenFolderAsync, idle: true),
            new NativeMenuItemSeparator(),
            export,
        };
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsBrowser())
        {
            // macOS has Quit in the application menu; a page in the browser is closed with its tab.
            file.Add(new NativeMenuItemSeparator());
            file.Add(Item("Exit", null, () => { CloseHost(); return Task.CompletedTask; }));
        }

        recognizeItem_ = Item("Recognize All", new KeyGesture(Key.F5), () => RecognizeAllAsync(), book: true, idle: true);
        cancelItem_ = Item("Stop", new KeyGesture(Key.Escape), () => { recognizeCancel_?.Cancel(); return Task.CompletedTask; });
        var recognize = new NativeMenu
        {
            recognizeItem_,
            cancelItem_,
            Item("Recognize Page Again", null, () => RecognizeAgainAsync(all: false), book: true, idle: true),
            Item("Recognize All Again", null, () => RecognizeAgainAsync(all: true), book: true, idle: true),
            new NativeMenuItemSeparator(),
            Item("Languages...", new KeyGesture(Key.L, Command), ChooseLanguagesAsync, idle: true),
        };

        blocksItem_ = Item("Show Blocks", new KeyGesture(Key.B, Command), () =>
        {
            showBlocks_.IsChecked = showBlocks_.IsChecked != true;
            return Task.CompletedTask;
        });
        blocksItem_.ToggleType = MenuItemToggleType.CheckBox;
        blocksItem_.IsChecked = showBlocks_.IsChecked == true;
        showBlocks_.IsCheckedChanged += (_, _) => blocksItem_.IsChecked = showBlocks_.IsChecked == true;
        var view = new NativeMenu
        {
            Item("Zoom In", new KeyGesture(Key.OemPlus, Command), () => { zoom_.ZoomBy(1.4); return Task.CompletedTask; }),
            Item("Zoom Out", new KeyGesture(Key.OemMinus, Command), () => { zoom_.ZoomBy(1 / 1.4); return Task.CompletedTask; }),
            Item("Whole Page", new KeyGesture(Key.D0, Command), () => { zoom_.Reset(); return Task.CompletedTask; }),
            new NativeMenuItemSeparator(),
            blocksItem_,
            new NativeMenuItemSeparator(),
            Item("Previous Page", new KeyGesture(Key.PageUp, Command), () => { GoToPage(shownPage_ - 1); return Task.CompletedTask; }, book: true),
            Item("Next Page", new KeyGesture(Key.PageDown, Command), () => { GoToPage(shownPage_ + 1); return Task.CompletedTask; }, book: true),
            Item("First Page", new KeyGesture(Key.Home, Command), () => { GoToPage(0); return Task.CompletedTask; }, book: true),
            Item("Last Page", new KeyGesture(Key.End, Command), () => { GoToPage(int.MaxValue); return Task.CompletedTask; }, book: true),
        };

        var tools = new NativeMenu
        {
            Item(OperatingSystem.IsMacOS() ? "Preferences..." : "Settings...", new KeyGesture(Key.OemComma, Command), ShowSettingsAsync, idle: true),
        };
        var help = new NativeMenu
        {
            Item("Recognition Models (tessdata_fast)", null, () => { OpenUrl(TessdataFastUrl); return Task.CompletedTask; }),
            new NativeMenuItemSeparator(),
            Item("About Tesseract.Managed Reader", null, ShowAboutAsync),
        };

        var menu = new NativeMenu
        {
            new NativeMenuItem("File") { Menu = file },
            new NativeMenuItem("Recognize") { Menu = recognize },
            new NativeMenuItem("View") { Menu = view },
            new NativeMenuItem("Tools") { Menu = tools },
            new NativeMenuItem("Help") { Menu = help },
        };
        Menu = menu;
    }

    // A menu item; book: needs an open book, idle: not while the book is recognized.
    private NativeMenuItem Item(string header, KeyGesture? gesture, Func<Task> action, bool book = false, bool idle = false)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture };
        async void Run()
        {
            if (item.IsEnabled)
            {
                await action();
            }
        }
        item.Click += (_, _) => Run();
        menuActions_[item] = Run;
        if (gesture != null && !OperatingSystem.IsMacOS())
        {
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = new MenuCommand(Run) });
        }
        if (book || idle)
        {
            conditional_.Add((item, book, idle));
        }
        return item;
    }

    // The command of a key binding: runs the action of a menu item, which checks by itself whether the item is enabled.
    private sealed class MenuCommand(Action run) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => run();
    }

    private void UpdateMenu(bool hasBook, bool busy)
    {
        foreach ((NativeMenuItem item, bool book, bool idle) in conditional_)
        {
            item.IsEnabled = (!book || hasBook) && (!idle || !busy);
        }
        if (cancelItem_ != null)
        {
            cancelItem_.IsEnabled = busy;
        }
    }

    private async Task ShowAboutAsync()
    {
        static string VersionOf(Assembly assembly)
        {
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                             ?? assembly.GetName().Version?.ToString() ?? "?";
            // The commit hash that the SDK appends after '+'.
            int plus = version.IndexOf('+');
            return plus > 0 ? version[..plus] : version;
        }
        string text = "Tesseract.Managed Reader\n\n" +
                      "Turns scanned books into FB2, EPUB, DOCX, searchable PDF or text. A sample of Tesseract.Managed, " +
                      "a managed port of the Tesseract OCR engine: no native code.\n\n" +
                      $"Tesseract.Managed {VersionOf(typeof(OcrEngine).Assembly)}\n" +
                      $"Leptonica.Managed {VersionOf(typeof(Leptonica.Pix).Assembly)}\n" +
                      $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}";
        using var icon = AssetLoader.Open(new Uri("avares://Tesseract.Managed.Reader.App/Assets/icon.png"));
        await MessageDialog.Show(this, "About", text, new Bitmap(icon));
    }

    private void OpenUrl(string url)
    {
        _ = Host.Launcher.LaunchUriAsync(new Uri(url));
    }
}
