using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Data.Library;

namespace Curio.App.ViewModels;

/// <summary>"Forget the old files folder", as the Check tab and the settings window offer it.</summary>
internal static class ForgetOldFolder
{
    /// <summary>Asks, then stops the reminders; nothing on disk is touched. Never throws.</summary>
    public static async Task RunAsync(LibraryHost host, UiContext ui, Func<bool> closed)
    {
        if (!await ui.Dialogs.ConfirmAsync(Strings.ForgetOldFolderTitle, Strings.ForgetOldFolderMessage, Strings.ForgetOldFolderConfirm) || closed()) return;
        string text;
        try
        {
            await Task.Run(host.Move.ForgetPendingCleanupAsync);
            text = Strings.ToastOldFolderForgotten;
        }
        catch (LibraryBusyException)
        {
            text = Strings.ToastLibraryBusy;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The old files folder could not be forgotten: {e}");
            text = string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message);
        }

        if (!closed()) ui.Toasts.Show(new ToastMessage(text, []));
    }
}
