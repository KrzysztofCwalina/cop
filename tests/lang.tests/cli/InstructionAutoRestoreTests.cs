using Cop.Cli.Commands;
using NUnit.Framework;

namespace Cop.Tests.Lang.Cli;

/// <summary>
/// End-to-end tests that <c>cop run</c> never writes instruction files into the checked folder,
/// while the placement used by <c>cop init</c> writes an imported package's instructions into
/// <c>.github/instructions/{name}.instructions.md</c> with the correct applyTo front-matter,
/// idempotently.
/// </summary>
[TestFixture]
[NonParallelizable]
public class InstructionAutoRestoreTests
{
    private static string NewTempRepo()
    {
        var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "instr-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // A .git marker makes this temp dir a self-contained repo, guarding against any future
        // regression where placement might walk up into the real cop repository and pollute it.
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    private static void WriteLocalInstructionPackage(string repo, string name, string applyTo, string instructionBody)
    {
        var pkg = Path.Combine(repo, "packages", name);
        Directory.CreateDirectory(Path.Combine(pkg, "src"));
        Directory.CreateDirectory(Path.Combine(pkg, "instructions"));
        File.WriteAllText(Path.Combine(pkg, "cop.json"),
            $"{{ \"name\": \"{name}\", \"version\": \"1.0.0\", \"title\": \"Demo\", \"description\": \"d\", \"authors\": \"a\", \"applyTo\": \"{applyTo}\" }}");
        File.WriteAllText(Path.Combine(pkg, "src", $"{name}.cop"), "let demoValue = 42\n");
        File.WriteAllText(Path.Combine(pkg, "instructions", "guide.md"), instructionBody);
    }

    private static async Task<int> RunInRepoAsync(string repo, string copFileName)
    {
        var previousCwd = Directory.GetCurrentDirectory();
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        try
        {
            Directory.SetCurrentDirectory(repo);
            using var so = new StringWriter();
            using var se = new StringWriter();
            Console.SetOut(so);
            Console.SetError(se);
            return await RunCommand.ExecuteAsync(Path.Combine(repo, copFileName),
                new RunOptions { Target = repo });
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            Directory.SetCurrentDirectory(previousCwd);
        }
    }

    [Test]
    public async Task Run_DoesNotWriteInstructionsIntoTheCheckedFolder()
    {
        var repo = NewTempRepo();
        try
        {
            WriteLocalInstructionPackage(repo, "demo-instr-checks", "**/*.cs", "# Demo Guide\n\nUse PascalCase.\n");
            File.WriteAllText(Path.Combine(repo, "program.cop"),
                "import demo-instr-checks\ncommand MAIN = foreach [1 2] => 'n={item}'\n");

            var exit = await RunInRepoAsync(repo, "program.cop");
            Assert.That(exit, Is.EqualTo(0), "program should run cleanly");
            Assert.That(Directory.Exists(Path.Combine(repo, ".github")), Is.False,
                "cop run must not write .github/instructions into the target; only cop init does");
        }
        finally { TryDelete(repo); }
    }

    [Test]
    public void InitPlacement_PlacesImportedPackageInstructions_Idempotently()
    {
        var repo = NewTempRepo();
        try
        {
            WriteLocalInstructionPackage(repo, "demo-instr-checks", "**/*.cs", "# Demo Guide\n\nUse PascalCase.\n");
            var checks = Path.Combine(repo, "cop-checks");
            Directory.CreateDirectory(checks);
            File.WriteAllText(Path.Combine(checks, "main.cop"),
                $"feed '{Path.Combine(repo, "packages").Replace('\\', '/')}'\nimport demo-instr-checks\ncommand MAIN = foreach [1 2] => 'n={{item}}'\n");

            RunCommand.PlaceInstructionsForImports(checks, repo, null);

            var placed = Path.Combine(repo, ".github", "instructions", "demo-instr-checks.instructions.md");
            Assert.That(File.Exists(placed), Is.True, "cop init should place package instructions");
            Assert.That(File.ReadAllText(placed).Replace("\r\n", "\n"),
                Is.EqualTo("---\napplyTo: '**/*.cs'\n---\n\n# Demo Guide\n\nUse PascalCase.\n"));

            // Placing again must not change the file (no working-tree churn).
            var before = File.ReadAllBytes(placed);
            RunCommand.PlaceInstructionsForImports(checks, repo, null);
            Assert.That(File.ReadAllBytes(placed), Is.EqualTo(before), "second placement must not rewrite the file");
        }
        finally { TryDelete(repo); }
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}
