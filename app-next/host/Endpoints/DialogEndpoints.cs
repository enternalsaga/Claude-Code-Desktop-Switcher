using Switcher.Core;

namespace Switcher;

[Bridge("dialog.pickFolder")] public sealed record PickFolderRequest(string Title, string? Initial) : IRequest<PickedFolder>;
/// <summary>Path is null when the user cancelled.</summary>
public sealed record PickedFolder(string? Path);

/// <summary>Windows' own dialogs, owned by the main window. They only read; what is done with the answer is another call.</summary>
public static class DialogEndpoints
{
    public static void Register(Dispatcher calls, Func<string, string?, Task<string?>> pickFolder) =>
        calls.Handle<PickFolderRequest, PickedFolder>(async r =>
            new PickedFolder(await pickFolder(r.Title, Directory.Exists(r.Initial) ? r.Initial : null)));

    /// <summary>The picker of a window: shown on its UI thread, modal to it, so it cannot open behind it.</summary>
    public static Func<string, string?, Task<string?>> FolderPicker(Form owner) => (title, initial) =>
    {
        var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        // posted even from the UI thread, so the modal loop does not start inside a WebView2 event
        owner.BeginInvoke(() =>
        {
            try
            {
                using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, InitialDirectory = initial ?? "" };
                picked.SetResult(dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null);
            }
            catch (Exception ex)
            {
                picked.SetException(ex);
            }
        });
        return picked.Task;
    };
}
