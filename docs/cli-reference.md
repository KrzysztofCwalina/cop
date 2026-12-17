# CLI Reference

Complete reference for `cop.exe`.

```bash
cop <program> [options]
```

Options:

| Option | Description |
|--------|-------------|
| `-t <dir>` | Target directory |
| `-p <provider>` | Load a data provider (can be repeated: `-p csharp -p python`) |
| `-c <commands>` | Filter to specific named functions (comma-separated) |
| `-f <format>` | Output format: `text` (default) or `json` |
| `-d` / `-dd` / `-ddd` | Diagnostics to stderr: `-d` summaries, `-dd` + phase/parse timing, `-ddd` + per-item trace |
| `--ai-log <path>` | Append a transcript of each `ai.judge` interaction to a file |
| `--scope <mode>` | AI review subject: `auto` (default), `branch`, `pr`, or explicit `full` |
| `--base <ref>` | Branch comparison base; otherwise resolve the remote default branch |
| `--pr <number-or-url>` | Exact GitHub PR comparison; requires `--scope pr` |
| `--report-scope <mode>` | Report `all` static findings (default) or only `changes`; does not reduce analysis input |
| `--ai-config <path>` | AI endpoint configuration file (default: `~/.cop/ai.json`); replaces `COP_AI_CONFIG` |
| `--no-color` | Disable ANSI color (also auto-disabled when output is not a terminal) |
| `--no-user-checks` | Skip personal checks in `~/.cop/checks/` for this run |
| `-cql` | Transpile to CodeQL instead of running |
| `-h`, `--help` | Show help |
| `-v`, `--version` | Show version |

Help also accepts `-help`, `-?`, and `/?`. Root help always shows the complete
command list, including `cop update [--force]`, even when combined with
`--no-color`. Use `cop <command> --help` for command-specific options.

Normal text runs finish with a compact execution summary on **stderr**. When
packages need restoring, setup and analysis use the same aligned phase labels:

```text
  Packages  Restoring packages from 1 feed for Cop 2026.11.9.1
  Restored  csharp (github.com/KrzysztofCwalina/cop)
  Restored  code (github.com/KrzysztofCwalina/cop)
  Analyze   Analyzing source
  Summary   142 input files processed, 65 checks evaluated in 0.42s.
```

Already available packages need no setup messages; those runs show just the final
summary. Phase labels use restrained cyan (green for restored packages) only when
**stderr** is a terminal and `--no-color` is not set. Redirected status is plain
text, with no animated progress. Findings and program output stay on **stdout**;
JSON output stays machine-readable and omits the analysis transition and summary.
Restore failures retain the package, feed, and reason on stderr.

Checks are counted automatically; rule authors write nothing extra. A **check** is a
top-level `let` whose type is `[Violation]`, or an exported function declared to return
`[Violation]`. The count is the number of distinct checks actually evaluated, including
checks with **zero findings**. A `let` or function whose value only combines other
checks with `+` (a suite such as `let all = a + b`) or just refers to one (an alias such
as `let x = varDeclarations(cb)`) is not counted itself. Helpers, repeated applications
of the same check, and unused or opt-in checks that did not run add no checks. Running
the same check over several inputs still counts one check, not one per file or finding.

When no check was evaluated (for example a general data-processing program), the
summary instead reports **computations evaluated**: demanded distinct let bindings
plus callable entry commands. It does not claim these are checks.

The file count deduplicates input paths reported by providers during actual work,
including cached inputs and filesystem metadata inspection. Lazy queries count
only demanded files; producing the summary does not enumerate additional data.
Program/import files and dependency metadata are not counted merely because Cop
loads them. Bundled file providers report their inputs; external providers can use
`Cop.Core.ExecutionStatistics.RecordInputFile(path)` to participate. Inputs not
reported by a provider are not included. Elapsed time covers engine setup and
execution, excluding package restoration before the engine starts.

Program stdout and exit codes are unchanged. JSON mode (`-f json`) omits the
summary entirely. Runtime/parse failures show their errors without a completion
summary; a summary never asserts that findings are absent or analysis is complete.

## Exit Codes

| Code | Meaning |
|------|---------|
| `0` | Successful run or report; no violations or failed tests |
| `1` | Violations, failed tests, or an incomplete source-analysis model |
| `2` | Fatal error — program parse/runtime error, missing file, or invalid arguments |

Optional language-toolchain fallback notices are warnings on stderr, yellow in a
terminal and plain when redirected or `--no-color` is set. They do not by themselves
fail a run. A provider's source syntax or analysis failure is different: its diagnostic
is shown and the run exits nonzero, even if a check returned zero violations. An empty
or partial model must not masquerade as a clean analysis.

