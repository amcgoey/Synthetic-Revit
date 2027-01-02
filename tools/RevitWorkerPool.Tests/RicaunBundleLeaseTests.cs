using System;
using System.IO;
using NUnit.Framework;
using RevitWorkerPool.Containment;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class RicaunBundleLeaseTests
{
    private string _tempAppData = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempAppData = Path.Combine(
            Path.GetTempPath(),
            "RevitWorkerPool_BundleLeaseTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempAppData);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempAppData))
        {
            Directory.Delete(_tempAppData, recursive: true);
        }
    }

    [Test]
    public void OverlappingLeases_PinBundleUntilFinalLeaseDisposes()
    {
        string? adapterDll = RicaunBundleLease.FindRicaunTestAdapterDll();
        Assert.That(adapterDll, Is.Not.Null.And.Exist, "ricaun.RevitTest.TestAdapter.dll must exist in local NuGet cache.");

        string mutexName = $@"Local\Synthetic_RicaunBundleLease_Test_{Guid.NewGuid():N}";

        RicaunBundleLease lease1 = RicaunBundleLease.Acquire(
            appDataDirectory: _tempAppData,
            testAdapterDllPath: adapterDll,
            mutexName: mutexName);

        Assert.That(File.Exists(lease1.PackageContentsPath), Is.True);
        Assert.That(Directory.Exists(lease1.BundleDirectory), Is.True);

        RicaunBundleLease lease2 = RicaunBundleLease.Acquire(
            appDataDirectory: _tempAppData,
            testAdapterDllPath: adapterDll,
            mutexName: mutexName);

        Assert.That(lease2.PackageContentsPath, Is.EqualTo(lease1.PackageContentsPath));

        // Disposing the first lease must keep PackageContents.xml pinned for the second lease.
        lease1.Dispose();
        Assert.That(File.Exists(lease2.PackageContentsPath), Is.True);
        Assert.That(Directory.Exists(lease2.BundleDirectory), Is.True);

        // Disposing the final lease removes PackageContents.xml and the bundle directory cleanly.
        lease2.Dispose();
        Assert.That(File.Exists(lease2.PackageContentsPath), Is.False);
        Assert.That(Directory.Exists(lease2.BundleDirectory), Is.False);
    }

    [Test]
    public void Dispose_WhenMutexTimesOut_StillClosesFileHandleWithoutThrowing()
    {
        string? adapterDll = RicaunBundleLease.FindRicaunTestAdapterDll();
        Assert.That(adapterDll, Is.Not.Null.And.Exist, "ricaun.RevitTest.TestAdapter.dll must exist in local NuGet cache.");

        string mutexName = $@"Local\Synthetic_RicaunBundleLease_TimeoutTest_{Guid.NewGuid():N}";
        RicaunBundleLease lease = RicaunBundleLease.Acquire(
            appDataDirectory: _tempAppData,
            testAdapterDllPath: adapterDll,
            mutexName: mutexName,
            mutexTimeoutMs: 50);

        Assert.That(File.Exists(lease.PackageContentsPath), Is.True);

        using var mutexHeld = new System.Threading.ManualResetEventSlim(false);
        using var releaseMutex = new System.Threading.ManualResetEventSlim(false);
        var holderTask = System.Threading.Tasks.Task.Run(() =>
        {
            using var mutex = new System.Threading.Mutex(initiallyOwned: false, mutexName);
            bool acquired = false;
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
                Assert.That(acquired, Is.True);
                mutexHeld.Set();
                releaseMutex.Wait(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        });

        try
        {
            Assert.That(mutexHeld.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.DoesNotThrow(() => lease.Dispose());
        }
        finally
        {
            releaseMutex.Set();
            holderTask.GetAwaiter().GetResult();
        }

        // File handle was closed by Dispose() despite mutex timeout, so PackageContents.xml is unlocked.
        Assert.DoesNotThrow(() => File.Delete(lease.PackageContentsPath));
        Assert.That(File.Exists(lease.PackageContentsPath), Is.False);
    }

    [Test]
    public void FindRicaunTestAdapterDll_PrioritizesNet10AboveNet8Net6AndNet45()
    {
        string nugetRoot = Path.Combine(_tempAppData, "nuget");
        string libRoot = Path.Combine(nugetRoot, "ricaun.revittest.testadapter", "1.12.0", "lib");
        string[] tfms = { "net45", "net6.0", "net8.0", "net10.0" };
        var dllByTfm = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string tfm in tfms)
        {
            string tfmDir = Path.Combine(libRoot, tfm);
            Directory.CreateDirectory(tfmDir);
            string dllPath = Path.Combine(tfmDir, "ricaun.RevitTest.TestAdapter.dll");
            File.WriteAllBytes(dllPath, Array.Empty<byte>());
            dllByTfm[tfm] = dllPath;
        }

        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot),
            Is.EqualTo(dllByTfm["net10.0"]));

        File.Delete(dllByTfm["net10.0"]);
        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot),
            Is.EqualTo(dllByTfm["net8.0"]));

        File.Delete(dllByTfm["net8.0"]);
        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot),
            Is.EqualTo(dllByTfm["net6.0"]));

        File.Delete(dllByTfm["net6.0"]);
        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot),
            Is.EqualTo(dllByTfm["net45"]));
    }

    [Test]
    public void FindRicaunTestAdapterDll_WithExpectedVersion_SelectsPinnedVersionAndNeverFallsBack()
    {
        string nugetRoot = Path.Combine(_tempAppData, "nuget");
        string pkgRoot = Path.Combine(nugetRoot, "ricaun.revittest.testadapter");
        string v111Dir = Path.Combine(pkgRoot, "1.11.1", "lib", "net8.0");
        string v113Dir = Path.Combine(pkgRoot, "1.13.0", "lib", "net8.0");
        Directory.CreateDirectory(v111Dir);
        Directory.CreateDirectory(v113Dir);

        string v111Dll = Path.Combine(v111Dir, "ricaun.RevitTest.TestAdapter.dll");
        string v113Dll = Path.Combine(v113Dir, "ricaun.RevitTest.TestAdapter.dll");
        File.WriteAllBytes(v111Dll, Array.Empty<byte>());
        File.WriteAllBytes(v113Dll, Array.Empty<byte>());

        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot, expectedVersion: "1.11.1"),
            Is.EqualTo(v111Dll));

        Assert.That(
            RicaunBundleLease.FindRicaunTestAdapterDll(nugetPackagesDirectory: nugetRoot, expectedVersion: "1.99.0"),
            Is.Null);
    }

    [Test]
    public void TryResolvePinnedTestAdapterVersion_ResolvesFromRepoLayoutAndParentDirectories()
    {
        string repoRoot = Path.Combine(_tempAppData, "repo");
        string projDir = Path.Combine(repoRoot, "tests", "Projects", "Synthetic.RevitTests.2027");
        string nestedDir = Path.Combine(repoRoot, "tests", "Projects", "Synthetic.RevitTests.2027", "bin", "Debug");
        Directory.CreateDirectory(projDir);
        Directory.CreateDirectory(nestedDir);

        string csprojPath = Path.Combine(projDir, "Synthetic.RevitTests.2027.csproj");
        File.WriteAllText(
            csprojPath,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="ricaun.RevitTest.TestAdapter" Version="1.11.1" />
              </ItemGroup>
            </Project>
            """);

        Assert.That(
            RicaunBundleLease.TryResolvePinnedTestAdapterVersion(repoRoot, revitVersion: 2027),
            Is.EqualTo("1.11.1"));
        Assert.That(
            RicaunBundleLease.TryResolvePinnedTestAdapterVersion(repoRoot, revitVersion: null),
            Is.EqualTo("1.11.1"));
        Assert.That(
            RicaunBundleLease.TryResolvePinnedTestAdapterVersion(nestedDir, revitVersion: 2027),
            Is.EqualTo("1.11.1"));
    }

    [Test]
    public void Acquire_WhenInstalledBundleVersionIsStale_ReseedsPinnedVersion()
    {
        string? adapterDll111 = RicaunBundleLease.FindRicaunTestAdapterDll(expectedVersion: "1.11.1");
        Assert.That(adapterDll111, Is.Not.Null.And.Exist, "ricaun.RevitTest.TestAdapter.dll 1.11.1 must exist in local NuGet cache.");

        string bundleDir = Path.Combine(_tempAppData, "Autodesk", "ApplicationPlugins", RicaunBundleLease.BundleFolderName);
        Directory.CreateDirectory(bundleDir);
        string packageContentsPath = Path.Combine(bundleDir, "PackageContents.xml");
        File.WriteAllText(
            packageContentsPath,
            """<?xml version="1.0" encoding="utf-8"?><ApplicationPackage AppVersion="1.13.0" />""");

        string mutexName = $@"Local\Synthetic_RicaunBundleLease_ReseedTest_{Guid.NewGuid():N}";
        using RicaunBundleLease lease = RicaunBundleLease.Acquire(
            appDataDirectory: _tempAppData,
            testAdapterDllPath: adapterDll111,
            mutexName: mutexName,
            expectedVersion: "1.11.1");

        Assert.That(RicaunBundleLease.TryReadBundleAppVersion(lease.PackageContentsPath), Is.EqualTo("1.11.1"));
    }

    [Test]
    public void Acquire_WhenStaleBundleIsPinnedByActiveLease_ThrowsInvalidOperationException()
    {
        string bundleDir = Path.Combine(_tempAppData, "Autodesk", "ApplicationPlugins", RicaunBundleLease.BundleFolderName);
        Directory.CreateDirectory(bundleDir);
        string packageContentsPath = Path.Combine(bundleDir, "PackageContents.xml");
        File.WriteAllText(
            packageContentsPath,
            """<?xml version="1.0" encoding="utf-8"?><ApplicationPackage AppVersion="1.13.0" />""");

        using var activeLease = new FileStream(
            packageContentsPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);

        string mutexName = $@"Local\Synthetic_RicaunBundleLease_SkewLockTest_{Guid.NewGuid():N}";
        InvalidOperationException? ex = Assert.Throws<InvalidOperationException>(() =>
            RicaunBundleLease.Acquire(
                appDataDirectory: _tempAppData,
                mutexName: mutexName,
                expectedVersion: "1.11.1"));

        Assert.That(ex!.Message, Does.Contain("1.13.0"));
        Assert.That(ex.Message, Does.Contain("1.11.1"));
        Assert.That(ex.Message, Does.Contain("drain --force"));
    }
}
