// Dispatches CLI entry points, resolves run targets, and coordinates command execution.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Linq;
using Cop.Cli.Commands;
using Cop.Lang.Ast;
using Cop.Repl;

// Diagnostic verbosity from -d / -dd / -ddd (replaces the former COP_*_DIAG / COP_TRACE / COP_PARSE_DIAG env vars).
int diagLevel = args.Contains("-ddd") ? 3 : args.Contains("-dd") ? 2 : args.Contains("-d") ? 1 : 0;
Cop.Core.CopDiagnostics.Level = diagLevel;
bool diag = diagLevel >= 1;

// --ai-log <path> replaces the former COP_AI_LOG env var.
int aiLogIdx = Array.IndexOf(args, "--ai-log");
if (aiLogIdx >= 0 && aiLogIdx + 1 < args.Length)
{
    Cop.Core.CopDiagnostics.AiLogPath = args[aiLogIdx + 1];
}

// --no-color replaces the former NO_COLOR env var (color is also auto-disabled for non-terminal output).
if (args.Contains("--no-color"))
{
    ConsoleMarkdown.NoColor = true;
}

// --no-user-checks replaces the former COP_NO_USER_CHECKS env var.
if (args.Contains("--no-user-checks"))
{
    RunCommand.ShouldSkipUserChecks = true;
}

// Known verbs (subcommands) — anything else is treated as a program to run
HashSet<string> knownVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "run", "test", "syntax", "verify", "langserver", "lock", "unlock", "help", "package", "repl", "init", "update", "vscode", "checks"
};

// Once-a-day "new version available" notice + a "what's new" summary after an update.
// Interactive only and fail-silent, so it never blocks or pollutes scripted/CI output. Also
// suppressed for help/version/update and for an unknown/misspelled command, so a typo prints
// only the "unknown command" error instead of a stale post-update summary.
if (!Console.IsErrorRedirected && StartupNotices.ShouldShow(args, knownVerbs, ResolvesToRunnable))
{
    await VersionNotifier.NotifyAsync();
}