Use exit codes in CI pipelines:

```bash
cop checks.cop || exit 1
```

## cop run \<program\>

Run a program. The argument can be a `.cop` file, a URL, a local UPPERCASE function name, or a package name from a feed.

Running a **package** requires the explicit `run` verb. This way a mistyped or non-existent command surfaces as a clear `Unknown command` error instead of being silently treated as a package name to auto-restore from a feed:

```bash
cop run <program> [-t <target>] [-c <commands>] [-f text|json] [-d]
```

Local `.cop` files (and URLs) can also be run directly, without `run`:

```bash
cop <file.cop> [-t <target>] [-c <commands>] [-f text|json] [-d] [-cql]
```

### Resolution order

`cop run <program>` resolves the argument in this order:

1. If the argument ends in `.cop` → run that local file
2. If the argument is an HTTPS URL → download and run
3. If local `.cop` files define an UPPERCASE function with that name → run it
4. Otherwise → treat as a package name, auto-restore from feed, and run

A bare `cop <program>` (without `run`) only resolves steps 1–3. If none match, cop prints an `Unknown command` error rather than attempting a package restore — use `cop run <program>` to run a package.

For local scripts, declared local `feed` paths are checked before attempting a
remote restore, including on a machine with an empty package cache. Relative feeds
resolve from the declaring file's directory. The same decoded paths are used for
execution, verification, and imported package instructions; a locally available
import does not need a GitHub token or network access.

Packages from the default Cop feed are downloaded from the executable's matching
release tag, not the repository's moving default branch. Auto-restored packages
are cached in `~/.cop/packages/<cop-version>/`, so updating Cop cannot reuse an
older release's cache. CLR providers that reference a different Cop host version
are skipped and a compatible package is restored automatically. Successful
recovery is informational: Cop reports that matching packages are ready, without
changing local files. Detailed skipped-provider paths and versions are available
with `-d`. Failed resolution is an error; genuine source-analysis warnings and
errors are not suppressed. Compatible local and explicitly declared feeds retain
their normal precedence.

### Runtime performance

Compare runs against the same target, command selection, and package versions.
Package restoration is separate from analysis; a first run may also populate source
caches. Use ordinary runs for timing comparisons: detailed diagnostics and runtime
tracing add overhead.

Bind shared collection projections outside per-item filters. For example, compute
the allowed paths once rather than rebuilding `included-files.Path` for every call:

```cop skip
let included-paths = included-files.Path
let selected-calls = cb.Calls.WhereIn(item.File.Path, included-paths)
```

`let` bindings remain demand-driven and reuse their evaluated result. Completed
lazy collections also reuse their input buffer for counts and projections; member
values are still read on each projection, rather than cached across object changes.
Small function scopes and argument lists avoid dictionary and async-iterator
overhead; arguments still evaluate sequentially and honor cancellation.

Cop disables dynamic profile-guided optimization (PGO) by default to avoid
instrumentation and recompilation costs during batch analysis. Ordinary tiered
compilation remains enabled for long-lived sessions. To compare a workload with
dynamic PGO enabled, set `DOTNET_TieredPGO=1` before starting Cop.

### Change-focused reviews

These options apply to scripts, named local commands, URL scripts, and package
runs. Scope does **not** select a command or enable AI. Continue selecting an
opt-in AI command explicitly:

```powershell
cop cop-checks\main.cop -t . -c ai --scope branch --base origin/main
cop cop-checks\main.cop -t . -c ai --scope pr --pr 123
cop cop-checks\main.cop -t . -c ai --scope full
cop cop-checks\main.cop -t . --scope branch --base origin/main --report-scope changes
```

Branch scope compares the merge base with the final working tree, including
staged, unstaged, and non-ignored untracked changes. Automatic AI scope uses
the branch's remote default branch; missing or ambiguous history requires
`--base`. It never falls back to a full review. PR scope requires `gh` and an
exact, clean PR-head checkout, not a synthetic merge commit. It can fetch missing
comparison objects but never checks out or stashes files.

AI starts from the selected diff and can read/search eligible unchanged source
within `-t` through bounded read-only tools. It requires a tool-capable model
endpoint. Empty applicable changes make no model requests and are reported as
skipped on stderr. See [LLM checks](llm-checks.md) for context and review limits.

Static checks still use the complete target model. Changed-area reporting
filters structured findings before formatting and exit-code calculation;
global findings and review failures remain visible. This is not a comparison
of baseline findings and does not establish that a finding is newly introduced.
Full scope and changed-area reporting are incompatible.

