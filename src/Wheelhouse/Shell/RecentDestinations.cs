using System.Runtime.InteropServices;

namespace Wheelhouse.Shell;

/// Removes a file from the taskbar Jump List's Recent category (WPF can only add to it), used when
/// a design is renamed so the old name doesn't linger there.
static partial class RecentDestinations
{
    static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    /// Takes <paramref name="path"/> off the Jump List. Call before the file is moved: Windows can
    /// only name a file that exists. Failures are ignored (the entry simply stays).
    public static void Remove(string path)
    {
        nint item = 0;
        try
        {
            if (SHCreateItemFromParsingName(path, 0, ShellItemId, out item) != 0 || item == 0) return;
            var destinations = (IApplicationDestinations)new ApplicationDestinations();
            destinations.SetAppID(AppIdentity.AppUserModelId);
            destinations.RemoveDestination(Marshal.GetObjectForIUnknown(item));
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or System.IO.FileNotFoundException)
        {
            // Not on the Jump List, or the shell isn't available.
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId, out nint item);

    [ComImport]
    [Guid("12337d35-94c6-48a0-bce7-6a9c69d4d600")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationDestinations
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object item);
        void RemoveAllDestinations();
    }

    [ComImport]
    [Guid("86c14003-4d6b-4ef3-a7b4-0506663b2e68")]
    [ClassInterface(ClassInterfaceType.None)]
    class ApplicationDestinations
    {
    }
}
