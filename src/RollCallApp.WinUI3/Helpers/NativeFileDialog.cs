using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RollCallApp.WinUI3.Helpers;

/// <summary>
/// Folder and TXT file pickers initialized with the owning WinUI 3 Window handle.
/// </summary>
internal static class NativeFileDialog
{
    public static async Task<string?> PickFolderAsync(Window owner)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
            StorageFolder? folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NativeFileDialog.Folder", "Failed to open folder picker.", ex);
            return null;
        }
    }

    public static async Task<string?> PickTextFileAsync(Window owner)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".txt");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
            StorageFile? file = await picker.PickSingleFileAsync();
            return file?.Path;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NativeFileDialog.TextFile", "Failed to open TXT file picker.", ex);
            return null;
        }
    }
}
