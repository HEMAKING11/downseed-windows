using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A claim is a promise about bytes, and an interrupted write can break it: the bytes reach the disk and the hash that was
/// meant to cover them never gets them, because the pause lands between the write and the append. The readback of
/// 2026-12-21 14:47 failed on exactly the chunk that was in flight when the row was paused - stable on disk, and
/// disagreeing with its claim - so a chunk that is not whole has its claim dropped when the row starts again, and a whole
/// one keeps the claim it earned.
/// </summary>
public sealed class ClaimAfterPauseTests
{
    [Fact]
    public void An_unfinished_chunk_loses_its_claim_and_a_whole_one_keeps_it()
    {
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film.mp4" },
            TestFolders.New("claim-after-pause"));
        job.Chunks.Add(new Chunk(0, 99, 100));       // whole: Pos is past End
        job.Chunks.Add(new Chunk(100, 199, 150));    // in flight: 50 of 100 bytes on the disk
        job.ChunkHashes[0] = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        job.ChunkHashes[100] = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        DownloadManager.DropUnfinishedClaims(job);

        Assert.True(job.ChunkHashes.ContainsKey(0));
        Assert.False(job.ChunkHashes.ContainsKey(100));
        // The next attempt seeds the dropped chunk from the file before it appends anything, so the claim it ends with
        // describes every byte of the chunk and not only the ones that arrived after the pause.
    }

    [Fact]
    public void A_chunk_that_never_started_has_no_claim_to_drop()
    {
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film.mp4" },
            TestFolders.New("claim-after-pause-none"));
        job.Chunks.Add(new Chunk(0, 99, 0));
        job.ChunkHashes[0] = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        DownloadManager.DropUnfinishedClaims(job);

        Assert.False(job.ChunkHashes.ContainsKey(0));
    }
}