`-om` remains a separate legacy gate: when the worktree is clean it skips the
run, even if a branch has committed changes. Omit it for committed branch/PR
reviews. Default static-only execution needs neither Git nor a comparison.

### Examples

Run all `.cop` files in the current directory:

```bash
cop
```

Run a specific file:

```bash
cop checks.cop
```

Run a package from a feed:

```bash
cop run csharp-checks
```

Run multiple packages:

```bash
cop run csharp-checks csharp-library-checks
```

Run a named UPPERCASE function defined in local `.cop` files:

```bash
cop MY-COMMAND
```

Run multiple named UPPERCASE functions:

```bash
cop -c LINT,FORMAT
```

Target a specific directory:

```bash
cop checks.cop -t src/
```

Target specific files:

```bash
cop checks.cop -t Program.cs,Startup.cs
```

Run a remote `.cop` file from a URL:

```bash
cop https://raw.githubusercontent.com/owner/repo/main/checks.cop
```

Load data providers to supply code collections:

```bash
cop run csharp-checks -t src/ -p csharp
cop run code-metrics -t . -p csharp -p python
cop run csharp-checks python-checks -t . -p csharp -p python
```

Output as JSON:

```bash
cop checks.cop -f json
```

Show diagnostics:

```bash
cop checks.cop -d
```

### CodeQL generation (`-cql`)

Generate standalone CodeQL `.ql` query files from cop checks. This transpiles your `.cop` predicates and filter chains into equivalent CodeQL `from`/`where`/`select` queries. Generated files are written to a `codeql/` subdirectory next to the source `.cop` file.

```bash
cop checks.cop -cql
```

Only Code provider collections are supported (`Code.Types`, `Code.Statements`, `Code.Calls`). If a predicate uses constructs that cannot be fully expressed in CodeQL, the transpiler reports an error and produces no output for that check.

Example — given this cop check:

```ruby
import code

predicate isGodClass(Type) => Type.Name:endsWith('Manager') && Modifiers:isSet(Public)

export let god-classes = Code.Types:isCSharp:isGodClass:toWarning('Avoid God classes')
```

Running `cop my-checks.cop -cql` generates `codeql/god_classes.ql`:

```ql
/**
 * @name god-classes
 * @description god-classes
 * @kind problem
 * @problem.severity warning
 * @id cop/god_classes
 */

import csharp

from RefType t
where t.getName().toLowerCase().matches("%manager")
  and t.isPublic()
select t, "Avoid God classes"
```

**Supported patterns:**

| Cop construct | CodeQL equivalent |
|---|---|
| `Code.Types` collection | `from RefType t` (or narrowed by Kind) |
| `Code.Statements` with Kind filter | `from MethodAccess m`, `from ThrowStmt s`, etc. |
| `Modifiers:isSet(Public)` | `t.isPublic()` |
| `Name:startsWith('X')` | `t.getName().toLowerCase().matches("x%")` |
| `Name:endsWith('Y')` | `t.getName().toLowerCase().matches("%y")` |
| `Kind == call` | `from MethodAccess` (type narrowing) |
| `BaseTypes:contains('IFoo')` | `exists(RefType base \| t.getABaseType() = base and ...)` |
| Language filter `:isCSharp` | `import csharp` |
| `toError` / `toWarning` | `@problem.severity error` / `warning` |

**Limitations:** Cross-provider checks (e.g., checks referencing both `Code.Types` and markdown documentation) cannot be expressed in CodeQL and will produce an error.

## cop test

Run `test` declarations in `.cop` files and report pass/fail results.

```bash
cop test [<file>] [-d]
```

| Argument / Option | Description |
|-------------------|-------------|
| `<file>` | `.cop` file or directory to test. When omitted, all `.cop` files in the current directory are used. |
| `-d` / `-dd` / `-ddd` | Diagnostics to stderr (increasing verbosity: summaries, timing, per-item trace) |

### Examples

Run all tests in the current directory:

```bash
cop test
```

Run tests in a specific file:

```bash
cop test tests/test-checks.cop
```

Run all tests in a directory:

```bash
cop test tests/cop/
```

Sample output:

```
  ✓ test-has-types
  ✓ test-public-types
  ✗ test-no-sleep: Thread.Sleep should not be used (found 2 items)

  3 tests, 2 passed, 1 failed
```

See [Testing with Agent Cop](testing-with-cop.md) for a full guide on writing tests.

## cop checks

From the repository root, run:

```bash
cop checks
```

That's all: Cop scans `cop-checks/`, generates a standalone website in a temporary
location, and opens it in your default browser. No server, output path, or flags are
needed. It does not execute checks or load providers.

