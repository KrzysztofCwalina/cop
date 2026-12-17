using Cop.Cli.Commands;
using NUnit.Framework;

namespace Cop.Tests.Lang.Cli;

[TestFixture]
public class VscodeCommandTests
{
    private string _home = null!;

    [SetUp]
    public void SetUp()
    {
        _home = Path.Combine(TestContext.CurrentContext.WorkDirectory, "vscode-home", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_home);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_home, recursive: true);

    private string Stable => Path.Combine(_home, ".vscode", "extensions");
    private string Insiders => Path.Combine(_home, ".vscode-insiders", "extensions");

    [Test]
    public void Default_InstallsIntoEveryInstalledEdition()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".vscode"));
        Directory.CreateDirectory(Path.Combine(_home, ".vscode-insiders"));
        Assert.That(VscodeCommand.ResolveExtensionDirectories(_home, false, false), Is.EqualTo(new[] { Stable, Insiders }));
    }

    [Test]
    public void Default_FindsInsidersOnlyInstallation()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".vscode-insiders"));
        Assert.That(VscodeCommand.ResolveExtensionDirectories(_home, false, false), Is.EqualTo(new[] { Insiders }));
    }

    [Test]
    public void Default_FallsBackToStableWhenNoEditionIsInstalled()
        => Assert.That(VscodeCommand.ResolveExtensionDirectories(_home, false, false), Is.EqualTo(new[] { Stable }));

    [Test]
    public void ExplicitFlags_SelectOnlyRequestedEditions()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".vscode"));
        Assert.That(VscodeCommand.ResolveExtensionDirectories(_home, false, true), Is.EqualTo(new[] { Insiders }));
        Assert.That(VscodeCommand.ResolveExtensionDirectories(_home, true, false), Is.EqualTo(new[] { Stable }));
    }
}
