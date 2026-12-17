// Enumerates files and directories for filesystem package queries.

using System.Text.Json;
using Cop.Core;

namespace Cop.Providers;

/// <summary>
/// Built-in provider for filesystem data (Folders and Files).
/// Uses the fast Objects path — stride-based DataTable records with a shared UTF-8 string heap.
/// No per-record CLR objects or CLR strings allocated for the permanent data.
/// </summary>
public class FilesystemProvider : DataProvider
{


    /// <inheritdoc />
    public override ReadOnlyMemory<byte> GetSchema()
    {
        using MemoryStream buffer = new MemoryStream();
        using Utf8JsonWriter w = new Utf8JsonWriter(buffer);
        w.WriteStartObject();

        w.WriteStartArray("types"u8);

        // Folder
        w.WriteStartObject();
        w.WriteString("name"u8, "Folder"u8);
        w.WriteStartArray("properties"u8);
        WriteProp(w, "Path"u8);
        WriteProp(w, "Name"u8);
        WriteProp(w, "Empty"u8, "bool"u8);
        WriteProp(w, "FileCount"u8, "int"u8);
        WriteProp(w, "SubfolderCount"u8, "int"u8);
        WriteProp(w, "Depth"u8, "int"u8);
        WriteProp(w, "MinutesSinceModified"u8, "int"u8);
        WriteProp(w, "Source"u8);
        w.WriteEndArray();
        w.WriteEndObject();

        // File
        w.WriteStartObject();
        w.WriteString("name"u8, "File"u8);
        w.WriteStartArray("properties"u8);
        WriteProp(w, "Path"u8);
        WriteProp(w, "Name"u8);
        WriteProp(w, "Extension"u8);
        WriteProp(w, "Size"u8, "int"u8);
        WriteProp(w, "Folder"u8);
        WriteProp(w, "Depth"u8, "int"u8);
        WriteProp(w, "MinutesSinceModified"u8, "int"u8);
        WriteProp(w, "Source"u8);
        w.WriteEndArray();
        w.WriteEndObject();

        w.WriteEndArray(); // types

        w.WriteStartArray("collections"u8);
        WriteColl(w, "Folders"u8, "Folder"u8);
        WriteColl(w, "Files"u8, "File"u8);
        w.WriteEndArray();

        w.WriteEndObject();
        w.Flush();
        return buffer.TryGetBuffer(out ArraySegment<byte> segment)
            ? segment.AsMemory()
            : buffer.ToArray();
    }

    private static void WriteProp(Utf8JsonWriter w, ReadOnlySpan<byte> name, ReadOnlySpan<byte> type = default)
    {
        w.WriteStartObject();
        w.WriteString("name"u8, name);
        if (type.Length > 0)
        {
            w.WriteString("type"u8, type);
        }

        w.WriteEndObject();
    }

    private static void WriteColl(Utf8JsonWriter w, ReadOnlySpan<byte> name, ReadOnlySpan<byte> itemType)
    {
        w.WriteStartObject();
        w.WriteString("name"u8, name);
        w.WriteString("itemType"u8, itemType);
        w.WriteEndObject();
    }

    /// <inheritdoc />
    public override ValueTask<object?> QueryAsync(
        ProviderQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string rootPath = Path.GetFullPath(query.RootPath
            ?? throw new ArgumentException("RootPath is required for FilesystemProvider."));

        string? requested = query.Collection;
        bool wantFiles = requested is null || requested == "Files";
        bool wantFolders = requested is null || requested == "Folders";

        // Use per-collection filters when available, fall back to combined Filter
        FilterExpression? fileFilter = query.CollectionFilters?.GetValueOrDefault("Files") ?? query.Filter;
        FilterExpression? folderFilter = query.CollectionFilters?.GetValueOrDefault("Folders") ?? query.Filter;
        int maxDepth = Math.Min(ExtractMaxDepth(fileFilter), ExtractMaxDepth(folderFilter));
        if (maxDepth == -1)
        {
            maxDepth = Math.Max(ExtractMaxDepth(fileFilter), ExtractMaxDepth(folderFilter));
        }

        DataStoreBuilder db = new DataStoreBuilder();
        DataTableBuilder? files = wantFiles ? db.AddTable("Files", "File", stride: 8) : null;
        DataTableBuilder? folders = wantFolders ? db.AddTable("Folders", "Folder", stride: 8) : null;

        FileScanContext context = new(rootPath)
        {
            Files = files, Folders = folders, ExcludedDirectories = query.ExcludedDirectories,
            FileFilter = fileFilter, FolderFilter = folderFilter, MaxDepth = maxDepth,
            CancellationToken = cancellationToken
        };
        ScanDirectory(rootPath, context, depth: 0);

        return ValueTask.FromResult<object?>(db.Build());
    }

    private sealed record FileScanContext(string Root)
    {
        internal DataTableBuilder? Files { get; init; }
        internal DataTableBuilder? Folders { get; init; }
        internal IReadOnlySet<string>? ExcludedDirectories { get; init; }
        internal FilterExpression? FileFilter { get; init; }
        internal FilterExpression? FolderFilter { get; init; }
        internal int MaxDepth { get; init; }
        internal DateTime Now { get; } = DateTime.UtcNow;
        internal CancellationToken CancellationToken { get; init; }
    }

    private static void ScanDirectory(string dir, FileScanContext context, int depth)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        string root = context.Root;
        DataTableBuilder? files = context.Files;
        DataTableBuilder? folders = context.Folders;
        IReadOnlySet<string>? excludedDirs = context.ExcludedDirectories;
        FilterExpression? fileFilter = context.FileFilter;
        FilterExpression? folderFilter = context.FolderFilter;
        int maxDepth = context.MaxDepth;
        DateTime now = context.Now;
        if (maxDepth >= 0 && depth > maxDepth)
        {
            return;
        }

