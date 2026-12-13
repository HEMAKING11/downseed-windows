namespace Downseed.Copy;

/// <summary>
/// The whole queue as five numbers: what is still to come, how fast it is moving, how long that leaves, how much of
/// the known total is behind us, and how many rows are in each kind of state. The downloads screen shows them on one
/// line because Android does, and because "how long is this going to take" is the question a queue exists to answer.
/// </summary>
public sealed record QueueTotals(long RemainingBytes, long SpeedBytesPerSecond, TimeSpan? TimeLeft, double Percent,
                                  int Active, int Waiting, int Done)
{
    public bool HasWork => Active > 0 || Waiting > 0;
    public bool HasNumbers => RemainingBytes > 0 || Percent > 0;
}
