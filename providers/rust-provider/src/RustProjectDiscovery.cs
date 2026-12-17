// Discovers Cargo packages, workspace membership, and dependency relationships.

using System.Text;
using System.Globalization;
using System.IO.Enumeration;
using Cop.Core;
using Cop.Providers.SourceModel;
using static Cop.Providers.RustProjectInfo;

namespace Cop.Providers;

/// <summary>Reads Cargo manifests without running Cargo, build scripts, or fetching dependencies.</summary>
public static class RustProjectDiscovery
{
    private sealed class Dependency
    {
        /// <summary>Names the dependency in the declaring manifest.</summary>
        public string Alias = string.Empty;
        /// <summary>Names the actual package when an alias is used.</summary>
        public string? Package;
        /// <summary>Marks a dependency inherited from the workspace.</summary>
        public bool Workspace;
        public string Kind = "normal";
        public string Target = "";
        public string? Version;
        public List<string> Features = [];
        public string? Path;
    }

    private sealed class Manifest(string path)
    {
        /// <summary>Gets the Cargo manifest's filesystem path.</summary>
        public string Path { get; } = path;
        /// <summary>Names the package declared by this manifest.</summary>
        public string? Name;
        /// <summary>Locates an explicitly selected containing workspace.</summary>
        public string? WorkspacePath;
        /// <summary>Marks a manifest that declares a workspace.</summary>
        public bool IsWorkspace;
        public bool UsesWorkspaceLints;
        public List<string> WorkspaceExcludes { get; set; } = [];
        public List<string> WorkspaceLints { get; } = [];
        /// <summary>Gets dependency declarations keyed by local alias.</summary>
        public Dictionary<string, Dependency> Dependencies { get; } = new(StringComparer.Ordinal);
        /// <summary>Gets dependency defaults shared by workspace members.</summary>
        public Dictionary<string, Dependency> WorkspaceDependencies { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Discovers Cargo package and workspace projects under the target root.
    /// </summary>
    public static List<ProjectInfo> Discover(string rootPath, IReadOnlySet<string>? excludedDirs)
    {
        List<string> paths = new List<string>();
        CollectManifests(rootPath, excludedDirs, paths);
        List<Manifest> manifests = paths.Order(StringComparer.Ordinal).Select(Read).Where(m => m is not null).Cast<Manifest>().ToList();
        Manifest? ancestorWorkspace = FindAncestorWorkspace(rootPath);
        List<ProjectInfo> results = new List<ProjectInfo>();
        Dictionary<string, List<CargoLockedPackage>?> locks = new();
        foreach (Manifest? manifest in manifests)
        {
            if (manifest.Name is null)
            {
                continue;
            }

            Manifest? workspace;
            if (manifest.WorkspacePath is { } relativeWorkspace)
            {
                string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(manifest.Path)!, relativeWorkspace, "Cargo.toml"));
                workspace = manifests.FirstOrDefault(m => m.Path == path) ?? (File.Exists(path) ? Read(path) : null);
            }
            else
            {
                workspace = manifests.Where(m => m.IsWorkspace && IsWorkspaceCandidate(manifest, m))
                    .OrderByDescending(m => m.Path.Length).FirstOrDefault();
                if (workspace is null && ancestorWorkspace is not null && IsWorkspaceCandidate(manifest, ancestorWorkspace))
                {
                    workspace = ancestorWorkspace;
                }
            }
            string projectDir = System.IO.Path.GetDirectoryName(manifest.Path)!;
            string workspaceDir = workspace is null ? projectDir : System.IO.Path.GetDirectoryName(workspace.Path)!;
            SortedSet<string> references = new SortedSet<string>(StringComparer.Ordinal);
            SortedSet<string> packages = new SortedSet<string>(StringComparer.Ordinal);
            List<CargoDependency> dependencies = [];
            foreach (Dependency dependency in manifest.Dependencies.Values)
            {
                string alias = dependency.Alias;
                Dependency? inherited = null;
                if (dependency.Workspace)
                {
                    if (workspace?.WorkspaceDependencies.TryGetValue(alias, out inherited) != true)
                    {
                        ProviderErrors.Report($"{manifest.Path}: warning: workspace dependency '{alias}' could not be resolved; retaining its alias.");
                    }
                }
                CargoDependency fact = ProjectDependency(dependency, inherited, projectDir, workspaceDir, rootPath);
                dependencies.Add(fact);
                packages.Add(fact.Name);
                if (dependency.Kind == "normal")
                {
                    references.Add(fact.Name);
                }
            }
            if (!locks.TryGetValue(workspaceDir, out List<CargoLockedPackage>? locked))
            {
                locks[workspaceDir] = locked = ReadLockfile(System.IO.Path.Combine(workspaceDir, "Cargo.lock"));
            }
            results.Add(new RustProjectInfo(new ProjectInfo(manifest.Name, Relative(rootPath, manifest.Path),
                "rust", references.ToList(), packages.ToList(), []))
            {
                WorkspaceRoot = workspace is null ? "" : Relative(rootPath, workspaceDir),
                IsUsingWorkspaceLints = manifest.UsesWorkspaceLints,
                WorkspaceLints = workspace?.WorkspaceLints.Distinct().Order(StringComparer.Ordinal).ToList() ?? [],
                Dependencies = dependencies,
                WorkspaceDependencies = workspace?.WorkspaceDependencies.Values
                    .Select(d => ProjectDependency(d, null, workspaceDir, workspaceDir, rootPath)).ToList() ?? [],
                HasLockfile = locked is not null,
                LockedPackages = ResolveLockedPackages(locked, manifest.Name)
            });
        }
        return results;
    }

