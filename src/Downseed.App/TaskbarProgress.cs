using System;
using System.Runtime.InteropServices;
using Downseed.Copy;

namespace Downseed.App;

/// <summary>
/// The queue on the taskbar button, drawn by Windows instead of by us.
///
/// The numbers are not this class's: it is handed the same <see cref="QueueTotals"/> the sidebar prints, on the same
/// call, so the bar and the window cannot say two different things. What it adds is the one place a person looks
/// without opening anything — the icon in the taskbar — and the rule that it never claims more than the queue knows:
/// a transfer whose size was never given is marked indeterminate rather than drawn at zero, and a bar that has nothing
/// to say is removed rather than left at 100%.
///
/// Everything here is COM and every call is wrapped: a machine without the shell's taskbar (a server core, a kiosk, a
/// session that is being torn down) loses the bar and keeps its downloads.
/// </summary>
internal sealed class TaskbarProgress
{
    // TBPFLAG. Only the five that carry a meaning here; the rest of the enum is states this queue never has.
    private const int NoProgress = 0x0;
    private const int Indeterminate = 0x1;
    private const int Normal = 0x2;
    private const int Error = 0x4;
    private const int Paused = 0x8;

    /// <summary>
    /// ITaskbarList3, declared only as far as SetProgressState. The vtable order is the interface's, so the methods
    /// before it are declared but never called: a shorter interface would put SetProgressValue on the wrong slot.
    /// </summary>
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int state);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class CTaskbarList
    {
    }

    private ITaskbarList3? _bar;
    private IntPtr _hwnd;
    private int _state = -1;
    private int _percent = -1;

    /// <summary>Binds to a window. Called once, after the window exists; safe to call twice.</summary>
    public void Attach(IntPtr hwnd)
    {
        _hwnd = hwnd;
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            _bar = (ITaskbarList3)new CTaskbarList();
            _bar.HrInit();
        }
        catch (Exception)
        {
            _bar = null;
        }
    }

    /// <summary>
    /// One call per queue change, from the place that already computed the totals. Values are written only when they
    /// differ from the last write, because the sidebar is repainted for every row on every frame of every transfer.
    /// </summary>
    public void Show(QueueTotals totals, int failed)
    {
        if (_bar is null || _hwnd == IntPtr.Zero) return;

        var state = Decide(totals, failed, out var percent);
        if (state != _state)
        {
            if (!Try(() => _bar.SetProgressState(_hwnd, state))) return;
            _state = state;
            _percent = -1;      // a new state starts with no value on it: write this frame's
        }
        if (state != Normal || percent == _percent) return;
        if (Try(() => _bar.SetProgressValue(_hwnd, (ulong)percent, 100))) _percent = percent;
    }

    /// <summary>
    /// What the bar says now, as one line for the log: a bar that is drawn is a claim about the machine's shell, and a
    /// claim nobody can read back is the kind that stays wrong for months.
    /// </summary>
    public string Describe() => _bar is null ? "not attached"
        : _state switch
        {
            Normal => "normal " + Math.Max(0, _percent) + "%",
            Indeterminate => "indeterminate",
            Paused => "paused",
            Error => "error",
            _ => "nothing",
        };

    /// <summary>
    /// The state the queue is in, as the taskbar can draw it. Active outranks waiting outranks failed: a person watching
    /// a transfer does not want the button to turn red because an older row died, and a red button with nothing moving
    /// is the only case where failure is the whole story.
    /// </summary>
    private static int Decide(QueueTotals totals, int failed, out int percent)
    {
        percent = (int)Math.Round(Math.Clamp(totals.Percent, 0, 1) * 100);
        if (totals.Active > 0) return totals.HasNumbers ? Normal : Indeterminate;
        // A stopped row and a queued row both mean "nothing is moving and it is not over": the yellow bar is for
        // both, and a queue of stopped rows used to fall through to the bar that means the queue is empty.
        if (totals.Waiting > 0 || totals.Paused > 0) return Paused;
        if (failed > 0) return Error;
        return NoProgress;
    }

    /// <summary>A COM call that fails once will fail every frame: the bar is dropped rather than retried forever.</summary>
    private bool Try(Action call)
    {
        try
        {
            call();
            return true;
        }
        catch (Exception)
        {
            _bar = null;
            return false;
        }
    }
}
