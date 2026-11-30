using System;
using System.IO;
using System.Runtime.CompilerServices;
using XciExplorer.Crypto;

/// <summary>
/// Resolves repository paths independent of the test output layout, so the
/// tests work with any build configuration (bin/, artifacts/, custom paths).
/// The integration samples are local only and never committed: point
/// XCI_TEST_FILES at a folder of containers and XCI_PROD_KEYS at a prod.keys
/// file, or keep them in the ignored _temp directory next to the solution.
/// </summary>
internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string TestFiles =>
        Environment.GetEnvironmentVariable("XCI_TEST_FILES") ?? Path.Combine(RepoRoot, "_temp", "test_files");

    public static string ProdKeys =>
        Environment.GetEnvironmentVariable("XCI_PROD_KEYS") ?? Path.Combine(RepoRoot, "_temp", "keys", "prod.keys");

    private static string FindRepoRoot()
    {
        // The compile-time source path is stable no matter where the binaries land.
        foreach (string? start in new[] { Path.GetDirectoryName(GetSourceFile()), AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;

            for (DirectoryInfo? dir = new(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "XciExplorer.sln")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "_temp", "test_files")))
                {
                    return dir.FullName;
                }
            }
        }

        return AppContext.BaseDirectory;
    }

    private static string GetSourceFile([CallerFilePath] string path = "") => path;
}

/// <summary>
/// Guard for the tests that walk real containers. Without local samples, or
/// without a key set that can decrypt them, those tests have nothing to walk
/// and report nothing; the synthetic tests cover the same parsers on data
/// built in memory.
/// </summary>
internal static class Samples
{
    private static string? _dir;

    /// <summary>The sample folder, or null when it or the keys are unavailable.</summary>
    public static string? Dir
    {
        get
        {
            if (_dir is not null) return _dir;
            if (!Directory.Exists(TestPaths.TestFiles)) return null;

            Keys.EnsureLoaded();
            return Keys.HeaderKey is not { Length: >= 64 } ? null : _dir = TestPaths.TestFiles;
        }
    }
}
