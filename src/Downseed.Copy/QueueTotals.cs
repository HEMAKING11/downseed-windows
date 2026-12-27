namespace Downseed.Copy;

/// <summary>
/// The whole queue as five numbers: what is still to come, how fast it is moving, how long that leaves, how much of
/// the known total is behind us, and how many rows are in each kind of state. The downloads screen shows them on one
/// line because Android does, and because "how long is this going to take" is the question a queue exists to answer.
/// </summary>
public sealed record QueueTotals(long RemainingBytes, long SpeedBytesPerSecond, TimeSpan? TimeLeft, double Percent,
                                  int Active, int Waiting, int Done, int Paused = 0)
{
    // A row the person stopped is not waiting for its turn: it is stopped, and it stays stopped until somebody presses
    // «كمّل». It counts as work, because a queue of three stopped rows is not an empty queue.
    public bool HasWork => Active > 0 || Waiting > 0 || Paused > 0;
    public bool HasNumbers => RemainingBytes > 0 || Percent > 0;
}
