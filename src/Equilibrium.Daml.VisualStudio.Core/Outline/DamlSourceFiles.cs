using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Equilibrium.Daml.Build.Core.FileSystem;

namespace Equilibrium.Daml.VisualStudio.Core.Outline;

/// <summary>A Daml file to look for symbols in.</summary>
/// <param name="Path">Its full path.</param>
/// <param name="Version">Equal to an earlier one's as long as the text is the same.</param>
/// <param name="Read">Gives the text, or null when it can't be read now.</param>
public sealed record DamlSourceFile(string Path, object Version, Func<string?> Read);

/// <summary>
/// Lists the Daml files of a solution or a folder. A list is used again for a moment, since a
/// search comes with every letter typed, and for longer when it took long to make.
/// </summary>
public sealed class DamlSourceFiles
{
    private const int MaxFileSize = 4 * 1024 * 1024;
    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(2);
    // Build output and tools' folders; those that start with a dot are left out as well.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules" };

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private IReadOnlyList<string> _roots = [];
    private IReadOnlyList<DamlSourceFile>? _files;
    private DateTimeOffset _until;

    /// <summary>An empty list.</summary>
    public DamlSourceFiles(TimeProvider time) => _time = time ?? throw new ArgumentNullException(nameof(time));

    /// <summary>The Daml files in these folders and those under them, each once.</summary>
    public IReadOnlyList<DamlSourceFile> In(IReadOnlyCollection<string> roots, CancellationToken cancellationToken)
    {
        if (roots is null)
        {
            throw new ArgumentNullException(nameof(roots));
        }
        var normalized = roots.Select(DamlPath.Normalize).Distinct(DamlPath.Comparer).ToList();
        lock (_gate)
        {
            if (_files is not null && _time.GetUtcNow() < _until && normalized.SequenceEqual(_roots, DamlPath.Comparer))
            {
                return _files;
            }
        }
        var clock = Stopwatch.StartNew();
        // A folder inside another one is walked with it.
        var files = normalized
            .Where(r => !normalized.Any(other => !DamlPath.Comparer.Equals(other, r) && DamlPath.IsSameOrUnder(r, other)))
            .SelectMany(r => Walk(new DirectoryInfo(r), cancellationToken))
            .ToList();
        var good = TimeSpan.FromTicks(clock.Elapsed.Ticks * 20);
        lock (_gate)
        {
            _roots = normalized;
            _files = files;
            _until = _time.GetUtcNow() + (good > Shortest ? good : Shortest);
        }
        return files;
    }

    private static IEnumerable<DamlSourceFile> Walk(DirectoryInfo root, CancellationToken cancellationToken)
    {
        var folders = new Stack<DirectoryInfo>();
        folders.Push(root);
        while (folders.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            try
            {
                entries = folders.Pop().GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                continue; // gone by now, or not ours to read
            }
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo folder)
                {
                    // A link may lead back up.
                    if (folder.Name[0] != '.' && !Skipped.Contains(folder.Name) && (folder.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        folders.Push(folder);
                    }
                }
                else if (entry is FileInfo { Length: <= MaxFileSize } file && string.Equals(file.Extension, ".daml", StringComparison.OrdinalIgnoreCase))
                {
                    var path = file.FullName;
                    yield return new DamlSourceFile(path, (file.LastWriteTimeUtc, file.Length), () => Read(path));
                }
            }
        }
    }

    private static string? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