    private static string Relative(string root, string path) =>
        System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');

    private static CargoDependency ProjectDependency(Dependency dependency, Dependency? inherited,
        string projectDir, string workspaceDir, string root)
    {
        string? path = dependency.Path ?? inherited?.Path;
        return new(dependency.Alias, dependency.Package ?? inherited?.Package ?? dependency.Alias,
            dependency.Kind, dependency.Target, dependency.Version ?? inherited?.Version ?? "",
            (inherited?.Features ?? []).Concat(dependency.Features).Distinct(StringComparer.Ordinal).ToList(),
            path is null ? "" : Relative(root, System.IO.Path.GetFullPath(
                path, dependency.Path is null ? workspaceDir : projectDir)),
            path is not null, dependency.Workspace);
    }

    private static List<CargoLockedPackage> ResolveLockedPackages(List<CargoLockedPackage>? packages, string name)
    {
        if (packages is null)
        {
            return [];
        }
        CargoLockedPackage? root = packages.FirstOrDefault(p => p.Name == name && p.Source.Length == 0);
        if (root is null)
        {
            return [];
        }

        ILookup<string, CargoLockedPackage> byName = packages.ToLookup(p => p.Name, StringComparer.Ordinal);
        IEnumerable<CargoLockedPackage> Edges(CargoLockedPackage package)
        {
            foreach (string edge in package.Dependencies)
            {
                string[] parts = edge.Split(' ', 3);
                foreach (CargoLockedPackage candidate in byName[parts[0]])
                {
                    if ((parts.Length < 2 || parts[1] == candidate.Version) &&
                        (parts.Length < 3 || parts[2] == $"({candidate.Source})"))
                    {
                        yield return candidate;
                    }
                }
            }
        }

        HashSet<CargoLockedPackage> direct = Edges(root).ToHashSet();
        HashSet<CargoLockedPackage> seen = [root];
        Queue<CargoLockedPackage> queue = new(direct);
        List<CargoLockedPackage> result = [];
        while (queue.TryDequeue(out CargoLockedPackage? package))
        {
            if (!seen.Add(package))
            {
                continue;
            }
            result.Add(package with { IsDirect = direct.Contains(package) });
            foreach (CargoLockedPackage child in Edges(package))
            {
                queue.Enqueue(child);
            }
        }
        return result;
    }

