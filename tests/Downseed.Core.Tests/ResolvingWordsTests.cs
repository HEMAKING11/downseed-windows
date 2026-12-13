using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The row's words while it is still finding the file. Each case is a thing a person would otherwise read as a hang.
/// </summary>
public class ResolvingWordsTests
{
    [Fact]
    public void TheCountAppearsAtTenSecondsAndNotBefore()
    {
        // Under ten the row says the verb and nothing else: a number counting from one beside a still bar is not
        // more reassuring than no number, and it draws the eye to a download that has not started.
        Assert.Equal("بندوّر على اللينك…", Resolving.Working(arabic: true, workSeconds: 0));
        Assert.Equal("بندوّر على اللينك…", Resolving.Working(arabic: true, workSeconds: 9));
        Assert.Equal("بندوّر على اللينك… 10 ثانية", Resolving.Working(arabic: true, workSeconds: 10));
        Assert.Equal("بندوّر على اللينك… 19 ثانية", Resolving.Working(arabic: true, workSeconds: 19));
    }

    [Fact]
    public void AtTwentySecondsTheWordsChangeSoAMinuteCannotReadAsFrozen()
    {
        // The same sentence held for a minute is the failure he would notice first, so the verb changes at twenty.
        var slow = Resolving.Working(arabic: true, workSeconds: 20);
        Assert.Equal("السيرفر بطيء، لسه بندوّر… 20 ثانية", slow);
        Assert.StartsWith("السيرفر بطيء", Resolving.Working(arabic: true, workSeconds: 47));
    }

    [Fact]
    public void TheServerMarkIsTheScansOwnNumberAndThePagesOwnName()
    {
        Assert.Equal("السيرفر 2 من 3 · سيرفر ماي سيد المباشر", Resolving.ServerMark(arabic: true, index: 2, count: 3, label: "سيرفر ماي سيد المباشر"));
        // A server the page did not name is not given a name.
        Assert.Equal("السيرفر 1 من 3", Resolving.ServerMark(arabic: true, index: 1, count: 3, label: ""));
        // And the mark leads the sentence, so the row says which server and what it is doing in one line.
        Assert.Equal("السيرفر 1 من 3 · بندوّر على اللينك… 12 ثانية",
            Resolving.Working(arabic: true, workSeconds: 12, server: Resolving.ServerMark(arabic: true, index: 1, count: 3, label: "")));
    }

    [Fact]
    public void ARetryCountsDownAndNamesTheAttemptItIsOn()
    {
        Assert.Equal("السيرفر رفض، بنحاول تاني بعد 8 ثوان (1 من 3)", Resolving.Retrying(arabic: true, secondsToNext: 8, attempt: 1, attempts: 3));
        // The attempt can never read higher than the number of attempts allowed.
        Assert.Equal("السيرفر رفض، بنحاول تاني بعد 0 ثوان (3 من 3)", Resolving.Retrying(arabic: true, secondsToNext: 0, attempt: 5, attempts: 3));
    }

    [Fact]
    public void ALongWaitIsMinutesAndItIsTheHostsNumberNotOurs()
    {
        Assert.Equal("السيرفر طلب نستنى 3 دقايق", Resolving.LongWait(arabic: true, TimeSpan.FromSeconds(180)));
        Assert.Equal("السيرفر طلب نستنى 45 ثانية", Resolving.LongWait(arabic: true, TimeSpan.FromSeconds(45)));
    }

    [Fact]
    public void TheWordsChangeWithThePhaseAndTheSlowThresholdMeasuresThePhase()
    {
        // After the person picks a quality the app is fetching one, not looking for a link: the sentence has to say so.
        var extracting = Resolving.Working(arabic: true, workSeconds: 12, phase: Resolving.Phase.Extracting, phaseSeconds: 12);
        Assert.StartsWith("بنجهّب اللينك…", extracting);
        Assert.DoesNotContain("بندوّر", extracting);

        // Twenty seconds of a working scan is not twenty seconds of a stalled extraction: the threshold reads the phase,
        // so a long total with a fresh phase is not called slow.
        var longTotalFreshPhase = Resolving.Working(arabic: true, workSeconds: 40, phase: Resolving.Phase.Extracting, phaseSeconds: 5);
        Assert.DoesNotContain("بطيء", longTotalFreshPhase);
        Assert.Contains("40 ثانية", longTotalFreshPhase);   // the number is the work done, not the phase
        var stalledPhase = Resolving.Working(arabic: true, workSeconds: 40, phase: Resolving.Phase.Extracting, phaseSeconds: 21);
        Assert.Contains("بطيء", stalledPhase);
    }

    [Fact]
    public void TheEnglishSideSaysTheSameThing()
    {
        Assert.Equal("Looking for the link…", Resolving.Working(arabic: false, workSeconds: 3));
        Assert.Equal("The server is slow, still looking… 25s", Resolving.Working(arabic: false, workSeconds: 25));
        Assert.Equal("Server 2 of 3", Resolving.ServerMark(arabic: false, index: 2, count: 3, label: ""));
        Assert.Equal("The server refused; trying again in 8s (1 of 3)", Resolving.Retrying(arabic: false, secondsToNext: 8, attempt: 1, attempts: 3));
        Assert.Equal("The server asked us to wait 3 minutes", Resolving.LongWait(arabic: false, TimeSpan.FromSeconds(180)));
    }
}
