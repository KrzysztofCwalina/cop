// Combines directory-name exclusions with Git ignore rules for provider traversal.

using System.Collections;
using System.Diagnostics;

namespace Cop.Core;

/// <summary>
/// Directory-name exclusions that also skip paths Git ignores under an analysis root.
/// Providers keep passing this as <see cref="ProviderQuery.ExcludedDirectories"/>; walkers use
/// <see cref="IsExcludedDirectory"/> and <see cref="IsIgnoredFile"/> to honor both rules.
/// </summary>
public sealed class PathExclusions : IReadOnlySet<string>
{
    private static readonly StringComparer s_pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly IReadOnlySet<string> _names;
    private readonly Lazy<HashSet<string>> _ignored;

    /// <summary>Creates exclusions for <paramref name="rootPath"/> using Git's ignore rules.</summary>
    public PathExclusions(IReadOnlySet<string> names, string rootPath)
    {
        _names = names;
        string root = Path.GetFullPath(rootPath);
        _ignored = new Lazy<HashSet<string>>(() => LoadIgnoredPaths(root), isThreadSafe: true);
    }

    /// <summary>True when a walker should not descend into <paramref name="directory"/>.</summary>
    public static bool IsExcludedDirectory(IReadOnlySet<string>? excluded, string directory) =>
        excluded is not null && (excluded.Contains(Path.GetFileName(directory))
            || (excluded is PathExclusions paths && paths.IsIgnored(directory)));

    /// <summary>True when Git ignores <paramref name="file"/> under the analysis root.</summary>
    public static bool IsIgnoredFile(IReadOnlySet<string>? excluded, string file) =>
        excluded is PathExclusions paths && paths.IsIgnored(file);

    /// <summary>True when Git reports <paramref name="path"/> itself as ignored.</summary>
    public bool IsIgnored(string path) =>
        _ignored.Value.Count > 0 && _ignored.Value.Contains(Normalize(Path.GetFullPath(path)));

    /// <inheritdoc />
    public int Count => _names.Count;

    /// <inheritdoc />
    public bool Contains(string item) => _names.Contains(item);

    /// <inheritdoc />
    public IEnumerator<string> GetEnumerator() => _names.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool IsProperSubsetOf(IEnumerable<string> other) => _names.IsProperSubsetOf(other);

    /// <inheritdoc />
    public bool IsProperSupersetOf(IEnumerable<string> other) => _names.IsProperSupersetOf(other);

    /// <inheritdoc />
    public bool IsSubsetOf(IEnumerable<string> other) => _names.IsSubsetOf(other);

    /// <inheritdoc />
    public bool IsSupersetOf(IEnumerable<string> other) => _names.IsSupersetOf(other);

    /// <inheritdoc />
    public bool Overlaps(IEnumerable<string> other) => _names.Overlaps(other);

    /// <inheritdoc />
    public bool SetEquals(IEnumerable<string> other) => _names.SetEquals(other);

    private static string Normalize(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // Asks Git for untracked ignored files and collapsed ignored directories under root. Returns an
    // empty set when root is not in a work tree, Git is unavailable, or root itself is ignored
    // (an explicitly requested target is always analyzed).
    private static HashSet<string> LoadIgnoredPaths(string root)
    {
        HashSet<string> ignored = new HashSet<string>(s_pathComparer);
        if (!Directory.Exists(root))
        {
            return ignored;
        }

        ProcessStartInfo startInfo = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root
        };
        foreach (string argument in new[] { "ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return ignored;
            }

            Task<string> error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(30_000))
            {
                process.Kill(entireProcessTree: true);
                return ignored;
            }

            _ = error.Result;
            if (process.ExitCode != 0)
            {
                return ignored;
            }

            foreach (string entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (entry is "./" or ".")
                {
                    ignored.Clear();
                    return ignored;
                }

                ignored.Add(Normalize(Path.GetFullPath(Path.Combine(root, entry))));
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or InvalidOperationException or IOException)
        {
            ignored.Clear();
        }

        return ignored;
    }
}
