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
        var step = "create";
        try
        {
            list = new DestinationList();
            step = "query";
            var destinations = (ICustomDestinationList)list;
            step = "begin";
            var iid = typeof(IObjectArray).GUID;
            destinations.BeginList(out _, ref iid, out IObjectArray items);
            // The interface the shell hands back is the one whose IID was passed to BeginList; the collection it also
            // implements is asked for through COM. Declaring the out parameter as IObjectCollection made the CLR ask
            // for a different interface than the IID it had just been given, and the shell answered E_NOINTERFACE:
            // `jumplist: failed InvalidCastException 0x80004002` on run 51363739568.
            step = "collection";
            var collection = (IObjectCollection)(object)items;
            foreach (var (title, argument) in tasks)
            {
                step = "link";
                var link = new ShellLink();
                var shell = (IShellLinkW)link;
                shell.SetPath(exePath);
                shell.SetArguments(argument);
                shell.SetDescription(title);
                step = "add";
                collection.AddObject(link);
            }
            step = "tasks";
            destinations.AddUserTasks(collection);
            step = "commit";
            destinations.CommitList();
            return "tasks=" + tasks.Count;
        }
        catch (Exception ex)
        {
            return "failed at " + step + " " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8");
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

    // 00021401-… is the ShellLink coclass. The other GUID that looks like it (2d3468c1-…) is a different object, and
    // asking it for IShellLinkW is what failed with E_NOINTERFACE: `jumplist: failed at link` (run 51368510967).
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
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
        void BeginList(out uint maxSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IObjectArray items);
        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, [MarshalAs(UnmanagedType.Interface)] IObjectCollection items);
        void AppendKnownCategory(int category);
        // The parameter is object, not IObjectCollection: the shell asks the object for what it wants, and typing it
        // here made the CLR hand over a specific interface pointer the shell then refused with E_INVALIDARG
        // (`jumplist: failed at tasks`, run 51374391036).
        void AddUserTasks([MarshalAs(UnmanagedType.Interface)] object items);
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
