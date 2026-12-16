using Cop.Providers.SourceModel;

namespace Cop.Providers;

/// <summary>Exposes Cargo manifest and lockfile facts alongside a shared project.</summary>
internal sealed record RustProjectInfo(ProjectInfo Project) : ProjectInfo(Project)
{
    public string WorkspaceRoot { get; init; } = "";
    public bool UsesWorkspaceLints { get; init; }
    public List<string> WorkspaceLints { get; init; } = [];
    public List<CargoDependency> Dependencies { get; init; } = [];
    public List<CargoDependency> WorkspaceDependencies { get; init; } = [];
    public bool HasLockfile { get; init; }
    public List<CargoLockedPackage> LockedPackages { get; init; } = [];

    internal sealed record CargoDependency(string Alias, string Name, string Kind, string Target,
        string Version, List<string> Features, string Path, bool IsPath, bool Inherited);

    internal sealed record CargoLockedPackage(string Name, string Version, string Source)
    {
        public bool IsDirect { get; init; }
        public List<string> Dependencies { get; set; } = [];
    }
}
