# Exercise the host executable and each shipped source provider before packaging.
param(
    [Parameter(Mandatory = $true)]
    [string]$Executable,
    [ValidateSet('csharp', 'python', 'javascript', 'go', 'java', 'rust', 'cop')]
    [ValidateCount(1, 7)]
    [string[]]$Languages = @('csharp', 'python', 'javascript', 'go', 'java', 'rust', 'cop'),
    [string]$RustBundlePath
)

$ErrorActionPreference = 'Stop'
$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$Executable = [System.IO.Path]::GetFullPath($Executable)
$smokeDir = Join-Path ([System.IO.Path]::GetTempPath()) ("cop-provider-smoke-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $smokeDir | Out-Null
$fixtures = @(
    @{ Language = 'csharp'; Extension = '.cs'; Source = 'class Alpha { void Run(string value) { ping(value); } }'; Malformed = 'class Alpha {' },
    @{ Language = 'python'; Extension = '.py'; Source = "class Alpha:`n    def Run(self, value):`n        ping(value)`n"; Malformed = "class Alpha:`n    def Run(" },
    @{ Language = 'javascript'; Extension = '.js'; Source = 'class Alpha { Run(value) { ping(value); } }'; Malformed = 'class Alpha { Run(' },
    @{ Language = 'go'; Extension = '.go'; Source = "package fixture`ntype Alpha struct {}`nfunc (a Alpha) Run(value string) { ping(value) }"; Malformed = "package fixture`nfunc Run(" },
    @{ Language = 'java'; Extension = '.java'; Source = 'class Alpha { void Run(String value) { ping(value); } }'; Malformed = 'class Alpha { void Run(' },
    @{ Language = 'rust'; Extension = '.rs'; Source = 'pub struct Alpha; impl Alpha { fn Run(&self, value: &str) { ping(value); } }'; Malformed = 'pub struct Alpha {' },
    @{ Language = 'cop'; Extension = '.cop'; Source = "type Alpha = { Value : string }`nfunction Run(value : string) => ping(value)"; Malformed = 'type Alpha = { Value :' }
)

function Test-RustProjectSmoke {
    $target = Join-Path $smokeDir 'rust-project'
    $crate = Join-Path $target 'member'
    New-Item -ItemType Directory -Path $crate -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $target 'Cargo.toml') -Encoding utf8 -Value @'
[workspace]
members = ["member"]
[workspace.dependencies]
direct = { version = "1", features = ["example"] }
[workspace.lints.rust]
unsafe_code = "warn"
'@
    Set-Content -LiteralPath (Join-Path $crate 'Cargo.toml') -Encoding utf8 -Value @'
[package]
name = "member"
version = "0.1.0"
edition = "2024"
[lib]
path = "sample.rs"
[dependencies]
direct.workspace = true
[lints]
workspace = true
'@
    Set-Content -LiteralPath (Join-Path $target 'Cargo.lock') -Encoding utf8 -Value @'
version = 4
[[package]]
name = "member"
version = "0.1.0"
dependencies = ["direct"]
[[package]]
name = "direct"
version = "1.0.0"
source = "registry+https://github.com/rust-lang/crates.io-index"
dependencies = ["leaf"]
[[package]]
name = "leaf"
version = "2.0.0"
source = "registry+https://github.com/rust-lang/crates.io-index"
'@
    Set-Content -LiteralPath (Join-Path $crate 'sample.rs') -Encoding utf8 -Value @'
pub mod outer {
    #[cfg(test)]
    mod tests {
        pub struct Fixture;
        #[test]
        fn helper() { unsafe { probe(); } }
        unsafe fn probe() {}
    }
    fn production() {}
}
'@
    $programDir = Join-Path $smokeDir 'rust-project-checks'
    New-Item -ItemType Directory -Path $programDir | Out-Null
    $program = Join-Path $programDir 'main.cop'
    $feed = (Join-Path $RepoRoot 'packages').Replace('\', '/').Replace("'", "\'")
    Set-Content -LiteralPath $program -Encoding utf8 -Value @"
feed '$feed'
import code
import rust
let cb = rust.parse()
let types = cb.Types:asRust.Where(item.Name == 'Fixture' && item.IsTestCode && item.Namespace == 'outer::tests')
let methods = cb.Methods:asRust.Where(item.IsTestCode)
let blocks = cb.Statements:asRust:isUnsafeBlock.Where(item.IsTestCode)
let projects = cb.Projects:asRust.Where(item.UsesWorkspaceLints && item.WorkspaceRoot == '.' && item.HasLockfile)
command MAIN = foreach projects => 'RUST-FACTS {types.Count} {methods.Count} {blocks.Count} {item.WorkspaceLints.Count} {item.Dependencies.Count} {item.LockedPackages.Where(!item.IsDirect).Count}'
"@
    $verification = Invoke-SmokeProcess @('verify', $program) $programDir
    if ($verification.ExitCode -ne 0) {
        throw "Rust project smoke failed verification:`n$($verification.Stdout)`n$($verification.Stderr)"
    }
    foreach ($run in 1..2) {
        $result = Invoke-SmokeProcess @($program, '-t', $target, '--no-color') $programDir
        if ($result.ExitCode -ne 0 -or $result.Stdout.Trim() -ne 'RUST-FACTS 1 2 1 1 1 1') {
            throw "Rust project smoke run $run failed (exit $($result.ExitCode)):`n$($result.Stdout)`n$($result.Stderr)"
        }
    }
    Write-Host '  Verified Rust test modules, unsafe blocks, and Cargo workspace and lockfile facts from TEMP.'
}

function Invoke-SmokeProcess([string[]]$Arguments, [string]$WorkingDirectory = $RepoRoot) {
    $start = [System.Diagnostics.ProcessStartInfo]::new($Executable)
    $start.WorkingDirectory = $WorkingDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw "Cannot start smoke executable: $Executable" }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        # A cold Go helper build has its own three-minute budget, before the analysis request.
        $timedOut = -not $process.WaitForExit(240000)
        if ($timedOut) {
            $process.Kill($true)
            if (-not $process.WaitForExit(5000)) { throw "Smoke process did not exit after termination." }
        }
        if (-not [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($stdout, $stderr), 5000)) {
            throw "Smoke process exited but its output pipes did not close."
        }
        if ($timedOut) {
            throw "Smoke command exceeded 240 seconds: $($Arguments -join ' ')`n$($stdout.Result)`n$($stderr.Result)"
        }
        return @{ ExitCode = $process.ExitCode; Stdout = $stdout.Result; Stderr = $stderr.Result }
    }
    finally { $process.Dispose() }
}

