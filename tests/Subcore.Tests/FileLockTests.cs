using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core;

namespace Subcore.Tests;

public class FileLockTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-filelock-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [TestCase(unchecked((int)0x80070020), true)] // ERROR_SHARING_VIOLATION
    [TestCase(unchecked((int)0x80070021), true)] // ERROR_LOCK_VIOLATION
    [TestCase(0x20, true)]
    [TestCase(0x21, true)]
    [TestCase(unchecked((int)0x80070005), false)] // ERROR_ACCESS_DENIED
    [TestCase(unchecked((int)0x80070070), false)] // ERROR_DISK_FULL
    [TestCase(unchecked((int)0x80070003), false)] // ERROR_PATH_NOT_FOUND
    [TestCase(unchecked((int)0x80070013), false)] // ERROR_WRITE_PROTECT
    [TestCase(unchecked((int)0x8007007B), false)] // ERROR_INVALID_NAME
    [TestCase(unchecked((int)0x80131620), false)] // COR_E_IO default
    public void IsWindowsSharingOrLockViolation_matches_only_0x20_and_0x21(int hresult, bool expected)
    {
        var ex = new IOException("simulated", hresult);
        Assert.That(FileLock.IsWindowsSharingOrLockViolation(ex), Is.EqualTo(expected));
    }

    [Test]
    public void AcquireWithRetry_rethrows_non_sharing_IOException_immediately()
    {
        var attempts = 0;
        var expected = new IOException("Disk full", unchecked((int)0x80070070));

        var ex = Assert.Throws<IOException>(() =>
            FileLock.AcquireWithRetry(
                Path.Combine(_tempDir, "diskfull.lock"),
                () =>
                {
                    attempts++;
                    throw expected;
                },
                FileLock.IsWindowsSharingOrLockViolation,
                timeout: TimeSpan.FromSeconds(5)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Is.SameAs(expected));
            Assert.That(attempts, Is.EqualTo(1));
        }
    }

    [Test]
    public void AcquireWithRetry_with_directory_at_lock_path_fails_immediately_without_retrying()
    {
        var dirAsLockPath = Path.Combine(_tempDir, "existing-dir");
        Directory.CreateDirectory(dirAsLockPath);
        var attempts = 0;
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws(
            Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
            () => FileLock.AcquireWithRetry(
                dirAsLockPath,
                () =>
                {
                    attempts++;
                    return File.OpenHandle(dirAsLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                },
                FileLock.IsWindowsSharingOrLockViolation,
                timeout: TimeSpan.FromSeconds(5)));

        sw.Stop();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Is.Not.Null);
            Assert.That(attempts, Is.EqualTo(1));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }
    }

    [Test]
    public void AcquireWithRetry_retries_sharing_violations_and_throws_SubcoreException_on_timeout()
    {
        var lockPath = Path.Combine(_tempDir, "contended.lock");
        var attempts = 0;
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws<SubcoreException>(() =>
            FileLock.AcquireWithRetry(
                lockPath,
                () =>
                {
                    attempts++;
                    throw new IOException("Sharing violation", unchecked((int)0x80070020));
                },
                FileLock.IsWindowsSharingOrLockViolation,
                timeout: TimeSpan.FromMilliseconds(80)));

        sw.Stop();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Is.Not.Null);
            Assert.That(ex!.Message, Does.Contain(lockPath));
            Assert.That(attempts, Is.GreaterThanOrEqualTo(2));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        }
    }

    [Test]
    public void AcquireWithRetry_succeeds_after_transient_lock_violation_clears()
    {
        var lockPath = Path.Combine(_tempDir, "transient.lock");
        var attempts = 0;

        using var handle = FileLock.AcquireWithRetry(
            lockPath,
            () =>
            {
                attempts++;
                if (attempts < 3)
                    throw new IOException("Lock violation", unchecked((int)0x80070021));
                return File.OpenHandle(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            },
            FileLock.IsWindowsSharingOrLockViolation,
            timeout: TimeSpan.FromSeconds(2));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(handle.IsInvalid, Is.False);
            Assert.That(attempts, Is.EqualTo(3));
        }
    }

    [Test]
    public void AcquireWithRetry_honors_cancellation_token()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var lockPath = Path.Combine(_tempDir, "cancelled.lock");

        Assert.Throws<OperationCanceledException>(() =>
            FileLock.AcquireWithRetry(
                lockPath,
                () => throw new IOException("Sharing violation", unchecked((int)0x80070020)),
                FileLock.IsWindowsSharingOrLockViolation,
                timeout: TimeSpan.FromSeconds(10),
                cancellationToken: cts.Token));
    }

    [Test]
    public void WaitForFile_fails_immediately_when_lock_path_is_a_directory()
    {
        var dirPath = Path.Combine(_tempDir, "dir-collision");
        Directory.CreateDirectory(dirPath);

        var sw = Stopwatch.StartNew();
        var ex = Assert.Throws(
            Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
            () => FileLock.WaitForFile(dirPath, timeout: TimeSpan.FromSeconds(5)));
        sw.Stop();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex, Is.Not.Null);
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }
    }

    [Test]
    public void WaitForFile_and_WaitForFolder_time_out_and_honor_cancellation_when_held()
    {
        var fileLockPath = Path.Combine(_tempDir, "held.lock");
        using (var heldFile = FileLock.WaitForFile(fileLockPath, timeout: TimeSpan.FromSeconds(2)))
        {
            var fileTimeoutEx = Assert.Throws<SubcoreException>(() =>
                FileLock.WaitForFile(fileLockPath, timeout: TimeSpan.FromMilliseconds(80)));
            Assert.That(fileTimeoutEx!.Message, Does.Contain(fileLockPath));

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            Assert.Throws<OperationCanceledException>(() =>
                FileLock.WaitForFile(fileLockPath, timeout: TimeSpan.FromSeconds(10), cancellationToken: cts.Token));
        }

        var folderLockPath = Path.Combine(_tempDir, "held-folder");
        Directory.CreateDirectory(folderLockPath);
        using (var heldFolder = FileLock.WaitForFolder(folderLockPath, timeout: TimeSpan.FromSeconds(2)))
        {
            var folderTimeoutEx = Assert.Throws<SubcoreException>(() =>
                FileLock.WaitForFolder(folderLockPath, timeout: TimeSpan.FromMilliseconds(80)));
            Assert.That(folderTimeoutEx!.Message, Does.Contain(folderLockPath));
        }
    }
}
