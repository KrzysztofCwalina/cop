// Exposes Rust-specific declaration and statement facts through runtime accessors.

using Cop.Core;
using Cop.Providers.SourceModel;
using static Cop.Providers.RustProjectInfo;

namespace Cop.Providers;

/// <summary>
/// Rust-specific runtime bindings. Extends the shared <see cref="CodeBindings"/> with the
/// <c>RustType</c> cop type so Rust-only fields (traits, impl blocks, unsafe) resolve to real
/// data when a check narrows with <c>:asRust</c>. The shared CodeBindings/CodeSchema stay
/// untouched — Rust specifics live only here, keyed to the <see cref="RustTypeDeclaration"/>
/// CLR type, which the runtime selects per item by CLR-type mapping.
/// </summary>
public static class RustBindings
{
    /// <summary>
    /// Extends shared bindings with Rust-specific source-model accessors.
    /// </summary>
    public static RuntimeBindings Build()
    {
        RuntimeBindings bindings = CodeBindings.Build();

        // Only Rust emits RustTypeDeclaration, so this mapping never affects other languages.
        bindings.ClrTypeMappings[typeof(RustTypeDeclaration)] = "RustType";

        // RustType accessors = all base Type accessors (which cast to the TypeDeclaration base,
        // so they work on the subclass too) + the Rust-only fields.
        Dictionary<string, Func<object, object?>> rustAccessors = new Dictionary<string, Func<object, object?>>(bindings.Accessors["Type"])
        {
            ["IsTrait"] = o => (object)((RustTypeDeclaration)o).IsTrait,
            ["IsImpl"] = o => (object)((RustTypeDeclaration)o).IsImpl,
            ["IsUnsafe"] = o => (object)((RustTypeDeclaration)o).IsUnsafe,
            ["IsUnion"] = o => (object)((RustTypeDeclaration)o).IsUnion,
            ["IsTupleStruct"] = o => (object)((RustTypeDeclaration)o).IsTupleStruct,
            ["IsUnitStruct"] = o => (object)((RustTypeDeclaration)o).IsUnitStruct,
            ["IsNegativeImpl"] = o => (object)((RustTypeDeclaration)o).IsNegativeImpl,
            ["IsTestCode"] = o => ((RustTypeDeclaration)o).IsTestCode,
        };
        bindings.Accessors["RustType"] = rustAccessors;

        bindings.ClrTypeMappings[typeof(RustMethodDeclaration)] = "RustMethod";
        Dictionary<string, Func<object, object?>> rustMethodAccessors = new Dictionary<string, Func<object, object?>>(bindings.Accessors["Method"])
        {
            ["IsUnsafe"] = o => (object)((RustMethodDeclaration)o).IsUnsafe,
            ["IsConst"] = o => (object)((RustMethodDeclaration)o).IsConst,
            ["IsExtern"] = o => (object)((RustMethodDeclaration)o).IsExtern,
            ["IsTestCode"] = o => ((RustMethodDeclaration)o).IsTestCode,
        };
        bindings.Accessors["RustMethod"] = rustMethodAccessors;

        bindings.ClrTypeMappings[typeof(RustStatementInfo)] = "RustStatement";
        Dictionary<string, Func<object, object?>> rustStatementAccessors = new Dictionary<string, Func<object, object?>>(bindings.Accessors["Statement"])
        {
            ["IsMacroCall"] = o => (object)((RustStatementInfo)o).IsMacroCall,
            ["IsPanic"] = o => (object)((RustStatementInfo)o).IsPanic,
            ["IsTestCode"] = o => ((RustStatementInfo)o).Method is RustMethodDeclaration { IsTestCode: true },
        };
        bindings.Accessors["RustStatement"] = rustStatementAccessors;

        bindings.ClrTypeMappings[typeof(RustProjectInfo)] = "RustProject";
        bindings.Accessors["RustProject"] = new(bindings.Accessors["Project"])
        {
            ["WorkspaceRoot"] = o => ((RustProjectInfo)o).WorkspaceRoot,
            ["UsesWorkspaceLints"] = o => ((RustProjectInfo)o).IsUsingWorkspaceLints,
            ["WorkspaceLints"] = o => ((RustProjectInfo)o).WorkspaceLints,
            ["Dependencies"] = o => ((RustProjectInfo)o).Dependencies,
            ["WorkspaceDependencies"] = o => ((RustProjectInfo)o).WorkspaceDependencies,
            ["HasLockfile"] = o => ((RustProjectInfo)o).HasLockfile,
            ["LockedPackages"] = o => ((RustProjectInfo)o).LockedPackages,
        };
        bindings.ClrTypeMappings[typeof(CargoDependency)] = "CargoDependency";
        bindings.Accessors["CargoDependency"] = new()
        {
            ["Alias"] = o => ((CargoDependency)o).Alias,
            ["Name"] = o => ((CargoDependency)o).Name,
            ["Kind"] = o => ((CargoDependency)o).Kind,
            ["Target"] = o => ((CargoDependency)o).Target,
            ["Version"] = o => ((CargoDependency)o).Version,
            ["Features"] = o => ((CargoDependency)o).Features,
            ["Path"] = o => ((CargoDependency)o).Path,
            ["IsPath"] = o => ((CargoDependency)o).IsPath,
            ["Inherited"] = o => ((CargoDependency)o).Inherited,
        };
        bindings.ClrTypeMappings[typeof(CargoLockedPackage)] = "CargoLockedPackage";
        bindings.Accessors["CargoLockedPackage"] = new()
        {
            ["Name"] = o => ((CargoLockedPackage)o).Name,
            ["Version"] = o => ((CargoLockedPackage)o).Version,
            ["Source"] = o => ((CargoLockedPackage)o).Source,
            ["IsDirect"] = o => ((CargoLockedPackage)o).IsDirect,
        };
        CodeBindings.AddDerivedAsyncAccessors(bindings);
        return bindings;
    }
}
