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
        // The reason is the fact: the engine writes user_pause wherever a pause comes from the person, and its two
        // flags are one expression, so a test on them could never be true.
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, Old, 4096, "user_pause", canResume: true, canRetry: true));
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, New, 0, "user_pause", canResume: true, canRetry: true));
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
        Assert.Equal(PressOutcome.PausedByPerson, Press.Decide(Old, New, 0, "user_pause", true, true));
    }

    [Fact]
    public void FolderComparisonIgnoresCaseAndTrailingSlashNoise()
        => Assert.Equal(PressOutcome.RetryInPlace, Press.Decide(@"C:\A\B\", @"c:\a\b", 10, "", false, true));
}

/// <summary>
/// The branch that keeps a person's pause a pause. It was unreachable while it tested the engine's two flags,
/// because CanRetry is literally CanResume; the row's own reason is the fact that survives.
/// </summary>
public sealed class PersonPausedPressTests
{
    [Fact]
    public void A_row_the_person_paused_is_left_alone_even_in_the_same_folder()
    {
        var outcome = Press.Decide(@"C:\Videos", @"C:\Videos", 0, "user_pause", canResume: true, canRetry: true);
        Assert.Equal(PressOutcome.PausedByPerson, outcome);
    }

    [Fact]
    public void A_row_the_person_paused_is_left_alone_in_another_folder_too()
    {
        var outcome = Press.Decide(@"C:\Videos", @"C:\Other", 1024, "user_pause", canResume: true, canRetry: true);
        Assert.Equal(PressOutcome.PausedByPerson, outcome);
    }

    [Fact]
    public void A_row_stopped_by_a_failure_still_retries()
    {
        var outcome = Press.Decide(@"C:\Videos", @"C:\Videos", 1024, "network", canResume: true, canRetry: true);
        Assert.Equal(PressOutcome.RetryInPlace, outcome);
    }

    [Fact]
    public void A_row_that_cannot_resume_is_not_called_a_person_pause()
    {
        var outcome = Press.Decide(@"C:\Videos", @"C:\Videos", 0, "user_pause", canResume: false, canRetry: false);
        Assert.Equal(PressOutcome.RetryInPlace, outcome);
    }
}
