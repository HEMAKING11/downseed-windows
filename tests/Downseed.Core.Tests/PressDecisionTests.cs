using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// A press that lands on a row the engine already holds. The two cases that matter most are the ones that
/// could lose something: a zero-byte restored row whose destination changed (nothing to lose, so it moves) and
/// a row with bytes at the old place (nothing is moved or redirected).
/// </summary>
public class PressDecisionTests
{
    private const string Old = @"C:\Users\x\Downloads\Downseed";
    private const string New = @"C:\Users\x\Downloads\Elsewhere";

    [Fact]
    public void AFolderStoppedEmptyRowSwitchingFolderIsRetargetedInPlace()
        => Assert.Equal(PressOutcome.Retarget, Press.Decide(Old, New, 0, "save_path_blocked", canResume: false, canRetry: true));

    [Fact]
    public void ARowWithBytesAtTheOldFolderKeepsThatFolder()
        => Assert.Equal(PressOutcome.KeepOldFolder, Press.Decide(Old, New, 4096, "save_path_blocked", canResume: false, canRetry: true));

    [Fact]
    public void TheSameFolderRetriesInPlaceAndKeepsEverything()
        => Assert.Equal(PressOutcome.RetryInPlace, Press.Decide(Old, Old, 4096, "", canResume: false, canRetry: true));

    [Fact]
    public void ARowThePersonPausedStaysPausedWhateverTheFolder()
    {
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, Old, 4096, "", canResume: true, canRetry: false));
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, New, 0, "save_path_blocked", canResume: true, canRetry: false));
    }

    [Fact]
    public void AZeroRowWhoseStopWasNotTheFolderIsTreatedAsIfItHeldData()
    {
        // A counter that reads zero is not proof: the window cannot see the part file. Only a folder stop, where
        // the engine never set a part path at all, is provably empty.
        Assert.Equal(PressOutcome.KeepOldFolder, Press.Decide(Old, New, 0, "no_file", false, true));
        // name_no_room is also thrown at commit time, on a row whose bytes are all on disk: never replaceable.
        Assert.Equal(PressOutcome.KeepOldFolder, Press.Decide(Old, New, 0, "name_no_room", false, true));
        // Paused by the person wins over everything, including a folder change.
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, New, 0, "save_path_blocked", true, false));
    }

    [Fact]
    public void FolderComparisonIgnoresCaseAndTrailingSlashNoise()
        => Assert.Equal(PressOutcome.RetryInPlace, Press.Decide(@"C:\A\B\", @"c:\a\b", 10, "", false, true));
}
