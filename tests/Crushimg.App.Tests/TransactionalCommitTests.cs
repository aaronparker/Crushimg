using System.Security.Cryptography;
using ImageOptimizer.Core;

namespace ImageOptimizer.App.Tests;

[TestClass]
public sealed class TransactionalCommitTests
{
    private string directory = null!;

    [TestInitialize]
    public void Initialize() => directory = Directory.CreateTempSubdirectory("imageoptimizer-commit-tests-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            File.Delete(file);
        }
        Directory.Delete(directory);
    }

    [TestMethod]
    public void CommitPublishesSmallerFileAtomically()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        File.WriteAllBytes(candidate, [1, 2]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        TransactionalFileCommit.Commit(original, digest, candidate, CancellationToken.None);
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    public void GuardedCandidateStaysProtectedThroughCommit()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        using (FileStream guard = new(
            candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.DeleteOnClose))
        {
            guard.Write([1, 2]);
            guard.Flush(flushToDisk: true);
            TransactionalFileCommit.Commit(original, digest, candidate, CancellationToken.None, beforeCommit: () =>
            {
                Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(candidate, [9]));
            });
        }
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, File.ReadAllBytes(original));
        Assert.IsFalse(File.Exists(candidate));
    }

    [TestMethod]
    public void ExternalChangesAreNotOverwritten()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        File.WriteAllBytes(candidate, [1, 2]);
        File.WriteAllBytes(original, [9, 8, 7, 6]);
        Assert.ThrowsExactly<TransactionalFileCommit.InputChangedException>(() =>
            TransactionalFileCommit.Commit(original, digest, candidate, CancellationToken.None));
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    public void FailureAfterOpeningTransactionRollsBackOriginal()
    {
        string original = Path.Combine(directory, "original.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        Assert.ThrowsExactly<FileNotFoundException>(() =>
            TransactionalFileCommit.Commit(original, digest, Path.Combine(directory, "missing.bin"), CancellationToken.None));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    public void WritersAndRenamesAreBlockedUntilAtomicCommit()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        File.WriteAllBytes(candidate, [1, 2]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        TransactionalFileCommit.Commit(original, digest, candidate, CancellationToken.None, beforeCommit: () =>
        {
            using (FileStream reader = new(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] visible = new byte[4];
                reader.ReadExactly(visible);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, visible);
            }
            Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(original, [9]));
            Assert.ThrowsExactly<IOException>(() => File.Move(original, Path.Combine(directory, "moved.bin")));
        });
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    public void CancellationAfterWritingRollsBackOriginal()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        File.WriteAllBytes(candidate, [1, 2]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        using CancellationTokenSource cancellation = new();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            TransactionalFileCommit.Commit(original, digest, candidate, cancellation.Token, beforeCommit: cancellation.Cancel));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    public void IdenticalBytesAtReplacedPathAreStillAnExternalChange()
    {
        string original = Path.Combine(directory, "original.bin");
        string candidate = Path.Combine(directory, "candidate.bin");
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        File.WriteAllBytes(candidate, [1, 2]);
        byte[] digest = SHA256.HashData(File.ReadAllBytes(original));
        TransactionalFileCommit.FileIdentity identity;
        using (var handle = File.OpenHandle(original))
        {
            identity = TransactionalFileCommit.ReadIdentity(handle);
        }
        File.Move(original, Path.Combine(directory, "old.bin"));
        File.WriteAllBytes(original, [1, 2, 3, 4]);
        Assert.ThrowsExactly<TransactionalFileCommit.InputChangedException>(() =>
            TransactionalFileCommit.Commit(original, digest, candidate, CancellationToken.None, identity));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(original));
    }
}