    private static List<CargoLockedPackage>? ReadLockfile(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            List<CargoLockedPackage> packages = [];
            Dictionary<string, string>? fields = null;
            void FinishPackage()
            {
                if (fields is not null)
                {
                    packages.Add(new CargoLockedPackage(RequiredString(fields.GetValueOrDefault("name", "")),
                        RequiredString(fields.GetValueOrDefault("version", "")),
                        fields.TryGetValue("source", out string? source) ? RequiredString(source) : "")
                    {
                        Dependencies = fields.TryGetValue("dependencies", out string? deps) ? Strings(deps) : []
                    });
                }
            }

            foreach ((string text, _) in Entries(File.ReadAllText(path)))
            {
                if (text.StartsWith('['))
                {
                    FinishPackage();
                    fields = text == "[[package]]" ? new(StringComparer.Ordinal) : null;
                }
                else if (fields is not null)
                {
                    int separator = OutsideIndex(text, '=');
                    if (separator < 0)
                    {
                        throw new FormatException("expected key = value in lockfile package");
                    }
                    fields[text[..separator].Trim()] = text[(separator + 1)..].Trim();
                }
            }
            FinishPackage();
            return packages;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            ProviderErrors.Report($"{path}: warning: failed to read Cargo lockfile: {ex.Message}");
            return null;
        }
    }
    private static Manifest? FindAncestorWorkspace(string root)
    {
        for (string? directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(root));
            directory is not null; directory = System.IO.Path.GetDirectoryName(directory))
        {
            string path = System.IO.Path.Combine(directory, "Cargo.toml");
            if (File.Exists(path) && Read(path) is { IsWorkspace: true } workspace)
            {
                return workspace;
            }
        }
        return null;
    }

    private static bool IsWorkspaceCandidate(Manifest project, Manifest workspace)
    {
        string directory = System.IO.Path.GetDirectoryName(workspace.Path)!;
        string relative = Relative(directory, System.IO.Path.GetDirectoryName(project.Path)!);
        return !System.IO.Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal)
            && !workspace.WorkspaceExcludes.Any(pattern => FileSystemName.MatchesSimpleExpression(
                pattern.TrimEnd('/'), relative, ignoreCase: OperatingSystem.IsWindows()));
    }

    private static Manifest? Read(string path)
    {
        try
        {
            Manifest manifest = new Manifest(path);
            List<string> table = [];
            foreach ((string? text, int line) in Entries(File.ReadAllText(path)))
            {
                if (text.StartsWith('['))
                {
                    if (!text.EndsWith(']'))
                    {
                        throw new FormatException($"line {line}: unterminated table header");
                    }

                    bool array = text.StartsWith("[[", StringComparison.Ordinal);
                    table = KeyPath(text[(array ? 2 : 1)..^(array ? 2 : 1)]);
                    if (table.Count == 1 && table[0] == "workspace")
                    {
                        manifest.IsWorkspace = true;
                    }

                    continue;
                }
                int equals = OutsideIndex(text, '=');
                if (equals < 0)
                {
                    throw new FormatException($"line {line}: expected key = value");
                }

                List<string> key = KeyPath(text[..equals]);
                string value = text[(equals + 1)..].Trim();
                if (key.Count == 0 || value.Length == 0)
                {
                    throw new FormatException($"line {line}: missing key or value");
                }

                List<string> full = [.. table, .. key];
                if (full.SequenceEqual(["package", "name"]))
                {
                    manifest.Name = String(value) ?? throw new FormatException($"line {line}: package name must be a quoted string");
                }

                if (full.SequenceEqual(["package", "workspace"]))
                {
                    manifest.WorkspacePath = String(value);
                }

                if (full.SequenceEqual(["lints", "workspace"]))
                {
                    manifest.UsesWorkspaceLints = value == "true";
                }
                if (full.SequenceEqual(["workspace", "exclude"]))
                {
                    manifest.WorkspaceExcludes = Strings(value);
                }
                if (full.Count >= 4 && full[0] == "workspace" && full[1] == "lints")
                {
                    manifest.WorkspaceLints.Add($"{full[2]}.{full[3]}");
                }

                int depIndex = full[0] == "target" ? 2 : full[0] == "workspace" ? 1 : 0;
                if (full.Count <= depIndex + 1 || full[depIndex] is not ("dependencies" or "dev-dependencies" or "build-dependencies"))
                {
                    continue;
                }

                bool workspace = full[0] == "workspace";
                if (workspace)
                {
                    manifest.IsWorkspace = true;
                }

                Dictionary<string, Dependency> dependencies = workspace ? manifest.WorkspaceDependencies : manifest.Dependencies;
                string alias = full[depIndex + 1];
                string identity = workspace ? alias : string.Join(".", full.Take(depIndex + 2).Select(k => k.Length + ":" + k));
                if (!dependencies.TryGetValue(identity, out Dependency? dependency))
                {
                    dependencies.Add(identity, dependency = new Dependency
                    {
                        Alias = alias,
                        Kind = full[depIndex] switch { "dev-dependencies" => "dev", "build-dependencies" => "build", _ => "normal" },
                        Target = full[0] == "target" ? full[1] : ""
                    });
                }

                if (full.Count > depIndex + 2)
                {
                    Set(dependency, full[^1], value);
                }
                else if (value.StartsWith('{'))
                {
                    foreach (string field in Split(value[1..^1], ','))
                    {
                        int separator = OutsideIndex(field, '=');
                        if (separator < 0)
                        {
                            continue;
                        }

                        List<string> fieldKey = KeyPath(field[..separator]);
                        if (fieldKey.Count == 1)
                        {
                            Set(dependency, fieldKey[0], field[(separator + 1)..].Trim());
                        }
                    }
                }
                else
                {
                    dependency.Version = RequiredString(value);
                }
            }
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            ProviderErrors.Report($"{path}: warning: failed to read Cargo manifest: {ex.Message}");
            return null;
        }
    }

    private static void Set(Dependency dependency, string key, string value)
    {
        switch (key)
        {
            case "version": dependency.Version = RequiredString(value); break;
            case "path": dependency.Path = RequiredString(value); break;
            case "features": dependency.Features = Strings(value); break;
        }
        if (key == "package")
        {
            dependency.Package = String(value) ?? throw new FormatException("dependency package must be a quoted string");
        }

        if (key == "workspace")
        {
            if (value is not "true" and not "false")
            {
                throw new FormatException("dependency workspace must be a boolean");
            }

            dependency.Workspace = value == "true";
        }
    }

    private static string RequiredString(string value) =>
        String(value) ?? throw new FormatException("expected a quoted TOML string");

    private static List<string> Strings(string value)
    {
        if (!value.StartsWith('[') || !value.EndsWith(']'))
        {
            throw new FormatException("expected a TOML string array");
        }
        return Split(value[1..^1], ',').Select(item => item.Trim()).Where(item => item.Length > 0)
            .Select(RequiredString).ToList();
    }

    private static string? String(string value)
    {
        if (value.Length < 2)
        {
            return null;
        }

        if (value[0] == '\'' && value[^1] == '\'')
        {
            return value[1..^1];
        }

        if (value[0] != '"' || value[^1] != '"')
        {
            return null;
        }

        StringBuilder decoded = new StringBuilder();
        for (int i = 1; i < value.Length - 1; i++)
        {
            char c = value[i];
            if (c != '\\') { decoded.Append(c); continue; }
            if (++i >= value.Length - 1)
            {
                throw new FormatException("incomplete TOML string escape");
            }

            c = value[i];
            switch (c)
            {
                case 'b': decoded.Append('\b'); break;
                case 't': decoded.Append('\t'); break;
                case 'n': decoded.Append('\n'); break;
                case 'f': decoded.Append('\f'); break;
                case 'r': decoded.Append('\r'); break;
                case '"': case '\\': decoded.Append(c); break;
                case 'u':
                case 'U':
                    int digits = c == 'u' ? 4 : 8;
                    if (i + digits >= value.Length - 1 || !int.TryParse(value.AsSpan(i + 1, digits),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int scalar) || !Rune.IsValid(scalar))
                    {
                        throw new FormatException("invalid TOML Unicode escape");
                    }

                    decoded.Append(char.ConvertFromUtf32(scalar));
                    i += digits;
                    break;
                default: throw new FormatException($"invalid TOML escape '\\{c}'");
            }
        }
        return decoded.ToString();
    }

    private static List<string> KeyPath(string text) => Split(text.Trim(), '.')
        .Select(p => String(p.Trim()) ?? p.Trim()).ToList();

    private static int OutsideIndex(string text, char character)
    {
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (quote == '"' && c == '\\')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == character)
            {
                return i;
            }
        }
        return -1;
    }

    private static IEnumerable<string> Split(string text, char separator)
    {
        char quote = '\0';
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (quote == '"' && c == '\\')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '{' or '[' or '(')
            {
                depth++;
            }
            else if (c is '}' or ']' or ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                if (i > start)
                {
                    yield return text[start..i];
                }

                start = i + 1;
            }
        }
        if (quote != '\0' || depth != 0)
        {
            throw new FormatException("unbalanced quoted key or value");
        }

        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    // Joins multiline arrays/inline tables, respecting both TOML quoting styles and comments.
    private static IEnumerable<(string text, int line)> Entries(string source)
    {
        StringBuilder entry = new StringBuilder();
        char quote = '\0';
        bool triple = false;
        int depth = 0, line = 1, start = 1;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (quote != '\0')
            {
                entry.Append(c);
                if (c == '\\' && quote == '"' && i + 1 < source.Length)
                {
                    entry.Append(source[++i]);
                    if (source[i] == '\n')
                    {
                        line++;
                    }

                    continue;
                }
                if (c == quote)
                {
                    if (!triple)
                    {
                        quote = '\0';
                    }
                    else if (i + 2 < source.Length && source[i + 1] == quote && source[i + 2] == quote)
                    { entry.Append(source[++i]); entry.Append(source[++i]); quote = '\0'; triple = false; }
                }
                if (c == '\n')
                {
                    line++;
                }

                continue;
            }
            if (c == '#')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                c = '\n';
            }
            if (c is '"' or '\'')
            {
                quote = c;
                triple = i + 2 < source.Length && source[i + 1] == c && source[i + 2] == c;
                entry.Append(c);
                if (triple) { entry.Append(source[++i]); entry.Append(source[++i]); }
                continue;
            }
            if (c is '[' or '{')
            {
                depth++;
            }

            if (c is ']' or '}')
            {
                depth--;
            }

            if (depth < 0)
            {
                throw new FormatException($"line {line}: unexpected '{c}'");
            }

            if (c == '\n')
            {
                if (depth == 0)
                {
                    if (entry.ToString().Trim() is { Length: > 0 } text)
                    {
                        yield return (text, start);
                    }

                    entry.Clear();
                    start = line + 1;
                }
                else
                {
                    entry.Append(' ');
                }

                line++;
            }
            else
            {
                entry.Append(c);
            }
        }
        if (quote != '\0' || depth != 0)
        {
            throw new FormatException($"line {start}: unterminated quoted value or table");
        }

        if (entry.ToString().Trim() is { Length: > 0 } last)
        {
            yield return (last, start);
        }
    }

    private static void CollectManifests(string directory, IReadOnlySet<string>? excluded, List<string> result)
    {
        try
        {
            string path = System.IO.Path.Combine(directory, "Cargo.toml");
            if (File.Exists(path))
            {
                result.Add(System.IO.Path.GetFullPath(path));
            }

            foreach (string child in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
            {
                string name = System.IO.Path.GetFileName(child);
                if (name is "target" or ".git" || PathExclusions.IsExcludedDirectory(excluded, child)
                    || File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                CollectManifests(child, excluded, result);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProviderErrors.Report($"{directory}: warning: failed to discover Cargo manifests: {ex.Message}");
        }
    }
}
