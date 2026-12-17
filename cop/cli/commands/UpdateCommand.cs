// Downloads Cop release assets and updates the installed executable.

using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Cop.Cli.Commands;

static class UpdateCommand
{
    const string RepoOwner = "KrzysztofCwalina";
    const string RepoName = "cop";
    const string GitHubApiBase = "https://api.github.com";

    /// <summary>Installs a local executable or asynchronously downloads the latest release.</summary>
    public static async Task<int> ExecuteAsync(UpdateOptions options)
    {
        if (options.IsLocal)
        {
            if (options.IsRustRequested)
            {
                Console.Error.WriteLine("Error: --rust downloads the Rust frontend from the latest release and cannot be combined with --local.");
                return 1;
            }

            return InstallLocal();
        }

        return await UpdateLatestAsync(options.IsForced, options.IsRustRequested);
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "An empty Assembly.Location identifies the required single-file executable.")]
    private static int InstallLocal()
    {
        try
        {
            string source = Environment.ProcessPath ?? throw new IOException("Cannot locate the running Cop executable.");
            if (!Path.GetFileNameWithoutExtension(source).Equals("cop", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(Assembly.GetExecutingAssembly().Location))
            {
                throw new IOException("Local installation requires the published Cop executable, not a dotnet host.");
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string target = CopInstallation.InstallExecutable(source, home);
            CopInstallation.ConfigurePath(home);
            Console.WriteLine($"Installed at: {target}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"Error installing Cop: {ex.Message}");
            return 1;
        }
    }

    static async Task<int> UpdateLatestAsync(bool force, bool rust)
    {
        string? rid = GetCurrentRid();
        if (rid == null)
        {
            Console.Error.WriteLine("Error: Could not determine platform. Supported: win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64");
            return 1;
        }

        string expectedAsset = $"cop-{rid}.zip";
        Console.WriteLine($"Platform: {rid}");
        Console.WriteLine("Checking for updates...");

        using HttpClient http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("cop-updater/1.0");

        // Get latest release
        string releaseUrl = $"{GitHubApiBase}/repos/{RepoOwner}/{RepoName}/releases/latest";
        HttpResponseMessage releaseResponse;
        try
        {
            releaseResponse = await http.GetAsync(releaseUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Error: Could not reach GitHub: {ex.Message}");
            return 1;
        }

        using HttpResponseMessage responseLifetime = releaseResponse;
        if (!releaseResponse.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"Error: GitHub API returned {(int)releaseResponse.StatusCode}. Check your network connection.");
            return 1;
        }

        JsonElement releaseJson = await releaseResponse.Content.ReadFromJsonAsync<JsonElement>();
        string? tagName = releaseJson.GetProperty("tag_name").GetString();
        JsonElement assets = releaseJson.GetProperty("assets");

        // Already on the latest (or a newer local build)? Don't re-download — just say so.
        // `--force` reinstalls anyway (e.g. to repair a corrupted install, or to verify a release).
        Version? currentVersion = Assembly.GetExecutingAssembly().GetName().Version;
        if (!force && IsUpToDate(currentVersion, tagName))
        {
            Console.WriteLine($"cop is already up to date ({currentVersion}).");
            int installed = InstallLocal();
            if (installed != 0)
            {
                return installed;
            }

            if (rust)
            {
                string currentHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return await InstallRustFrontendAsync(http, assets, rid, tagName, CopInstallation.DirectoryPath(currentHome), required: true);
            }

            Console.WriteLine("Use 'cop update --force' to reinstall.");
            return 0;
        }

        // Find matching asset
        string? downloadUrl = null;
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            string? name = asset.GetProperty("name").GetString();
            if (string.Equals(name, expectedAsset, StringComparison.OrdinalIgnoreCase))
            {
                downloadUrl = asset.GetProperty("browser_download_url").GetString();
                break;
            }
        }

        if (downloadUrl == null)
        {
            Console.Error.WriteLine($"Error: Release {tagName} does not have an asset for {rid}.");
            Console.Error.WriteLine($"Available assets:");
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                Console.Error.WriteLine($"  {asset.GetProperty("name").GetString()}");
            }
            return 1;
        }

        Console.WriteLine($"Downloading {tagName} ({expectedAsset})...");

        // Download the zip
        byte[] zipBytes;
        try
        {
            zipBytes = await http.GetByteArrayAsync(downloadUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Error: Download failed: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Downloaded {zipBytes.Length / (1024 * 1024)}MB. Installing...");

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string installDir = CopInstallation.DirectoryPath(home);
        bool isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        string exeName = isWindows ? "cop.exe" : "cop";

        // Extract zip to temp directory
        string tempDir = Path.Combine(Path.GetTempPath(), $"cop-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            using (MemoryStream zipStream = new MemoryStream(zipBytes))
            using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                archive.ExtractToDirectory(tempDir);
            }

            // Find the main executable in the extracted files
            string newExePath = Path.Combine(tempDir, exeName);

            if (!File.Exists(newExePath))
            {
                Console.Error.WriteLine($"Error: Expected executable not found in archive.");
                return 1;
            }

            CopInstallation.InstallExecutable(newExePath, home);

            // Copy any additional files (e.g., native libs) but skip the main exe
            foreach (string file in Directory.GetFiles(tempDir))
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, exeName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string destPath = Path.Combine(installDir, fileName);
                if (File.Exists(destPath))
                {
                    File.Delete(destPath);
                }

                File.Copy(file, destPath);
            }

            CopInstallation.ConfigurePath(home);
            Console.WriteLine($"Updated to {tagName}");
            Console.WriteLine($"Installed at: {installDir}");

            Console.WriteLine("Packages are restored from the matching release into a version-specific cache.");

            // An installed Rust frontend must match the provider protocol of the new release, so refresh it.
            bool hasRustFrontend = File.Exists(Path.Combine(installDir, RustBundleFileName));
            if (rust || hasRustFrontend)
            {
                return await InstallRustFrontendAsync(http, assets, rid, tagName, installDir, required: rust);
            }

            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: Cannot write to '{installDir}' (permission denied).");
            Console.Error.WriteLine("Check the permissions on your Cop user directory.");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            System.Security.SecurityException)
        {
            Console.Error.WriteLine($"Error during installation: {ex.Message}");
            return 1;
        }
        finally
        {
            // Clean up temp directory
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(
                    $"Warning: Could not remove update directory '{tempDir}': {ex.Message}");
            }
        }
    }

    internal const string RustBundleFileName = "Cop.RustFrontend.Bundle.zip";

    /// <summary>Gets the release asset name of the optional Rust frontend for a runtime identifier.</summary>
    internal static string RustAssetName(string rid) => $"cop-rust-{rid}.zip";

    /// <summary>
    /// Downloads cop-rust-&lt;rid&gt;.zip from the release and places its frontend bundle beside cop.
    /// A missing asset is an error only when the user explicitly asked for the Rust frontend.
    /// </summary>
    static async Task<int> InstallRustFrontendAsync(HttpClient http, JsonElement assets, string rid, string? tagName,
        string installDir, bool required)
    {
        string assetName = RustAssetName(rid);
        string? url = null;
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.OrdinalIgnoreCase))
            {
                url = asset.GetProperty("browser_download_url").GetString();
                break;
            }
        }

        if (url is null)
        {
            string message = $"Release {tagName} has no Rust frontend for {rid} ({assetName}); Rust analysis stays syntax-only.";
            if (required)
            {
                Console.Error.WriteLine($"Error: {message}");
                return 1;
            }

            Console.Error.WriteLine($"Warning: {message}");
            return 0;
        }

        Console.WriteLine($"Downloading Rust frontend ({assetName})...");
        try
        {
            byte[] bytes = await http.GetByteArrayAsync(url);
            string target = InstallRustBundle(bytes, installDir);
            Console.WriteLine($"Rust frontend installed: {target}");
            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
            or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error installing Rust frontend: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Extracts the frontend bundle from a cop-rust-&lt;rid&gt;.zip archive into the install directory.</summary>
    internal static string InstallRustBundle(byte[] releaseArchive, string installDir)
    {
        using MemoryStream stream = new MemoryStream(releaseArchive);
        using ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read);
        ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, RustBundleFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Archive does not contain {RustBundleFileName}.");

        Directory.CreateDirectory(installDir);
        string target = Path.Combine(installDir, RustBundleFileName);
        string temp = target + ".tmp";
        entry.ExtractToFile(temp, overwrite: true);
        File.Move(temp, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// True when the running build is already at or above the latest released version, so there is
    /// nothing to install. Conservative: if either version can't be determined it returns false, so
    /// the normal download/install path runs (better to reinstall than to wrongly skip an update).
    /// </summary>
    internal static bool IsUpToDate(Version? current, string? latestTag)
        => current is not null
           && VersionNotifier.ParseVersion(latestTag) is { } latest
           && current >= latest;

    static string? GetCurrentRid()
    {
        string os;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            os = "win";
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            os = "linux";
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            os = "osx";
        }
        else
        {
            return null;
        }

        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null!
        };

        if (arch == null)
        {
            return null;
        }

        return $"{os}-{arch}";
    }
}
