using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace RevitWorkerPool.Containment;

/// <summary>
/// Coordinates concurrent worker access to
/// <c>%APPDATA%\Autodesk\ApplicationPlugins\ricaun.RevitTest.Application.bundle</c>
/// via the shared Win32 mutex <c>Local\Synthetic_RicaunBundleLease</c> and a
/// shared-read file handle (without <see cref="FileShare.Delete"/>) on <c>PackageContents.xml</c>.
/// </summary>
public sealed class RicaunBundleLease : IDisposable
{
    public const string DefaultMutexName = @"Local\Synthetic_RicaunBundleLease";
    public const string BundleFolderName = "ricaun.RevitTest.Application.bundle";
    private const int DefaultMutexTimeoutMs = 30000;

    private readonly string _mutexName;
    private readonly int _mutexTimeoutMs;
    private FileStream? _leaseStream;
    private bool _disposed;

    private RicaunBundleLease(
        string bundleDirectory,
        string packageContentsPath,
        string mutexName,
        int mutexTimeoutMs,
        FileStream leaseStream)
    {
        BundleDirectory = bundleDirectory;
        PackageContentsPath = packageContentsPath;
        _mutexName = mutexName;
        _mutexTimeoutMs = mutexTimeoutMs;
        _leaseStream = leaseStream;
    }

    public string BundleDirectory { get; }

    public string PackageContentsPath { get; }

