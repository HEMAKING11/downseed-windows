namespace Downseed.Engine.Tests;

/// <summary>
/// One root for everything the suite writes to the temp directory, removed when the test process ends.
///
/// Before this, every test made its own folder under the system temp directory and none of them was ever
/// deleted: a full run left more than three hundred behind, which is free on a runner and a folder that grows
/// quietly on a developer's machine. The folders keep their old names inside the root, so a failing test still
/// says which one it was.
///
/// The root is per process, not per test, because the tests are not the only writer: the harness subprocess the
/// kill tests start writes into the same folders, and a per-test delete would race it. One delete at the end has
/// nothing to race.
/// </summary>
public static class TestFolders
{
    private static readonly object _lock = new();
    private static readonly string Root = Path.Combine(
        Path.GetTempPath(), "downseed-tests-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);

    static TestFolders()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveAll();
    }

    /// <summary>A fresh folder inside the run's root.</summary>
    public static string New(string prefix)
    {
        var dir = Path.Combine(Root, prefix + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The run's root, for the one place a test wants the whole tree.</summary>
    public static string RootOfRun => Root;

    /// <summary>Remove everything this run wrote. Called at exit; a file still held by a worker is left alone.</summary>
    public static void RemoveAll()
    {
        lock (_lock)
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