        IEnumerable<string> childDirs;
        IEnumerable<string> childFiles;

        try
        {
            childDirs = Directory.GetDirectories(dir);
            childFiles = Directory.GetFiles(dir).Where(file => !PathExclusions.IsIgnoredFile(excludedDirs, file));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            ProviderWarnings.ReportOnce("files", dir,
                $"Could not enumerate directory '{dir}': {ex.Message}");
            return;
        }

        string relativePath = Path.GetRelativePath(root, dir).Replace('\\', '/');
        if (relativePath == ".")
        {
            relativePath = string.Empty;
        }

        // Write files directly to the DataTableBuilder
        int fileCount = 0;
        if (files is not null)
        {
            foreach (string filePath in childFiles)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                fileCount++;
                FileInfo fi = new FileInfo(filePath);
                string fileRelPath = Path.GetRelativePath(root, filePath).Replace('\\', '/');
                int minutesSinceModified = (int)(now - fi.LastWriteTimeUtc).TotalMinutes;
                long size = fi.Length;
                string name = fi.Name;
                string ext = fi.Extension;
                ExecutionStatistics.RecordInputFile(filePath);

                if (!FilterEvaluator.Matches(fileFilter, prop => prop switch
                {
                    "Path" => fileRelPath,
                    "Name" => name,
                    "Extension" => ext,
                    "Size" => size,
                    "Folder" => relativePath,
                    "Depth" => depth,
                    "MinutesSinceModified" => minutesSinceModified,
                    "Source" => fileRelPath,
                    _ => throw new ArgumentException($"Unknown File property in filter: '{prop}'")
                }))
                {
                    continue;
                }

                int row = files.AddRow();
                long pathRef = files.PackString(fileRelPath);
                files.SetSlot(row, 0, pathRef);              // Path
                files.SetString(row, 1, name);               // Name
                files.SetString(row, 2, ext);                // Extension
                files.SetLong(row, 3, size);                 // Size
                files.SetString(row, 4, relativePath);       // Folder
                files.SetInt(row, 5, depth);                 // Depth
                files.SetInt(row, 6, minutesSinceModified);  // MinutesSinceModified
                files.SetSlot(row, 7, pathRef);              // Source = Path
            }
        }
        else
        {
            foreach (string path in childFiles)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                fileCount++;
                ExecutionStatistics.RecordInputFile(path);
            }
        }

        // Enumerate child directories, prune excluded, and recurse
        List<string> includedDirs = new List<string>();
        int subfolderCount = 0;
        foreach (string childDir in childDirs)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            subfolderCount++;
            if (!PathExclusions.IsExcludedDirectory(excludedDirs, childDir))
            {
                includedDirs.Add(childDir);
            }
        }

        // Write folder directly to the DataTableBuilder (skip root)
        if (folders is not null && relativePath.Length > 0)
        {
            string dirName = Path.GetFileName(dir);
            DirectoryInfo dirInfo = new DirectoryInfo(dir);
            int minutesSinceModified = (int)(now - dirInfo.LastWriteTimeUtc).TotalMinutes;
            bool empty = subfolderCount == 0 && fileCount == 0;

            if (FilterEvaluator.Matches(folderFilter, prop => prop switch
            {
                "Path" => relativePath,
                "Name" => dirName,
                "Empty" => empty,
                "FileCount" => fileCount,
                "SubfolderCount" => subfolderCount,
                "Depth" => depth,
                "MinutesSinceModified" => minutesSinceModified,
                "Source" => relativePath,
                _ => throw new ArgumentException($"Unknown Folder property in filter: '{prop}'")
            }))
            {
                int row = folders.AddRow();
                long pathRef = folders.PackString(relativePath);
                folders.SetSlot(row, 0, pathRef);            // Path
                folders.SetString(row, 1, dirName);          // Name
                folders.SetBool(row, 2, empty);              // Empty
                folders.SetInt(row, 3, fileCount);           // FileCount
                folders.SetInt(row, 4, subfolderCount);      // SubfolderCount
                folders.SetInt(row, 5, depth);               // Depth
                folders.SetInt(row, 6, minutesSinceModified);// MinutesSinceModified
                folders.SetSlot(row, 7, pathRef);            // Source = Path
            }
        }

        foreach (string childDir in includedDirs)
        {
            ScanDirectory(childDir, context, depth + 1);
        }
    }

    /// <summary>
    /// Extracts a max-depth limit from the filter for scan-level pruning.
    /// This is the one structural optimization — it avoids recursing into
    /// directories beyond the requested depth, which no post-hoc filter can do.
    /// Returns -1 if no depth limit is found.
    /// </summary>
    private static int ExtractMaxDepth(FilterExpression? filter)
    {
        if (filter is null)
        {
            return -1;
        }

        foreach (FilterExpression condition in Flatten(filter))
        {
            switch (condition)
            {
                case ComparisonFilter { Property: "Depth", Op: CompareOp.LessThan } cf:
                    return Math.Max(0, (int)cf.Value - 1);
                case ComparisonFilter { Property: "Depth", Op: CompareOp.LessOrEqual } cf:
                    return Math.Max(0, (int)cf.Value);
            }
        }
        return -1;
    }

    private static IEnumerable<FilterExpression> Flatten(FilterExpression expr)
    {
        if (expr is AndFilter and)
        {
            foreach (FilterExpression c in and.Conditions)
            {
                foreach (FilterExpression inner in Flatten(c))
                {
                    yield return inner;
                }
            }
        }
        else
        {
            yield return expr;
        }
    }
}