    /// <summary>
    /// Seeds <c>ricaun.RevitTest.Application.bundle</c> if absent (or reseeds on version skew when
    /// <paramref name="expectedVersion"/> is supplied) and acquires a shared-read (no delete) lease
    /// handle on <c>PackageContents.xml</c>.
    /// </summary>
    public static RicaunBundleLease Acquire(
        string? appDataDirectory = null,
        IEnumerable<string>? testAdapterSearchDirectories = null,
        string? testAdapterDllPath = null,
        string mutexName = DefaultMutexName,
        string? nugetPackagesDirectory = null,
        int mutexTimeoutMs = DefaultMutexTimeoutMs,
        string? expectedVersion = null)
    {
        string resolvedAppData = !string.IsNullOrWhiteSpace(appDataDirectory)
            ? appDataDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        string bundleDir = Path.Combine(
            resolvedAppData,
            "Autodesk",
            "ApplicationPlugins",
            BundleFolderName);
        string packageContentsPath = Path.Combine(bundleDir, "PackageContents.xml");
        string? normalizedExpected = string.IsNullOrWhiteSpace(expectedVersion)
            ? null
            : expectedVersion.Trim();

        using var mutex = new Mutex(initiallyOwned: false, mutexName);
        AcquireMutex(mutex, mutexName, mutexTimeoutMs);
        try
        {
            bool needsSeed = !File.Exists(packageContentsPath);
            if (!needsSeed && normalizedExpected is not null)
            {
                string? installedVersion = TryReadBundleAppVersion(packageContentsPath);
                if (!string.Equals(installedVersion, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    // Delete PackageContents.xml first so any active shared-read lease (without
                    // FileShare.Delete) fails fast before we touch sibling bundle contents.
                    try
                    {
                        File.Delete(packageContentsPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        string installedDisplay = string.IsNullOrWhiteSpace(installedVersion)
                            ? "<unknown>"
                            : installedVersion;
                        throw new InvalidOperationException(
                            $"Installed {BundleFolderName} AppVersion '{installedDisplay}' does not match "
                            + $"expected '{normalizedExpected}', and '{packageContentsPath}' is locked by an "
                            + "active Worker Pool lease. Run 'RevitWorkerPool.exe drain --force' before retrying.",
                            ex);
                    }

                    if (Directory.Exists(bundleDir))
                    {
                        try
                        {
                            Directory.Delete(bundleDir, recursive: true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // Best-effort directory cleanup before reseeding.
                        }
                    }

                    needsSeed = true;
                }
            }

            if (needsSeed)
            {
                string? adapterDll = !string.IsNullOrWhiteSpace(testAdapterDllPath)
                    ? testAdapterDllPath
                    : FindRicaunTestAdapterDll(
                        testAdapterSearchDirectories,
                        nugetPackagesDirectory,
                        normalizedExpected);

                if (string.IsNullOrWhiteSpace(adapterDll))
                {
                    string versionDetail = normalizedExpected is not null
                        ? $" matching version '{normalizedExpected}'"
                        : string.Empty;
                    throw new FileNotFoundException(
                        $"Could not locate ricaun.RevitTest.TestAdapter.dll{versionDetail} in search directories or NuGet cache.");
                }

                SeedBundleFromTestAdapter(adapterDll, bundleDir);

                if (normalizedExpected is not null)
                {
                    string? seededVersion = TryReadBundleAppVersion(packageContentsPath);
                    if (!string.Equals(seededVersion, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                    {
                        string seededDisplay = string.IsNullOrWhiteSpace(seededVersion)
                            ? "<unknown>"
                            : seededVersion;
                        throw new InvalidDataException(
                            $"Seeded {BundleFolderName} AppVersion '{seededDisplay}' from '{adapterDll}' "
                            + $"does not match expected '{normalizedExpected}'.");
                    }
                }
            }

            // CRITICAL: FileShare.ReadWrite allows concurrent readers/writers while excluding
            // FileShare.Delete so no sibling can delete PackageContents.xml mid-boot.
            var stream = new FileStream(
                packageContentsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);

            return new RicaunBundleLease(bundleDir, packageContentsPath, mutexName, mutexTimeoutMs, stream);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// Resolves the <c>ricaun.RevitTest.TestAdapter</c> package version pinned by
    /// <c>tests/Projects/Synthetic.RevitTests.*.csproj</c>, walking up from <paramref name="projectRoot"/>
    /// if needed. Returns <c>null</c> when not found or unreadable.
    /// </summary>
    public static string? TryResolvePinnedTestAdapterVersion(string? projectRoot, int? revitVersion = null)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        string startPath;
        try
        {
            startPath = Path.GetFullPath(projectRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        DirectoryInfo? current = File.Exists(startPath)
            ? new FileInfo(startPath).Directory
            : new DirectoryInfo(startPath);

        string? testsProjectsDir = null;
        while (current is not null)
        {
            string candidate = Path.Combine(current.FullName, "tests", "Projects");
            if (Directory.Exists(candidate))
            {
                testsProjectsDir = candidate;
                break;
            }

            current = current.Parent;
        }

        if (testsProjectsDir is null)
        {
            return null;
        }

        string searchPattern = revitVersion.HasValue
            ? $"Synthetic.RevitTests.{revitVersion.Value}.csproj"
            : "Synthetic.RevitTests.*.csproj";

        IEnumerable<string> csprojFiles;
        try
        {
            csprojFiles = Directory
                .EnumerateFiles(testsProjectsDir, searchPattern, SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (string csprojPath in csprojFiles)
        {
            string? version = TryReadPackageReferenceVersion(csprojPath, "ricaun.RevitTest.TestAdapter");
            if (!string.IsNullOrWhiteSpace(version))
            {
                return version;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the <c>AppVersion</c> attribute from a bundle <c>PackageContents.xml</c> file.
    /// Returns <c>null</c> when missing or malformed.
    /// </summary>
    public static string? TryReadBundleAppVersion(string packageContentsPath)
    {
        if (string.IsNullOrWhiteSpace(packageContentsPath) || !File.Exists(packageContentsPath))
        {
            return null;
        }

        try
        {
            XDocument doc = XDocument.Load(packageContentsPath);
            return ReadAppVersionFromDocument(doc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Locates <c>ricaun.RevitTest.TestAdapter.dll</c> in explicit directories or the local NuGet cache.
    /// When <paramref name="expectedVersion"/> is supplied, only matching versions are returned.
    /// </summary>
    public static string? FindRicaunTestAdapterDll(
        IEnumerable<string>? searchDirectories = null,
        string? nugetPackagesDirectory = null,
        string? expectedVersion = null)
    {
        string? normalizedExpected = string.IsNullOrWhiteSpace(expectedVersion)
            ? null
            : expectedVersion.Trim();

        if (searchDirectories is not null)
        {
            foreach (string dir in searchDirectories)
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                string candidate = Path.Combine(dir, "ricaun.RevitTest.TestAdapter.dll");
                if (!File.Exists(candidate))
                {
                    continue;
                }

                if (normalizedExpected is null || AdapterMatchesExpectedVersion(candidate, normalizedExpected))
                {
                    return candidate;
                }
            }
        }

        string resolvedNugetRoot = !string.IsNullOrWhiteSpace(nugetPackagesDirectory)
            ? nugetPackagesDirectory
            : Environment.GetEnvironmentVariable("NUGET_PACKAGES")
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

        string pkgDir = Path.Combine(resolvedNugetRoot, "ricaun.revittest.testadapter");
        if (!Directory.Exists(pkgDir))
        {
            return null;
        }

        string searchRoot = pkgDir;
        if (normalizedExpected is not null)
        {
            string? matchingVersionDir = Directory
                .EnumerateDirectories(pkgDir)
                .FirstOrDefault(dir => string.Equals(
                    Path.GetFileName(dir),
                    normalizedExpected,
                    StringComparison.OrdinalIgnoreCase));

            if (matchingVersionDir is null)
            {
                return null;
            }

            searchRoot = matchingVersionDir;
        }

        var tfmPriority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["net10.0"] = 4,
            ["net8.0"] = 3,
            ["net6.0"] = 2,
            ["net45"] = 1
        };

        var candidates = new List<(int Priority, string Root, string Path)>();
        foreach (string dllPath in Directory.EnumerateFiles(searchRoot, "ricaun.RevitTest.TestAdapter.dll", SearchOption.AllDirectories))
        {
            string parentDir = Path.GetDirectoryName(dllPath) ?? string.Empty;
            string tfm = Path.GetFileName(parentDir);
            int priority = tfmPriority.TryGetValue(tfm, out int p) ? p : 0;
            candidates.Add((priority, parentDir, dllPath));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(c => c.Priority)
            .ThenByDescending(c => c.Root, StringComparer.OrdinalIgnoreCase)
            .First()
            .Path;
    }

    /// <summary>
    /// Extracts the nested <c>ricaun.RevitTest.Application.bundle</c> archive embedded in
    /// <c>ricaun.RevitTest.TestAdapter.dll</c> into <paramref name="bundleDirectory"/>.
    /// </summary>
    public static string SeedBundleFromTestAdapter(string testAdapterDllPath, string bundleDirectory)
    {
        if (string.IsNullOrWhiteSpace(testAdapterDllPath) || !File.Exists(testAdapterDllPath))
        {
            throw new FileNotFoundException(
                $"Could not locate ricaun.RevitTest.TestAdapter.dll: '{testAdapterDllPath}'.",
                testAdapterDllPath);
        }

        byte[] adapterBytes = File.ReadAllBytes(testAdapterDllPath);
        using ZipArchive outerZip = ExtractTrailingZip(adapterBytes)
            ?? throw new InvalidDataException($"Embedded ricaun.RevitTest.Console archive not found in '{testAdapterDllPath}'.");

        byte[]? consoleBytes = null;
        foreach (string entryName in new[] { "ricaun.RevitTest.Console.dll", "ricaun.RevitTest.Console.exe" })
        {
            ZipArchiveEntry? entry = outerZip.GetEntry(entryName);
            if (entry is null)
            {
                continue;
            }

            using Stream entryStream = entry.Open();
            using var ms = new MemoryStream();
            entryStream.CopyTo(ms);
            consoleBytes = ms.ToArray();
            break;
        }

        if (consoleBytes is null)
        {
            throw new InvalidDataException(
                $"Embedded ricaun.RevitTest.Console(.dll/.exe) not found in '{testAdapterDllPath}'.");
        }

        using ZipArchive bundleZip = ExtractTrailingZip(consoleBytes)
            ?? throw new InvalidDataException(
                $"Embedded bundle archive not found inside ricaun.RevitTest.Console from '{testAdapterDllPath}'.");

        string bundleRootAbs = Path.GetFullPath(bundleDirectory);
        string bundleRootWithSep = bundleRootAbs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(bundleRootAbs);

        string prefix = $"{BundleFolderName}/";
        int extracted = 0;

        foreach (ZipArchiveEntry member in bundleZip.Entries)
        {
            if (string.IsNullOrEmpty(member.Name))
            {
                continue;
            }

            string normalizedName = member.FullName.Replace('\\', '/');
            if (!normalizedName.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string relPath = normalizedName[prefix.Length..].TrimStart('/');
            if (string.IsNullOrEmpty(relPath))
            {
                continue;
            }

            string destPath = Path.GetFullPath(Path.Combine(bundleRootAbs, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(bundleRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            using Stream src = member.Open();
            using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
            extracted++;
        }

        string pkgXml = Path.Combine(bundleRootAbs, "PackageContents.xml");
        if (extracted == 0 || !File.Exists(pkgXml))
        {
            throw new InvalidDataException($"Failed to seed '{pkgXml}' from '{testAdapterDllPath}'.");
        }

        return pkgXml;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        bool mutexAcquired = false;
        Mutex? mutex = null;
        try
        {
            try
            {
                mutex = new Mutex(initiallyOwned: false, _mutexName);
                try
                {
                    mutexAcquired = mutex.WaitOne(_mutexTimeoutMs);
                }
                catch (AbandonedMutexException)
                {
                    // Previous holder exited unexpectedly; ownership is now granted to this thread.
                    mutexAcquired = true;
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
                {
                    mutexAcquired = false;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                mutexAcquired = false;
            }

            _leaseStream?.Dispose();
            _leaseStream = null;

            if (!mutexAcquired)
            {
                return;
            }

            if (File.Exists(PackageContentsPath))
            {
                try
                {
                    File.Delete(PackageContentsPath);
                }
                catch (UnauthorizedAccessException)
                {
                    // Another active worker still holds a shared-read lease without FILE_SHARE_DELETE.
                    return;
                }
                catch (IOException)
                {
                    // Sharing violation from another active lease holder.
                    return;
                }
            }

            if (Directory.Exists(BundleDirectory))
            {
                try
                {
                    Directory.Delete(BundleDirectory, recursive: true);
                }
                catch (IOException)
                {
                    // Best-effort directory cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                    // Best-effort directory cleanup.
                }
            }
        }
        finally
        {
            _leaseStream?.Dispose();
            _leaseStream = null;

            if (mutexAcquired && mutex is not null)
            {
                mutex.ReleaseMutex();
            }

            mutex?.Dispose();
        }
    }

    private static string? TryReadPackageReferenceVersion(string csprojPath, string packageId)
    {
        try
        {
            XDocument doc = XDocument.Load(csprojPath);
            foreach (XElement element in doc.Descendants())
            {
                if (!string.Equals(element.Name.LocalName, "PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? include = element.Attribute("Include")?.Value;
                if (!string.Equals(include, packageId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? attrVersion = element.Attribute("Version")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(attrVersion))
                {
                    return attrVersion;
                }

                string? childVersion = element.Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Version", StringComparison.OrdinalIgnoreCase))
                    ?.Value
                    ?.Trim();
                if (!string.IsNullOrWhiteSpace(childVersion))
                {
                    return childVersion;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }

        return null;
    }

    private static string? ReadAppVersionFromDocument(XDocument doc)
    {
        XElement? root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "ApplicationPackage", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? version = root.Attribute("AppVersion")?.Value?.Trim();
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }

    private static bool AdapterMatchesExpectedVersion(string dllPath, string expectedVersion)
    {
        string? embeddedVersion = TryReadEmbeddedBundleAppVersion(dllPath);
        if (!string.IsNullOrWhiteSpace(embeddedVersion))
        {
            return string.Equals(embeddedVersion, expectedVersion, StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(dllPath);
            return VersionMatchesPrefix(info.ProductVersion, expectedVersion)
                   || VersionMatchesPrefix(info.FileVersion, expectedVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return false;
        }
    }

    private static bool VersionMatchesPrefix(string? actualVersion, string expectedVersion)
    {
        string? actual = actualVersion?.Trim();
        if (string.IsNullOrWhiteSpace(actual)
            || !actual.StartsWith(expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (actual.Length == expectedVersion.Length)
        {
            return true;
        }

        return !char.IsDigit(actual[expectedVersion.Length]);
    }

    private static string? TryReadEmbeddedBundleAppVersion(string testAdapterDllPath)
    {
        try
        {
            byte[] adapterBytes = File.ReadAllBytes(testAdapterDllPath);
            using ZipArchive? outerZip = ExtractTrailingZip(adapterBytes);
            if (outerZip is null)
            {
                return null;
            }

            byte[]? consoleBytes = null;
            foreach (string entryName in new[] { "ricaun.RevitTest.Console.dll", "ricaun.RevitTest.Console.exe" })
            {
                ZipArchiveEntry? entry = outerZip.GetEntry(entryName);
                if (entry is null)
                {
                    continue;
                }

                using Stream entryStream = entry.Open();
                using var ms = new MemoryStream();
                entryStream.CopyTo(ms);
                consoleBytes = ms.ToArray();
                break;
            }

            if (consoleBytes is null)
            {
                return null;
            }

            using ZipArchive? bundleZip = ExtractTrailingZip(consoleBytes);
            if (bundleZip is null)
            {
                return null;
            }

            string targetEntry = $"{BundleFolderName}/PackageContents.xml";
            ZipArchiveEntry? packageContentsEntry = bundleZip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), targetEntry, StringComparison.OrdinalIgnoreCase));
            if (packageContentsEntry is null)
            {
                return null;
            }

            using Stream xmlStream = packageContentsEntry.Open();
            XDocument doc = XDocument.Load(xmlStream);
            return ReadAppVersionFromDocument(doc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            return null;
        }
    }

    private static void AcquireMutex(Mutex mutex, string mutexName, int timeoutMs)
    {
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            // Previous holder exited unexpectedly; ownership is now granted to this thread.
            acquired = true;
        }

        if (!acquired)
        {
            throw new TimeoutException($"Timed out waiting for bundle lease mutex '{mutexName}'.");
        }
    }

    private static ZipArchive? ExtractTrailingZip(byte[] data)
    {
        if (data.Length < 22)
        {
            return null;
        }

        int searchEnd = data.Length - 22;
        for (int i = searchEnd; i >= 0; i--)
        {
            if (data[i] != (byte)'P' || data[i + 1] != (byte)'K' || data[i + 2] != 0x05 || data[i + 3] != 0x06)
            {
                continue;
            }

            uint cdirSize = BitConverter.ToUInt32(data, i + 12);
            uint cdirRelOffset = BitConverter.ToUInt32(data, i + 16);
            ushort commentLen = BitConverter.ToUInt16(data, i + 20);

            long end = i + 22L + commentLen;
            long start = (i - (long)cdirSize) - cdirRelOffset;

            if (start < 0 || start >= i || end > data.Length)
            {
                continue;
            }

            int startIdx = (int)start;
            if (data[startIdx] != (byte)'P' ||
                data[startIdx + 1] != (byte)'K' ||
                data[startIdx + 2] != 0x03 ||
                data[startIdx + 3] != 0x04)
            {
                continue;
            }

            try
            {
                int length = (int)(end - start);
                var ms = new MemoryStream(data, startIdx, length, writable: false);
                return new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
            }
            catch (InvalidDataException)
            {
                // Keep scanning backwards in case of a false signature match.
            }
        }

        return null;
    }
}
