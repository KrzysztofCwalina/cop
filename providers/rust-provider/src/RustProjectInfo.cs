// Cargo manifest and lockfile facts exposed on Rust projects.

using Cop.Providers.SourceModel;

namespace Cop.Providers;

/// <summary>Exposes Cargo manifest and lockfile facts alongside a shared project.</summary>
internal sealed record RustProjectInfo(ProjectInfo Project) : ProjectInfo(Project)
{
    /// <summary>Gets the workspace root path, or empty when the crate is not in a workspace.</summary>
    public string WorkspaceRoot { get; init; } = "";

    /// <summary>Gets whether the crate opts into the workspace lints with <c>[lints] workspace = true</c>.</summary>
    public bool IsUsingWorkspaceLints { get; init; }

    /// <summary>Gets the lint names declared in the workspace <c>[workspace.lints]</c> table.</summary>
    public List<string> WorkspaceLints { get; init; } = [];

    /// <summary>Gets the crate's normal, dev, and build dependencies.</summary>
    public List<CargoDependency> Dependencies { get; init; } = [];

    /// <summary>Gets the dependencies declared in <c>[workspace.dependencies]</c>.</summary>
    public List<CargoDependency> WorkspaceDependencies { get; init; } = [];

    /// <summary>Gets whether a Cargo.lock file was found for the crate.</summary>
    public bool HasLockfile { get; init; }

    /// <summary>Gets the locked packages reachable from the crate.</summary>
    public List<CargoLockedPackage> LockedPackages { get; init; } = [];

    internal sealed record CargoDependency(string Alias, string Name, string Kind, string Target,
        string Version, List<string> Features, string Path, bool IsPath, bool Inherited);

    internal sealed record CargoLockedPackage(string Name, string Version, string Source)
    {
        public bool IsDirect { get; init; }
        public List<string> Dependencies { get; set; } = [];
    }
}