long clrStartupMs = 0;
if (diag)
{
    Process process = Process.GetCurrentProcess();
    clrStartupMs = (long)(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
    Console.Error.WriteLine($"[diag] Process startup: {clrStartupMs}ms");
}

// Bare invocation (no command): show the getting-started screen (never runs anything).
if (args.Length == 0)
{
    return ExecuteDefault();
}

// Help is uniform across every command, intercepted before any dispatch:
//   cop -h / cop --help     -> the command list (main help)
//   cop <command> -h        -> detailed help for that command (options + examples)
if (args.Length == 1 && IsHelpFlag(args[0]))
{
    CliHelp.PrintMainHelp();
    return 0;
}
if (args.Length >= 2 && knownVerbs.Contains(args[0]) &&
    (IsHelpFlag(args[1]) || RequestsManualHelp(args)))
{
    CliHelp.PrintCommandHelp(args[0]);
    return 0;
}

// System.CommandLine reserves 'help' as a directive, so intercept it before parsing
if (args[0] == "help")
{
    string? helpArg = args.Length >= 2 ? args[1] : null;
    return await HelpCommand.ExecuteAsync(helpArg);
}

// cop init — generate agent instruction files
if (args[0] == "init")
{
    HashSet<string> knownInitOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--claude", "--al", "--ag", "--ch", "--checks", "--cloud", "--cop-cmd" };
    bool cloud = false;
    bool checks = false;

    // Extract the --cop-cmd value (supports "--cop-cmd <value>" and "--cop-cmd=<value>")
    // before the unknown-option scan, so its value is never mistaken for an option.
    string? copCmd = null;
    string[] initArgs = args.Skip(1).ToArray();
    for (int i = 0; i < initArgs.Length; i++)
    {
        string arg = initArgs[i];
        if (arg.Equals("--cop-cmd", StringComparison.OrdinalIgnoreCase))
        {
            if (i + 1 >= initArgs.Length)
            {
                Console.Error.WriteLine("Option '--cop-cmd' requires a value, e.g. --cop-cmd \"mise exec -- cop\".");
                return 1;
            }
            copCmd = initArgs[++i];
            continue;
        }
        if (arg.StartsWith("--cop-cmd=", StringComparison.OrdinalIgnoreCase))
        {
            copCmd = arg["--cop-cmd=".Length..];
            continue;
        }
        if (arg.StartsWith('-') && !knownInitOptions.Contains(arg))
        {
            Console.Error.WriteLine($"Unknown option '{arg}'. Known options: --checks, --claude, --al, --ag, --ch, --cloud, --cop-cmd");
            return 1;
        }
        cloud |= arg.Equals("--cloud", StringComparison.OrdinalIgnoreCase);
        checks |= arg.Equals("--checks", StringComparison.OrdinalIgnoreCase);
    }
    // cop init --checks — shell out to a coding agent to convert existing instructions into cop rules
    if (checks)
    {
        if (cloud)
        {
            Console.Error.WriteLine("Run 'cop init --cloud' separately from 'cop init --checks'.");
            return 1;
        }
        return await ChecksCommand.ExecuteAsync(
            args.Contains("--claude") ? InstructionAgent.Claude : InstructionAgent.Copilot);
    }
    bool localHook = args.Contains("--al");
    bool globalHook = args.Contains("--ag");
    bool copilotHook = args.Contains("--ch");
    // Default generates GitHub Copilot instructions; --claude (or a Claude hook flag) switches to Claude Code.
    bool claude = args.Contains("--claude") || localHook || globalHook;
    return InitCommand.Execute(new InitializationOptions
    {
        Agent = claude ? InstructionAgent.Claude : InstructionAgent.Copilot,
        IsLocalHookEnabled = localHook,
        IsGlobalHookEnabled = globalHook,
        IsCopilotHookEnabled = copilotHook,
        IsCloudEnabled = cloud,
        CopCommand = copCmd
    });
}

// cop update — self-update from GitHub releases
if (args[0] == "update")
{
    return await UpdateCommand.ExecuteAsync(new UpdateOptions
    {
        IsForced = args.Contains("--force") || args.Contains("-f"),
        IsLocal = args.Contains("--local"),
        IsRustRequested = args.Contains("--rust")
    });
}

// cop vscode — install VS Code extension
if (args[0] == "vscode")
{
    return await VscodeCommand.ExecuteAsync(args.Skip(1).ToArray());
}

// cop checks — inspect repository check declarations without running them
if (args[0].Equals("checks", StringComparison.OrdinalIgnoreCase))
{
    return await CheckCatalogueCommand.ExecuteFromArgsAsync(args.Skip(1).ToArray());
}

// Explicit run: `cop run <package|file.cop|url|command>` resolves and runs anything,
// including auto-restoring a package from a feed.
if (args[0].Equals("run", StringComparison.OrdinalIgnoreCase))
{
    return await ResolveAndRunAsync(
        args.Length > 1 ? args[1..] : Array.Empty<string>(), diag, allowPackages: true);
}

// Bare `cop <name>` for a non-verb, non-switch token: run a local .cop file, URL, or a
// local UPPERCASE command, but DON'T auto-restore packages. Requiring explicit `cop run`
// for packages means a mistyped or non-existent verb surfaces as a clear error instead of
// a confusing "package not found" feed restore.
if (!knownVerbs.Contains(args[0]) && !args[0].StartsWith('-') && !args[0].StartsWith('/'))
{
    return await ResolveAndRunAsync(args, diag, allowPackages: false);
}

RootCommand rootCommand = new RootCommand
{
    Description = HelpCommand.Banner
};

// Keep parser help aliases consistent with the manually dispatched commands.
Option? defaultHelp = rootCommand.Options.FirstOrDefault(o => o is HelpOption);
if (defaultHelp != null)
{
    rootCommand.Options.Remove(defaultHelp);
}

rootCommand.Options.Add(new HelpOption("-h", "--help", "-help", "-?", "/?"));

// Replace built-in --version with -v/--version
Option? defaultVersion = rootCommand.Options.FirstOrDefault(o => o is VersionOption);
if (defaultVersion != null)
{
    rootCommand.Options.Remove(defaultVersion);
}

VersionOption versionOption = new VersionOption("-v", "--version");
rootCommand.Options.Add(versionOption);

rootCommand.Add(TestCommand.Create());
rootCommand.Add(SyntaxCommand.Create());
rootCommand.Add(VerifyCommand.Create());
rootCommand.Add(LangServerCommand.Create());
rootCommand.Add(LockCommand.Create());
rootCommand.Add(UnlockCommand.Create());

// cop repl — launch interactive REPL
Command replCommand = new Command("repl", "Launch interactive REPL");
replCommand.SetAction(async (_, cancellationToken) =>
{
    string scriptsDir = Directory.GetCurrentDirectory();
    await using ReplSession session = new ReplSession(scriptsDir, scriptsDir);
    return await session.RunAsync(cancellationToken);
});
rootCommand.Add(replCommand);

Command packageCommand = new Command("package", "Manage cop packages");
packageCommand.Add(PackageListCommand.Create());
packageCommand.Add(ListCommand.Create());
packageCommand.Add(RestoreCommand.Create());
packageCommand.Add(NewCommand.Create());
packageCommand.Add(ValidateCommand.Create());
packageCommand.Add(PublishCommand.Create());
packageCommand.Add(SearchCommand.Create());
packageCommand.Add(FeedCommand.Create());
rootCommand.Add(packageCommand);

ParseResult parseResult = rootCommand.Parse(args);
// The parser's command tree excludes manually dispatched verbs, so its root help is incomplete.
if (parseResult.CommandResult.Command == rootCommand && parseResult.Action != versionOption.Action &&
    (args.Any(IsHelpFlag) || parseResult.Errors.Count > 0))
{
    bool helpRequested = args.Any(IsHelpFlag);
    if (!helpRequested)
    {
        foreach (ParseError error in parseResult.Errors)
        {
            WriteError(error.Message);
        }
    }

    CliHelp.PrintMainHelp();
    return helpRequested ? 0 : 1;
}
return await parseResult.InvokeAsync();

/// <summary>
/// Resolves and runs a target: a local .cop file, an HTTPS URL, a local UPPERCASE command,
/// or (only when <paramref name="allowPackages"/> is true) one or more package names that are
/// auto-restored from a feed. When packages aren't allowed and nothing else matches, prints a
/// clear "Unknown command" error instead of attempting a package restore.
/// </summary>
static async Task<int> ResolveAndRunAsync(string[] runArgs, bool diag, bool allowPackages)
{
    Cop.Core.ReviewOptions reviewOptions;
    try
    {
        (runArgs, reviewOptions) = ReviewArguments.Parse(runArgs);
    }
    catch (ArgumentException ex)
    {
        WriteError(ex.Message);
        return 2;
    }

    if (runArgs.Length == 0)
    {
        // `cop run` exists to run a *named* target, so with nothing to resolve it's a usage error.
        // (A bare `cop` — with no `run` — is what runs local .cop files / shows getting-started.)
        WriteError("'cop run' needs a target: a package, a .cop file, or a url.");
        PrintRunUsage();
        return 2;
    }

    string firstArg = runArgs[0];

    // Local programs and remote scripts share option parsing.
    if (firstArg.EndsWith(".cop", StringComparison.OrdinalIgnoreCase) ||
        firstArg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        firstArg.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        IsLocalCommand(firstArg, Directory.GetFiles(Directory.GetCurrentDirectory(), "*.cop", SearchOption.TopDirectoryOnly)))
    {
        // Extract known flags (-t, -f, -d, -c, -om, -p) from remaining args
        string? copTarget = null;
        string? copFormat = null;
        string? copCommands = null;
        bool copDiag = diag;
        bool copOnlyIfModified = false;
        bool copProfile = false;
        List<string> copProviders = new List<string>();
        List<string> programArgs = new List<string>();
        string[] remaining = runArgs.Length > 1 ? runArgs[1..] : Array.Empty<string>();
        for (int i = 0; i < remaining.Length; i++)
        {
            if (remaining[i] == "-t" && i + 1 < remaining.Length)
            {
                copTarget = remaining[++i];
            }
            else if (remaining[i] == "-f" && i + 1 < remaining.Length)
            {
                copFormat = remaining[++i];
            }
            else if (remaining[i] == "-c" && i + 1 < remaining.Length)
            {
                copCommands = remaining[++i];
            }
            else if (remaining[i] == "-p" && i + 1 < remaining.Length)
            {
                copProviders.Add(remaining[++i]);
            }
            else if (remaining[i] == "-d" || remaining[i] == "-dd" || remaining[i] == "-ddd")
            {
                copDiag = true;
            }
            else if (remaining[i] == "-om")
            {
                copOnlyIfModified = true;
            }
            else if (remaining[i] == "-rp")
            {
                copProfile = true;
            }
            else if (remaining[i] == "--no-color" || remaining[i] == "--no-user-checks") { /* handled globally */ }
            else if (remaining[i] == "--ai-log" && i + 1 < remaining.Length)
            {
                i++; // value consumed globally
            }
            else
            {
                programArgs.Add(remaining[i]);
            }
        }
        return await RunCommand.ExecuteAsync(firstArg, new RunOptions
        {
            Arguments = programArgs.Count > 0 ? programArgs : null,
            Target = copTarget,
            OutputFormat = copFormat,
            CommandNames = string.IsNullOrEmpty(copCommands) ? null : copCommands.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            IsDiagnosticEnabled = copDiag,
            ShouldSkipUnmodifiedTargets = copOnlyIfModified,
            ProviderNames = copProviders.Count > 0 ? copProviders : null,
            IsRuleProfilingEnabled = copProfile,
            ReviewOptions = reviewOptions
        });
    }

    // 4. Otherwise → treat all leading non-switch args as package names
    string[] packages = runArgs.TakeWhile(a => !a.StartsWith('-') && !a.StartsWith('/')).ToArray();

    if (packages.Length == 0)
    {
        // `cop run` followed only by options/flags — nothing to run.
        PrintRunUsage();
        return 2;
    }

    if (!allowPackages)
    {
        // Bare `cop <name>`: never silently treat a (mis)typed command as a package.
        return UnknownCommandError(packages);
    }

    string[] remainingArgs = runArgs.Skip(packages.Length).ToArray();

    // Parse common options from remaining args
    string? target = null;
    string? rules = null;
    string? format = "text";
    bool isDiag = diag;
    bool isOnlyIfModified = false;
    List<string> pkgProviders = new List<string>();
    for (int i = 0; i < remainingArgs.Length; i++)
    {
        if (remainingArgs[i] == "-t" && i + 1 < remainingArgs.Length)
        {
            target = remainingArgs[++i];
        }
        else if (remainingArgs[i] == "-c" && i + 1 < remainingArgs.Length)
        {
            rules = remainingArgs[++i];
        }
        else if (remainingArgs[i] == "-f" && i + 1 < remainingArgs.Length)
        {
            format = remainingArgs[++i];
        }
        else if (remainingArgs[i] == "-p" && i + 1 < remainingArgs.Length)
        {
            pkgProviders.Add(remainingArgs[++i]);
        }
        else if (remainingArgs[i] == "-d" || remainingArgs[i] == "-dd" || remainingArgs[i] == "-ddd")
        {
            isDiag = true;
        }
        else if (remainingArgs[i] == "-om")
        {
            isOnlyIfModified = true;
        }
    }

    string rootPath = target != null ? Path.GetFullPath(target) : Directory.GetCurrentDirectory();
    string[]? rulesFilter = null;
    if (!string.IsNullOrEmpty(rules))
    {
        rulesFilter = rules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    return await RunCommand.ExecutePackagesAsync(packages, new RunOptions
    {
        Target = rootPath,
        CommandNames = rulesFilter,
        OutputFormat = format,
        IsDiagnosticEnabled = isDiag,
        ShouldSkipUnmodifiedTargets = isOnlyIfModified,
        ProviderNames = pkgProviders.Count > 0 ? pkgProviders : null,
        ReviewOptions = reviewOptions
    });
}

static bool IsHelpFlag(string arg) => arg is "-h" or "--help" or "-help" or "-?" or "/?";

static bool RequestsManualHelp(string[] commandArgs)
{
    if (commandArgs[0] is not ("init" or "update" or "vscode"))
    {
        return false;
    }

    for (int i = 1; i < commandArgs.Length; i++)
    {
        if (commandArgs[0] == "init" && commandArgs[i].Equals("--cop-cmd", StringComparison.OrdinalIgnoreCase))
        {
            i++;
        }
        else if (IsHelpFlag(commandArgs[i]))
        {
            return true;
        }
    }
    return false;
}

/// <summary>
/// Prints an "Unknown command" error for a bare invocation, suggesting a close known verb
/// (if any) and the explicit `cop run` form for actually running a package.
/// </summary>
static int UnknownCommandError(string[] tokens)
{
    string name = tokens.Length > 0 ? tokens[0] : "";
    WriteError($"unknown command '{name}'.");

    string? suggestion = SuggestVerb(name);
    if (suggestion != null)
    {
        Console.Error.WriteLine($"did you mean 'cop {suggestion}'?");
    }

    Console.Error.WriteLine($"to run a package, use: cop run {string.Join(' ', tokens)}");
    Console.Error.WriteLine("run 'cop -h' to see available commands.");
    return 2;
}

static void PrintRunUsage()
{
    Console.Error.WriteLine("usage: cop run <package|file.cop|url> [args] [options]");
    Console.Error.WriteLine("run 'cop -h' for more options.");
}

/// <summary>Writes a lower-case "error: &lt;message&gt;" to stderr, with the prefix in red when colour is enabled.</summary>
static void WriteError(string message)
{
    if (!Console.IsErrorRedirected && !ConsoleMarkdown.NoColor)
    {
        ConsoleColor prev = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.Write("error: ");
        Console.ForegroundColor = prev;
        Console.Error.WriteLine(message);
    }
    else
    {
        Console.Error.WriteLine($"error: {message}");
    }
}

/// <summary>
/// Returns the known verb closest to <paramref name="input"/> by edit distance, or null when
/// nothing is close enough to be a helpful suggestion.
/// </summary>
static string? SuggestVerb(string input)
{
    string[] verbs = { "run", "test", "syntax", "verify", "langserver", "lock", "unlock", "help", "package", "repl", "init", "update", "vscode", "checks" };
    string? best = null;
    int bestDist = int.MaxValue;
    string lower = input.ToLowerInvariant();
    foreach (string v in verbs)
    {
        int d = Levenshtein(lower, v);
        if (d < bestDist) { bestDist = d; best = v; }
    }
    // Scale tolerance with length so short tokens don't match unrelated verbs.
    return best != null && bestDist <= 3 && bestDist * 2 <= input.Length ? best : null;
}

static int Levenshtein(string a, string b)
{
    int[,] d = new int[a.Length + 1, b.Length + 1];
    for (int i = 0; i <= a.Length; i++)
    {
        d[i, 0] = i;
    }

    for (int j = 0; j <= b.Length; j++)
    {
        d[0, j] = j;
    }

    for (int i = 1; i <= a.Length; i++)
    {
        for (int j = 1; j <= b.Length; j++)
        {
            int cost = a[i - 1] == b[j - 1] ? 0 : 1;
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
        }
    }

    return d[a.Length, b.Length];
}

/// <summary>
/// True when a bare leading token names something cop can actually run — a .cop file, an HTTPS
/// URL, or a command defined in a local .cop file. Used to decide whether to show the startup
/// version notices: an unknown token returns false so a typo shows only the "unknown command"
/// error (and not a stale post-update summary).
/// </summary>
static bool ResolvesToRunnable(string token)
{
    if (token.EndsWith(".cop", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    try
    {
        string cwd = Directory.GetCurrentDirectory();
        string[] localCopFiles = Directory.GetFiles(cwd, "*.cop", SearchOption.TopDirectoryOnly);
        return localCopFiles.Length > 0 && IsLocalCommand(token, localCopFiles);
    }
    catch
    {
        return false;
    }
}

/// <summary>
/// Checks if any local .cop file defines a command with the given name.
/// </summary>
static bool IsLocalCommand(string name, string[] copFiles)
{
    foreach (string file in copFiles)
    {
        try
        {
            string source = File.ReadAllText(file);
            ModuleNode module = Cop.Lang.Parser.CopParser.Parse(source, file);
            foreach (Declaration decl in module.Declarations)
            {
                if (decl is Cop.Lang.Ast.CommandDecl cmd && cmd.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (decl is Cop.Lang.Ast.FunctionDecl func && func.IsCommand
                    && func.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch { }
    }
    return false;
}

/// <summary>
/// Bare invocation (`cop` with no command): show the main help (identical to `cop -h`). It
/// never runs anything — running requires an explicit `cop run <target>` or `cop <file.cop>`.
/// </summary>
static int ExecuteDefault()
{
    CliHelp.PrintMainHelp();
    return 0;
}