The explorer opens on a compact overview of source groups and command membership.
The left navigation groups checks by workspace folder or imported package, with
nested subgroups (three or more levels are supported). Select a group for a dense,
paginated table led by what each rule does, or select a check to read its description
first. Names, locations, and command membership are compact secondary information;
the implementation is shown expanded, and command-level scope arguments expand on demand.
Search and command filters apply
across the tree; breadcrumbs and browser Back/Forward support drilling in and out.
Grouping uses existing source locations, not inferred topics or new annotations.

Optional source and export controls:

```bash
cop checks [<file.cop|directory>] [--output <file>] [--open]
```

A file path scans only that file; a directory scans its `.cop` files recursively.
Use `--output` (or `-o`) to save a shareable HTML file, and `--open` to also open that
saved file in a browser. Without `--output`, the catalogue is temporary and opens
automatically.

The catalogue lists unreferenced checks as well as checks reached from each local
command. It reports unresolved imports, cyclic compositions, and conditional membership
as warnings; warnings are written to stderr and produce exit code 1, but the catalogue
is still saved. Missing imports are not automatically restored.

```bash
cop checks
cop checks cop-checks --output checks.html
cop checks cop-checks/main.cop --open
```

### Renaming checks

```bash
cop checks rename <old-name> <new-name> [<file.cop|directory>]
```

Renames a check (a `let` or `function`) and updates every reference in the program's
`.cop` files (default folder: `cop-checks`; a file path uses its folder). Comments,
literal string text and member names such as `item.name` are left unchanged. Names
declared locally or by imported packages are refused, and the edited program is verified
before anything is written; if it would introduce errors, no file changes. A file whose
name matches the old check name (`old-name.cop`) is renamed too.

```bash
cop checks rename bad-names poorly-named-types
```

### GitHub Copilot app canvas

The **Check explorer** canvas is published as the `cop-check-explorer` plugin in this
repository's `cop` plugin marketplace. Add the marketplace `KrzysztofCwalina/cop` in the
app's **Customize** view and install the plugin, or run
`copilot plugin install cop-check-explorer@cop`. This repository enables the plugin for
its contributors through `.github/copilot/settings.json`.

Open the panel by asking the agent, or use an app canvas menu if your version offers one.
By default, it shows the session's `cop-checks` folder if present. Enter any Cop program
file or folder in the panel's path field to open it without asking the agent.

It uses the same explorer inside the app, with **Refresh** to regenerate in place
and agent actions to search or select a check. Checks and folders in the opened program
can be renamed inline with the small pencil icons. A pencil beside a check's source
location also renames its `.cop` file without changing declaration names; paths in
scripts and docs are not updated. Checks from
imported packages are read-only. Cop supporting `cop checks` must be on
PATH. Start a new session after installing the plugin.

See the [plugin guide](../plugins/cop-check-explorer/com.github.copilot/extensions/cop-check-explorer/README.md)
for setup, path selection, and actions. The standalone
`cop checks <file-or-folder>` page remains available without the app.

## cop help

