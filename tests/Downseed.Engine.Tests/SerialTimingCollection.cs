using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// These tests assert on wall-clock timing - a resume that must not refetch what it already has, a connection ladder
/// that must step down when extra connections bring nothing - and they must not share the machine with the other 280
/// tests. Marked non-parallel, the suite runs them on their own instead of beside everything else. They stay in the
/// same gate and in the same count: a test that is moved to a job allowed to be red is a test everyone learns to ignore.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialTimingCollection
{
    public const string Name = "serial timing";
}
