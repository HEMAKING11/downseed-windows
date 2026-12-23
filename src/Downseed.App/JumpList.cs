using System;
using System.Runtime.InteropServices;

namespace Downseed.App;

/// <summary>
/// The tasks on the app's own taskbar button: «افتح مجلد التحميل» and «إلغاء كل التحميلات». Windows draws the list; this
/// class only tells it what the two presses are, once, at launch.
///
/// It is COM rather than the WinRT JumpList API because the app is unpackaged: the WinRT type needs an app identity, and
/// a call that throws at startup is the worst shape a shell extra can have. Every call is wrapped, and a machine whose
/// shell says no keeps its downloads and loses the menu (main, 2026-12-23, feature 3).
/// </summary>
internal sealed class JumpList
{
    /// <summary>What the list offers: a sentence from the catalogue and the argument that carries it.</summary>
    public static IReadOnlyList<(string Title, string Argument)> Tasks(string openFolder, string stopAll) =>
        new[] { (openFolder, "--open-folder"), (stopAll, "--stop-all") };

    /// <summary>
    /// Writes the list for this window's button. Returns what happened, as one line, so a run can say whether the shell
    /// took it: a Jump List nobody can see is the one feature that fails silently.
    /// </summary>
    public static string Apply(IntPtr hwnd, string exePath, IReadOnlyList<(string Title, string Argument)> tasks)
    {
        if (hwnd == IntPtr.Zero) return "no window";
        if (exePath.Length == 0) return "no exe path";
        object? list = null;
        try
        {
            list = new DestinationList();
            var destinations = (ICustomDestinationList)list;
            var iid = typeof(IObjectArray).GUID;
            destinations.BeginList(out _, ref iid, out var items);
            foreach (var (title, argument) in tasks)
            {
                var link = new ShellLink();
                ((IShellLinkW)link).SetPath(exePath);
                ((IShellLinkW)link).SetArguments(argument);
                ((IShellLinkW)link).SetDescription(title);
                items.AddObject(link);
            }
            // The object implements both interfaces; the cast goes through object so the CLR asks COM for the other
            // one (QueryInterface). A direct cast between two unrelated interfaces does not compile (run 51361396590).
            destinations.AddUserTasks((IObjectArray)(object)items);
            destinations.CommitList();
            return "tasks=" + tasks.Count;
        }
        catch (Exception ex)
        {
            return "failed " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8");
        }
        finally
        {
            if (list is not null && Marshal.IsComObject(list)) Marshal.ReleaseComObject(list);
        }
    }

    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6")]
    private class DestinationList
    {
    }

    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a")]
    private class ShellLink
    {
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);
    }

    [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        // IObjectArray's two slots come first: the vtable order is the interface's.
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);
        void AddObject([MarshalAs(UnmanagedType.Interface)] object item);
    }

    [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void BeginList(out uint maxSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IObjectCollection items);
        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, [MarshalAs(UnmanagedType.Interface)] IObjectCollection items);
        void AppendKnownCategory(int category);
        void AddUserTasks([MarshalAs(UnmanagedType.Interface)] IObjectCollection items);
        void CommitList();
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? appId);
        void AbortList();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int maxPath, IntPtr data, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int maxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int maxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int maxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder iconPath, int maxPath, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pathRel, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
