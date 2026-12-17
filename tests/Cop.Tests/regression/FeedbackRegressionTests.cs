using Cop.Providers;
using NUnit.Framework;

namespace Cop.Tests;

/// <summary>
/// Executing regressions for Rust-developer feedback: containsAll, optional (missing) values,
/// package-qualified files.files() (#134), and .gitignore-aware discovery.
/// </summary>
[TestFixture]
public class FeedbackRegressionTests
{
    private string _root = null!;
    private string _target = null!;
    private static readonly string Repo = FindRepo();

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "cop-feedback-" + Guid.NewGuid().ToString("N"));
        _target = Path.Combine(_root, "target");
        Directory.CreateDirectory(_target);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task<EngineResult> RunAsync(string program)
    {
        string scripts = Path.Combine(_root, "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "main.cop"), program);
        return await Engine.RunAsync(scripts, _target, new EngineRunOptions
        {
            AdditionalFeedPaths = [Path.Combine(Repo, "packages")],
        });
    }

    [Test]
    public async Task ContainsAll_IsFalseWhenAnyValueIsMissing()
    {
        var result = await RunAsync("""
            import code
            let listAll = ['alpha', 'beta', 'gamma']:containsAll(['alpha', 'gamma'])
            let listMissing = ['alpha', 'beta']:containsAll(['alpha', 'delta'])
            let textAll = 'RegexCache':containsAll(['regex', 'cache'])
            let textMissing = 'RegexCache':containsAll(['regex', 'pool'])
            command MAIN = {
                print('list:{listAll}:{listMissing};text:{textAll}:{textMissing}')
                0
            }
            """);

        Assert.That(result.HasFatalErrors, Is.False, string.Join("\n", result.Errors));
        Assert.That(result.Outputs.Select(o => o.Message), Is.EqualTo(new[] { "list:true:false;text:true:false" }));
    }

    [Test]
    public async Task OptionalParameter_AcceptsMissingValueAtRuntime()
    {
        var result = await RunAsync("""
            type Note = { Text : string }
            type Item = { Name : string, Note : Note? }
            let items : [Item] = [{ Name = 'a', Note = { Text = 'todo' } }, { Name = 'b' }]
            predicate isTodo(Note?) => Note != nic && Note.Text == 'todo'
            command MAIN = foreach items.Where(isTodo(item.Note)) => '{item.Name}'
            """);

        Assert.That(result.HasFatalErrors, Is.False, string.Join("\n", result.Errors));
        Assert.That(result.Outputs.Select(o => o.Message), Is.EqualTo(new[] { "a" }));
    }

    [Test]
    public async Task Issue134_FilesPackageFilesProducesFileViolationsWhenImportedBeforeCode()
    {
        File.WriteAllText(Path.Combine(_target, "notes.txt"), "x");
        var result = await RunAsync("""
            import files
            import code
            let stray = files.files():toError('{item.Name} is not allowed at the root')
            command MAIN = CHECK(stray)
            """);

        Assert.That(result.HasFatalErrors, Is.False, string.Join("\n", result.Errors));
        Assert.That(result.Outputs.Select(o => o.Message), Has.Some.Contains("notes.txt is not allowed at the root"));
        Assert.That(result.Outputs.Count(o => o.Message.Contains("is not allowed at the root")), Is.EqualTo(1));
    }

    [Test]
    public async Task GitIgnoredPaths_AreExcludedFromFilesAndParsers()
    {
        var init = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "init -q")
        {
            WorkingDirectory = _target, UseShellExecute = false, CreateNoWindow = true
        })!;
        init.WaitForExit();
        Assert.That(init.ExitCode, Is.EqualTo(0), "git init failed");
        File.WriteAllText(Path.Combine(_target, ".gitignore"), "target/\n*.log\n");
        Directory.CreateDirectory(Path.Combine(_target, "src"));
        Directory.CreateDirectory(Path.Combine(_target, "target", "debug"));
        File.WriteAllText(Path.Combine(_target, "src", "Kept.cs"), "namespace N; class Kept { }");
        File.WriteAllText(Path.Combine(_target, "target", "debug", "Ignored.cs"), "namespace N; class Ignored { }");
        File.WriteAllText(Path.Combine(_target, "build.log"), "log");

        var result = await RunAsync("""
            import files
            import code
            import csharp
            let cb = codebase(csharp.parse())
            let folderNames = files.folders().Text('{item.Name}')
            let fileNames = files.files().Text('{item.Name}')
            let typeNames = cb.Types.Text('{item.Name}')
            command MAIN = {
                print('folders:{folderNames}')
                print('files:{fileNames}')
                print('types:{typeNames}')
                0
            }
            """);

        Assert.That(result.HasFatalErrors, Is.False, string.Join("\n", result.Errors));
        string output = string.Join("\n", result.Outputs.Select(o => o.Message));
        Assert.That(output, Does.Not.Contain("target").And.Not.Contain("Ignored").And.Not.Contain("build.log"), output);
        Assert.That(output, Does.Contain("folders:src").And.Contain("Kept.cs").And.Contain("types:Kept"), output);
    }

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "cop.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
