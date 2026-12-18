using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Downseed.Core;
using Downseed.Engine;

namespace Downseed.App;

/// <summary>
/// The two keyboard actions that did not exist yet, behind one entry point.
///
/// Most of the inventory already has exactly one implementation and this file does not touch it: paste-and-scan
/// (ShellView.xaml:19 with PasteAccelerator_Invoked), focus-search (Root_KeyDown_Search, Ctrl+K), scan-or-download
/// (the link field's Enter calls ScanButton_Click, the same function as the button), run-search (SearchBox_KeyDown),
/// open-row-file (RowsList_KeyDown / FilesList_KeyDown), row-menu (the row containers carry a context flyout, so
/// Shift+F10 and the menu key are the system's), and row-strip-left/right/home/end (BrowseScreenView's card and chip
/// KeyDown). A second copy of any of those would be a second rule to keep in step, so there is none.
///
/// What is here: the ids Lane's inventory lists as new. Both return false when nothing happened, so a key that was
/// pressed over a control that wanted it is left alone instead of swallowed.
/// </summary>
public sealed partial class ShellView
{
    private void RowDeleteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        => Press("shortcut-row-delete", async () => { args.Handled = await HandleShortcut("row-delete"); });

    private void BrowseBackAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        => Press("shortcut-browse-back", async () => { args.Handled = await HandleShortcut("browse-back"); });

    /// <summary>
    /// One place a shortcut becomes an action. False means "not mine": the caller leaves the key to whatever has the
    /// focus, which is what keeps Delete and Space working inside the search field.
    /// </summary>
    internal async Task<bool> HandleShortcut(string id)
    {
        // Nothing fires while a text field has the keyboard. The field's own Ctrl+V is the field's business, and this
        // entry point is never the one that binds it.
        if (KeyboardIsTyping()) return false;

        switch (id)
        {
            case "row-delete":
                if (SelectedRow() is not { } row) return false;
                // A verifying row cannot be removed: the engine refuses while the integrity read runs, and the row's
                // own press for that state is cancel. Asking anyway would print a refusal at a person who asked for
                // the one thing that cannot happen yet.
                if (row.Row.State == DownloadState.Verifying) return false;
                try
                {
                    // The file stays on the disk. A shortcut must not open a dialog, and keeping the bytes is the
                    // reversible half: the row's own menu still offers the version that asks about the file.
                    await _engine.RemoveAsync(row.Id, keepFile: true);
                    return true;
                }
                catch (Exception error)
                {
                    // The engine refused (a running row says "stop it first" on the row itself). Nothing to add here:
                    // the row already carries the sentence.
                    Diag.Log("shortcut: row-delete refused " + error.GetType().Name);
                    return false;
                }

            case "browse-back":
                foreach (var screen in _browseScreens.Values)
                {
                    if (screen.View.Visibility != Visibility.Visible) continue;
                    screen.View.Back();      // the same call the screen's own back button makes
                    return true;
                }
                if (FilmsPage.Visibility == Visibility.Visible || CategoriesPage.Visibility == Visibility.Visible)
                {
                    ShowPage("downloads");
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    private DownloadRowVm? SelectedRow() => RowsList.SelectedItem as DownloadRowVm;

    /// <summary>True when the keyboard belongs to a text field right now.</summary>
    private bool KeyboardIsTyping()
    {
        // The root has no XamlRoot before the tree is loaded, and again while the window is going away. Asking the
        // focus manager for one throws there, inside a key handler - which is an async void, so it was swallowed.
        if (Root.XamlRoot is not { } root) return false;
        try { return FocusManager.GetFocusedElement(root) is TextBox or PasswordBox or RichEditBox; }
        catch (Exception) { return false; }
    }
}
