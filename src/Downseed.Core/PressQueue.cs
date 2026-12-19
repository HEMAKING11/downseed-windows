namespace Downseed.Core;

/// <summary>
/// Which press a scan belongs to. Two presses in quick succession used to end with the first press's page stored under
/// the second press's title: the field had already been set to the second card's address while the first scan was still
/// walking, and the store points read the field's state rather than the address that press actually read. A press owns
/// the address it read; when the field no longer holds that address the press's result is dropped and the field's press
/// runs instead. Measured 2026-12-19 (a review of ScanButton_Click): the field changed at OpenBrowseCardAsync and the
/// store points never checked it.
/// </summary>
public sealed class PressQueue
{
    private string? _read;
    private bool _again;

    /// <summary>The address the running press read, or null when no press is running.</summary>
    public bool Busy => _read is not null;

    /// <summary>
    /// Takes the press when nothing is running. A press that arrives while one is running does not start: it is
    /// remembered, and the running press hands it the field when it ends.
    /// </summary>
    public bool TryBegin(string url)
    {
        if (_read is not null)
        {
            _again = true;
            return false;
        }
        _read = url;
        _again = false;
        return true;
    }

    /// <summary>True when the field still holds the address this press read.</summary>
    public bool StillMine(string fieldNow)
        => _read is not null && string.Equals(_read, fieldNow, StringComparison.Ordinal);

    /// <summary>
    /// Ends the running press. True means a press arrived while it ran, so the field's own press has to run now - the
    /// result of this one was dropped, not the person's press.
    /// </summary>
    public bool End()
    {
        var again = _again;
        _again = false;
        _read = null;
        return again;
    }
}
