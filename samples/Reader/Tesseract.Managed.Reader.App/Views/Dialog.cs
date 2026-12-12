using System.Threading.Tasks;
using Avalonia.Controls;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// A dialog shown as a panel over the main view, not as a window of its own: the browser has a single view, and one way for
/// both heads keeps the code simple. The main view shows one dialog at a time and waits for <see cref="Result"/>.
/// </summary>
public class Dialog : UserControl
{
    private readonly TaskCompletionSource<object?> done_ = new();

    /// <summary>The caption of the panel.</summary>
    public string Title { get; set; } = "";

    /// <summary>What the dialog was closed with: the button, the text, true for OK and so on.</summary>
    public Task<object?> Result => done_.Task;

    /// <summary>Closes the dialog with a result.</summary>
    public void Close(object? result = null) => done_.TrySetResult(result);
}

/// <summary>Shows dialogs over itself; the main view is the one.</summary>
public interface IDialogHost
{
    /// <summary>Shows the dialog and waits until it is closed; its result.</summary>
    Task<object?> ShowDialogAsync(Dialog dialog);
}