Browse documentation for all standard packages in the
[Package Reference](https://krzysztofcwalina.github.io/cop/reference.html).
Its package tree includes APIs, check descriptions, and samples. The shared
deterministic agentic-code rules are grouped under **ai-slop-checks**; the older
**code-quality-checks** package forwards to it for compatibility.

Show help for the Cop language or a package.

```bash
cop help                  # General usage help
cop --help --no-color      # Same complete command list without color
cop update --help          # Self-update options, including --force
cop help language         # Full language reference
cop help <package>        # Package documentation (types, functions, samples)
```

| Argument | Description |
|----------|-------------|
| *(none)* | Print general usage help (same as `cop -h`) |
| `language` | Print the full Cop language reference (syntax, types, operators, patterns) |
| `<package>` | Print documentation for a package — exports, types, predicates, functions, and samples |

### Examples

Print the full language reference:

```bash
cop help language
```

Show documentation for the `code` package:

```bash
cop help code
```

### Package help resolution

`cop help <package>` looks for the package in this order:
1. `.cop/packages/<name>/` — locally restored packages
2. `packages/<name>/` — package repo layout
3. Parent directories containing `packages/<name>/`

If the package is not found locally, run `cop package restore` first.

## cop init

Generate agent integration files for coding agents so they can write and run cop rules in your project. By default this targets **GitHub Copilot**; pass `--claude` for **Claude Code**.

```bash
cop init [--claude] [--al] [--ag] [--ch] [--cop-cmd "<invocation>"]
cop init --cloud [--ch]
cop init --checks [--claude]
```

| Option | Description |
|--------|-------------|
| `--checks` | Generate cop checks from your existing instructions by shelling out to a coding agent (see below) |
| `--claude` | Generate Claude Code instructions instead of GitHub Copilot (or, with `--checks`, drive Claude Code instead of Copilot) |
| `--al` | Generate a local Claude Code hook (`.claude/settings.local.json`) and matching GitHub Copilot CLI hook (`.github/hooks/cop-check.*`); implies `--claude` |
| `--ag` | Generate a shared Claude Code hook (`.claude/settings.json`); implies `--claude` |
| `--ch` | Generate a GitHub Copilot CLI hook (`.github/hooks/cop-check.json` and `.github/hooks/cop-check.sh`) |
| `--cop-cmd "<invocation>"` | Command used to invoke cop in the generated files and hooks when cop is not on `PATH` (e.g. `"mise exec -- cop"`). Defaults to `cop`. |

Always creates `AGENTS.md` (the cross-agent standard, merged in-place and never clobbering your own content).

**Default (`cop init`) — GitHub Copilot:**
- `.github/copilot-instructions.md` — cop language context, discovered automatically by GitHub Copilot
- `.github/skills/cop/SKILL.md` — GitHub Copilot CLI agent skill to run cop checks
- `.github/hooks/cop-check.json` and `.github/hooks/cop-check.sh` — GitHub Copilot CLI hook (with `--ch`, or alongside the Claude hook with `--al`)

**`cop init --claude` — Claude Code:**
- `.claude/commands/cop.md` — Claude Code custom `/cop` command to run cop checks
- `.claude/settings.local.json` / `.claude/settings.json` — Claude Code hook (with `--al` / `--ag`)

The instruction files contain a concise cop language overview, common patterns, pointers to `cop help language` and `cop help <package>`, and guidance for reporting issues back to the cop project.

When `cop-checks/` exists, `cop init` also writes `.github/instructions/{package}.instructions.md` for every package it imports that ships agent guidance. This is the only time these files are written: running checks (`cop cop-checks/main.cop -t <folder>`) never writes into the checked folder.

The optional hooks run `cop cop-checks/main.cop -t . -om` automatically after the agent finishes a turn (Claude's `Stop` event / Copilot CLI's `agentStop` event), surfacing any violations back to the agent. The Claude hook is non-blocking; the Copilot CLI hook emits the `{"decision":"block","reason":"..."}` response expected by Copilot CLI when checks fail. `-om` skips analysis when the git working tree is unmodified.

> GitHub Copilot CLI loads hook files at startup, so restart any running CLI session after `cop init --ch` or `cop init --al`.

The instruction and command/skill files are safe to run repeatedly; cop sections are updated in place. Commit the generated files so your whole team benefits.

### Running cop through mise (or another wrapper)

If cop isn't on your `PATH` — for example you run it through [mise](https://mise.jdx.dev) so your toolchain stays version-locked — pass `--cop-cmd` so every generated file and hook invokes cop the way you do:

```bash
cop init --cop-cmd "mise exec -- cop"
```

This rewrites the run/verify/help commands throughout `AGENTS.md`, `.github/copilot-instructions.md`, the skill/command files, and the hooks to use that prefix (e.g. `mise exec -- cop cop-checks/main.cop -t .`), and adds a short "Invoking cop" note at the top of the instructions. The flag swaps only the cop **invocation** — the cop language/package references (`import cop`, `cop.parse()`, the `cop-checks/` folder) are left untouched. The default is `cop`, so omit the flag if cop is on your `PATH`.

The value is the invocation **prefix**; cop's arguments are appended to it, so any "run cop with these args" wrapper works (`mise exec -- cop`, a wrapper script, an absolute path). A mise *task* that needs an explicit `mise run cop -- <args>` separator is the one form a plain prefix can't express — use the `mise exec -- cop` tool form instead.

When cop detects a mise config (`mise.toml`, `.tool-versions`, …) and you didn't pass `--cop-cmd`, it prints a one-line hint suggesting the flag — it never edits files on its own.

### Example

```bash
cd my-project
cop init --ch
# Updated: AGENTS.md
# Created: .github/copilot-instructions.md
# Updated: .github/skills/cop/SKILL.md
# Wrote: .../.github/hooks/cop-check.json
# Wrote: .../.github/hooks/cop-check.sh
# 5 file(s) updated. Agents will now discover cop language context automatically.

cop init --claude
# Updated: AGENTS.md
# Updated: .claude/commands/cop.md
# 2 file(s) updated. Agents will now discover cop language context automatically.
```

### cop init --cloud

Run this at the repository root for GitHub Copilot cloud agent. It writes the usual
agent instructions and creates `.github/workflows/copilot-setup-steps.yml`, which
installs the latest released Agent Cop on the Ubuntu x64 runner. Commit the generated
files to the default branch. If the setup workflow already exists, Cop leaves it
unchanged; add the Cop installation to that workflow yourself.

The generated workflow installs the base CLI, not optional language frontends.
See the [Rust walkthrough](languages/rust.md) for rule examples and semantic analysis setup.

### cop init --checks

Generate cop checks **from your project's existing natural-language guidelines**. Instead of
generating the `.cop` files itself, cop shells out to an installed coding agent and asks it to
do the conversion — the agent reads `.github/copilot-instructions.md` (and `AGENTS.md`), writes
deterministic static checks under `cop-checks/`, and runs its own `cop verify cop-checks/`
fix-loop until they compile. cop then runs a final `cop verify` gate and reports.

```bash
cop init --checks            # drive GitHub Copilot CLI (copilot)
cop init --checks --claude   # drive Claude Code (claude)
```

**Prerequisites:**
- A coding-agent CLI on your `PATH`: `copilot` by default (install: <https://docs.github.com/copilot/how-tos/set-up/install-copilot-cli>), or `claude` with `--claude`.
- Project guidelines to convert: `.github/copilot-instructions.md` or `AGENTS.md` (run `cop init` first if you have neither).

The agent runs **non-interactively with tools enabled** so it can write files and run `cop verify`
without prompting — `copilot -p … --allow-all-tools` (or `claude -p … --permission-mode acceptEdits`).
Only guidelines that can be expressed as static checks are converted; vague or subjective ones are
skipped, and AI-based checks (`ai.judge`) are never generated. Review the generated `cop-checks/`
before committing, then run them with `cop cop-checks/main.cop -t .`.

```bash
cd my-project
cop init --checks
# Launching copilot to generate cop checks from your guidelines...
# ... (agent writes cop-checks/*.cop and runs cop verify) ...
# Verifying generated checks: cop verify cop-checks/
#   ✓ 3 file(s) verified successfully
# ✓ cop-checks/ generated and verified. Run: cop cop-checks/main.cop -t .
```

## cop lock

Lock files for tamper protection. Locked files are checksummed so modifications can be detected.

```bash
cop lock <files>
```

| Argument | Description |
|----------|-------------|
| `<files>` | One or more file paths to lock |

### Examples

Lock a single file:

```bash
cop lock checks.cop
```

Lock multiple files:

```bash
cop lock checks.cop rules.cop
```

## cop unlock

Unlock previously locked files. With no arguments, unlocks all locked files.

```bash
cop unlock [<files>]
```

| Argument | Description |
|----------|-------------|
| `<files>` | File paths to unlock. When omitted, all locked files are unlocked. |

### Examples

Unlock a specific file:

```bash
cop unlock checks.cop
```

Unlock all locked files:

```bash
cop unlock
```

## cop verify

Verify `.cop` program correctness without executing. It runs several static passes:

1. **Syntax** — parse every file.
2. **Imports** — resolve every imported package.
3. **Name binding** — every referenced name resolves (unresolved names are allowed where they may be runtime-provided, e.g. dynamic provider fields).
4. **Types** — declared types and fields exist.
5. **Static type checking** — function-call arguments are checked against the callee's declared signature, accounting for subtyping and trait conformance. This catches mismatches before runtime — for example anchoring `toError` on a value that is not a `TextFilePosition` (such as a `File`, or a collection). It is conservative: only confident, concrete mismatches are reported, so values whose type can't be inferred are never flagged.

```bash
cop verify [<path>] [--json] [--strict-structure]
```

| Argument | Description |
|----------|-------------|
| `<path>` | `.cop` file or directory to verify. When omitted, verifies all `.cop` files in the current directory. |
| `--json` | Emit structured diagnostics to stdout. |
| `--strict-structure` | Reject raw-text reads in structural checks, including aliases and reachable local/imported helpers. |
| `--allow-text-check <name>` | Explicit exception for one user-approved local check binding or predicate. Repeat for additional approved names. Requires `--strict-structure`; unknown names and wildcards are errors. |

```bash
cop verify checks.cop
cop verify cop-checks/
cop verify cop-checks/ --strict-structure
```

### Structural check authoring

Structural requirements must query parsed facts: declarations in `Types`/`Methods`,
invocations in `Calls`, modifiers, names, imports, and `Parent`/`Children`/`Ancestors`
relationships. Discover these with `cop help code`, then `cop help <language>` for
language-specific fields. String comparisons on parsed names are legitimate; reconstructing
syntax from source text is not, regardless of whether it uses regex, equality, `contains`,
or other string operations.

Strict mode is an opt-in, conservative authoring gate. It rejects reads of `Source`, `Text`,
`PreviousText`, `NextText`, `Content`, `ContentHash`, `Condition`, `Expression`, `Arguments`,
`Signature`, `ApiAsText`, `DefaultValue`, `Documentation`, and diagnostic `Message` outside
presentation contexts, plus `read()`, implicit source-object text conversions, unresolved
text conversions, and dynamic object field lookups/indexing. Add explicit semantic type
annotations when a conversion's input cannot be inferred. This includes
unused local declarations and reachable imported helpers, but not unused imported checks.
These field names are conservatively reserved even on custom objects. Semantic fields such
as `Name`, `TypeName`, `MemberName`, `Keywords`, `Modifiers`, and `File.Usings` remain available.

Source excerpts are allowed directly in violation messages (`toError`, `toWarning`, `toInfo`,
`toViolation`) and the `Message`/`Source` fields of `Violation` objects. A raw-text alias
declared outside a message is still rejected, even if later used only for display. Existing
programs retain their behavior without `--strict-structure`. This policy is not a security
sandbox or a proof that an arbitrary external provider implements semantic analysis.

If a required fact is missing, the agent must explain the gap. **Before writing any
text-based check, it must ask the user whether that is okay**, including the proposed
approximation's limitations. Without approval, leave that check unimplemented and report
why. After explicit approval for a named check:

```bash
cop verify cop-checks/ --strict-structure --allow-text-check approved-check
```

An exception follows that check's dependencies; it does not exempt other callers of shared
helpers. The verifier accepts the supplied exception, not proof of user consent: agents must never
grant themselves approval. `cop init --checks` uses strict verification automatically and,
because its agent runs non-interactively, reports text-only candidates as skipped.

Use strict verification as a gate before running checks:

```bash
cop verify cop-checks/ --strict-structure && cop cop-checks/main.cop -t .
```

> `cop verify` checks correctness statically; it does not execute the program. Some failures (e.g. a value's runtime shape) can only surface when the checks are run — see `cop init --checks`, whose final gate runs the generated checks, not just verifies them.

## cop repl

Launch an interactive REPL session. Loads `.cop` files from the current directory.

```bash
cop repl
```

See [Working with the REPL](repl.md) for a full walkthrough.

## cop update

Self-update cop to the latest release from GitHub. Detects your platform automatically
and installs into `~/.cop` (`%USERPROFILE%\.cop\cop.exe` on Windows), regardless of
where the command was launched. Publishing a host-platform build uses the same
installation location.

```bash
cop update
```

If you are already on the latest release, `cop update` says so and exits without downloading
anything. It still migrates the running executable to the canonical location when
needed. Use `cop update --force` to reinstall the latest release anyway (e.g. to
repair a corrupted install).

```bash
cop update --force
```

To install a downloaded or locally published executable without accessing GitHub:

```powershell
.\cop.exe update --local
```

To enable semantic Rust analysis, install the optional Rust frontend bundle
(`cop-rust-<rid>.zip`) from the latest release beside the executable. Without it, Rust
analysis is syntax-only. Once installed, later `cop update` runs refresh it automatically.

```bash
cop update --rust
```

Windows installation adds `~/.cop` to user PATH and removes old repository
`install\win-x64` / `install\win-arm64` PATH entries and the legacy
`~/.dotnet/tools/cop.exe`. Other .NET tools and their PATH entry are preserved.
Open a new terminal after migration. Build outputs are retained for testing, not
used as PATH installations. Existing Cop configuration and package caches in
`~/.cop` are preserved, as is an explicitly installed optional Rust bundle.
On Linux/macOS, add `~/.cop` to your shell PATH and remove other Cop installation
directories yourself; Cop does not edit shell startup files.

### Updating

Cop does not install updates automatically — run `cop update` to download and install the
latest release on demand. This keeps runs predictable and never overwrites a locally
built/installed binary behind your back.

To help you stay current, cop shows two non-blocking, interactive-only notices (printed to
stderr in colour; suppressed in pipes/CI, so scripted output is never affected):

- **Update available** — at most **once a day**, cop checks GitHub for a newer release. If one
  exists, it prints a yellow reminder to run `cop update`. The reminder persists on every run
  until you update; the network check itself happens only once per day.
- **What's new** — the first run after you update prints a short bulleted summary of the new
  features with a link to the full release notes, covering **every version since the one you last
  ran** (so the notes for any versions you skipped are included too). A mistyped or unknown
  command shows only its error — it never triggers this summary.

State for these notices is kept in `~/.cop/update-check.json`.

## User Checks

Personal `.cop` check files that run automatically alongside project checks. Place them in `~/.cop/checks/` and they'll be included in every cop run — no repo modification needed.

This is useful for:
- Personal coding rules you want across all your repos
- Augmenting team rules with your own checks
- Working on repos you don't own (no need to commit personal rules)

### Directory Layout

```
~/.cop/checks/
├── my-naming-rules.cop           # Global — runs on ALL repos
├── my-style.cop                  # Global
├── azure-sdk-for-net/            # Only when in azure-sdk-for-net repo
│   └── sdk-conventions.cop
└── my-project/                   # Only when in my-project repo
    └── extra-checks.cop
```

- **Top-level** `*.cop` files are global — they run on every repo.
- **Subdirectory** `*.cop` files are repo-specific — they only run when the current repo name matches the subdirectory name.

### Repo Name Matching

Cop determines the current repo name by:
1. Git remote origin URL (extracts the repo name, e.g., `github.com/org/my-repo` → `my-repo`)
2. Git root directory name (fallback)
3. Current working directory name (fallback)

### Example

Create a personal check that ensures all public C# types have XML doc comments:

```cop
# ~/.cop/checks/require-docs.cop
import csharp-checks
import code

predicate needsDocs(Type) => Type.IsPublic && Type.DocComment.Length == 0

export let missing-docs = csharp.Types:needsDocs
    :toWarning('{item.Name} in {item.File.Path} is public but has no doc comment')
```

Now `cop` will include this check in every run, alongside whatever checks the repo defines.

### Opt-out

Pass `--no-user-checks` to skip personal checks in `~/.cop/checks/` for a run.

## cop vscode

Download and install the Cop VS Code extension (syntax highlighting and IntelliSense for `.cop` files). Downloads from the latest GitHub release and installs into every edition found in your home folder: VS Code (`~/.vscode/extensions/`) and VS Code Insiders (`~/.vscode-insiders/extensions/`). When neither folder exists it installs into VS Code.

```bash
cop vscode              # every installed edition
cop vscode --insiders   # only VS Code Insiders
cop vscode --stable     # only VS Code
```

## cop package

Manage cop packages — browse, restore, scaffold, validate, publish, and search.

```bash
cop package <subcommand>
```

### cop package list

Browse all available packages across configured feeds.
The default Cop feed lists packages from the installed Cop version's release tag,
the same tag used by restore. Packages added after that release won't appear.

```bash
cop package list
```

### cop package commands

Show the named entry-point functions and exports of a package.

```bash
cop package commands <package>
```

```bash
cop package commands csharp-checks
```

### cop package restore

Restore packages declared in a `.cop` file. Downloads packages from GitHub feeds, resolves transitive dependencies, and places files under the `.cop/` directory in the project root (e.g., `.cop/packages/`, `.cop/checks/`).

```bash
cop package restore [<file>]
```

| Argument | Description |
|----------|-------------|
| `<file>` | `.cop` file whose package declarations to restore. When omitted, all `.cop` files in the current directory are used. |

The `.cop` file must declare at least one GitHub feed (`feed 'github.com/owner/repo'`) and one or more `import` statements. The restore command reads these declarations, downloads the packages, and resolves dependencies transitively.

```bash
cop package restore
cop package restore checks.cop
```

Set `GITHUB_TOKEN` environment variable for private repos or to avoid rate limits.

### cop package new

Scaffold a new package directory with the standard structure.

```bash
cop package new <name>
```

| Argument | Description |
|----------|-------------|
| `<name>` | Name for the new package |

```bash
cop package new my-rules
```

### cop package validate

Validate a package's structure and metadata.

```bash
cop package validate <name>
```

| Argument | Description |
|----------|-------------|
| `<name>` | Package name or path to validate |

```bash
cop package validate my-rules
```

### cop package publish

Validate and publish a package version to a feed.

```bash
cop package publish <name>
```

| Argument | Description |
|----------|-------------|
| `<name>` | Package name or path to publish |

```bash
cop package publish my-rules
```

### cop package search

Search for packages across configured feeds.

```bash
cop package search <query>
```

| Argument | Description |
|----------|-------------|
| `<query>` | Search term to match against package names and descriptions |

```bash
cop package search csharp
cop package search 'naming conventions'
```

### cop package feed

Manage package feeds — add, remove, and list configured feed sources.

```bash
cop package feed <action>
```

```bash
cop package feed list
cop package feed add <url>
cop package feed remove <url>
```

## CI Integration

```yaml
# GitHub Actions
- name: Install cop
  run: |
    curl -L https://github.com/KrzysztofCwalina/cop/releases/latest/download/cop-linux-x64.zip -o cop.zip
    unzip cop.zip && chmod +x cop && mv cop /usr/local/bin/

- name: Run checks
  run: cop
```