function Test-SemanticSmoke([string]$Language, [string]$Source, [string]$Extension, [string]$Member, [string]$ResultType, [string]$ReceiverType = 'Alpha') {
    $target = Join-Path $smokeDir ("semantic-" + $Language)
    New-Item -ItemType Directory -Path $target | Out-Null
    Set-Content -LiteralPath (Join-Path $target ("sample" + $Extension)) -Encoding utf8 -Value $Source
    if ($Language -eq 'rust') {
        Set-Content -LiteralPath (Join-Path $target 'Cargo.toml') -Encoding utf8 -Value @'
[package]
name = "cop-publish-smoke"
version = "0.1.0"
edition = "2024"
[lib]
path = "sample.rs"
'@
    }
    $programDir = Join-Path $smokeDir ("semantic-checks-" + $Language)
    New-Item -ItemType Directory -Path $programDir | Out-Null
    $program = Join-Path $programDir 'main.cop'
    $feed = (Join-Path $RepoRoot 'packages').Replace('\', '/').Replace("'", "\'")
    Set-Content -LiteralPath $program -Encoding utf8 -Value @"
feed '$feed'
import code
import $Language
let cb = $Language.parse()
let calls = cb.Calls.Where(item.MemberName == '$Member')
let resolved = calls.Where(
    item.ReceiverType != nic && item.ValueType != nic && item.ReferencedCallable != nic
    && item.ReceiverType.Name == '$ReceiverType' && item.ValueType.Name == '$ResultType'
    && item.ReferencedCallable.Name == '$Member'
    && item.ReferencedCallable.ReturnType.Name == '$ResultType'
    && item.ReferencedCallable.SourceFile != nic)
command MAIN = print('PUBLISH-SEMANTIC $Language {calls.Count} {resolved.Count}')
"@
    $verification = Invoke-SmokeProcess @('verify', $program)
    if ($verification.ExitCode -ne 0) {
        throw "$Language semantic smoke failed verification:`n$($verification.Stdout)`n$($verification.Stderr)"
    }
    foreach ($run in 1..2) {
        $result = Invoke-SmokeProcess @($program, '-t', $target, '--no-color')
        if ($result.ExitCode -ne 0 -or $result.Stdout.Trim() -ne "PUBLISH-SEMANTIC $Language 1 1") {
            throw "$Language semantic smoke run $run failed (exit $($result.ExitCode)):`n$($result.Stdout)`n$($result.Stderr)"
        }
        if ($result.Stderr) { Write-Host $result.Stderr.TrimEnd() -ForegroundColor Yellow }
    }
    Write-Host "  Verified $Language receiver, result, selected declaration, and cold/warm semantic facts."
}

try {
    $portableDir = Join-Path $smokeDir 'portable'
    New-Item -ItemType Directory -Path $portableDir | Out-Null
    $portableExe = Join-Path $portableDir ([System.IO.Path]::GetFileName($Executable))
    Copy-Item -LiteralPath $Executable -Destination $portableExe
    $Executable = $portableExe
    if ($RustBundlePath) {
        Copy-Item -LiteralPath $RustBundlePath -Destination (Join-Path $portableDir 'Cop.RustFrontend.Bundle.zip')
    }
    foreach ($fixture in $fixtures) {
        $language = $fixture.Language
        if ($Languages -notcontains $language) { continue }
        $target = Join-Path $smokeDir $language
        New-Item -ItemType Directory -Path $target | Out-Null
        $source = Join-Path $target ("sample" + $fixture.Extension)
        Set-Content -LiteralPath $source -Encoding utf8 -Value $fixture.Source
        $programDir = Join-Path $smokeDir ("checks-" + $language)
        New-Item -ItemType Directory -Path $programDir | Out-Null
        $program = Join-Path $programDir 'main.cop'
        $feed = (Join-Path $RepoRoot 'packages').Replace('\', '/').Replace("'", "\'")
        Set-Content -LiteralPath $program -Encoding utf8 -Value @"
feed '$feed'
import code
import $language
let cb = $language.parse()
let alpha = cb.Types.Where(item.Name == 'Alpha')
let runs = cb.Methods.Where(item.Name == 'Run')
let calls = cb.Calls.Where(item.MemberName == 'ping')
command MAIN = print('PUBLISH-SMOKE $language {alpha.Count} {runs.Count} {calls.Count}')
"@
        $verification = Invoke-SmokeProcess @('verify', $program)
        if ($verification.ExitCode -ne 0) {
            throw "$language smoke failed verification:`n$($verification.Stdout)`n$($verification.Stderr)"
        }
        foreach ($run in 1..2) {
            $result = Invoke-SmokeProcess @($program, '-t', $target, '--no-color')
            if ($result.ExitCode -ne 0 -or $result.Stdout.Trim() -ne "PUBLISH-SMOKE $language 1 1 1") {
                throw "$language cold/warm smoke run $run failed (exit $($result.ExitCode)):`n$($result.Stdout)`n$($result.Stderr)"
            }
            if ($result.Stderr) { Write-Host $result.Stderr.TrimEnd() -ForegroundColor Yellow }
        }
        Set-Content -LiteralPath $source -Encoding utf8 -Value $fixture.Malformed
        $result = Invoke-SmokeProcess @($program, '-t', $target, '--no-color')
        if ($result.ExitCode -eq 0 -or -not $result.Stderr.Contains("sample" + $fixture.Extension)) {
            throw "$language malformed-source smoke was silent/successful (exit $($result.ExitCode)):`n$($result.Stdout)`n$($result.Stderr)"
        }
        Write-Host "  Verified $language declarations, methods, calls, cold/warm results, and visible malformed input."
    }
    if ($Languages -contains 'csharp') {
        Test-SemanticSmoke 'csharp' 'class Alpha { public int Get(int value) => value; } class Caller { void Run() { var a = new Alpha(); a.Get(1); } }' '.cs' 'Get' 'Int32'
    }
    if ($Languages -contains 'cop') {
        Test-SemanticSmoke 'cop' "function get(value : string) : int => value.Length`nlet result = 'hello':get()" '.cop' 'get' 'int' 'string'
    }
    if ($Languages -contains 'rust') {
        Test-RustProjectSmoke
    }
    if ($RustBundlePath -and $Languages -contains 'rust') {
        Test-SemanticSmoke 'rust' 'pub struct Alpha; impl Alpha { pub fn get(&self, value: u32) -> u32 { value } } pub fn run() { let a = Alpha; a.get(1); }' '.rs' 'get' 'u32'
    }
}
finally {
    Remove-Item -LiteralPath $smokeDir -Recurse -Force
}
