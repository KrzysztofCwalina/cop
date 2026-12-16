// Extends the shared source schema with Rust declaration and statement facts.

using Cop.Core;

namespace Cop.Providers;

/// <summary>
/// Rust-specific provider schema. Extends the shared <see cref="CodeSchema"/> with the
/// <c>RustType</c> type (a subtype of <c>Type</c>) so the runtime type registry knows
/// <c>RustType &lt;: Type</c> and resolves its Rust-only fields. The shared CodeSchema is
/// left untouched — Rust specifics live only here.
/// </summary>
public static class RustSchema
{
    private static readonly ProviderSchema s_schema = Build();

    /// <summary>Serializes the Rust provider schema as UTF-8 JSON.</summary>
    public static ReadOnlyMemory<byte> GetJson() => s_schema.ToJson();

    private static ProviderSchema Build() => CodeSchema.Extend(
        CodeSchema.BoolSubtype("RustType", "Type",
            "IsTrait", "IsImpl", "IsUnsafe", "IsUnion", "IsTupleStruct", "IsUnitStruct", "IsNegativeImpl", "IsTestCode"),
        CodeSchema.BoolSubtype("RustMethod", "Method",
            "IsUnsafe", "IsConst", "IsExtern", "IsTestCode"),
        CodeSchema.BoolSubtype("RustStatement", "Statement",
            "IsMacroCall", "IsPanic", "IsTestCode"),
        new ProviderTypeSchema
        {
            Name = "RustProject", Base = "Project",
            Properties = [Property("WorkspaceRoot"), Property("UsesWorkspaceLints", "bool"),
                Property("WorkspaceLints", collection: true), Property("Dependencies", "CargoDependency", true),
                Property("WorkspaceDependencies", "CargoDependency", true), Property("HasLockfile", "bool"),
                Property("LockedPackages", "CargoLockedPackage", true)]
        },
        new ProviderTypeSchema
        {
            Name = "CargoDependency",
            Properties = [Property("Alias"), Property("Name"), Property("Kind"), Property("Target"),
                Property("Version"), Property("Features", collection: true), Property("Path"),
                Property("IsPath", "bool"), Property("Inherited", "bool")]
        },
        new ProviderTypeSchema
        {
            Name = "CargoLockedPackage",
            Properties = [Property("Name"), Property("Version"), Property("Source"), Property("IsDirect", "bool")]
        });

    private static ProviderPropertySchema Property(string name, string type = "string", bool collection = false) =>
        new() { Name = name, Type = type, IsCollection = collection };
}
