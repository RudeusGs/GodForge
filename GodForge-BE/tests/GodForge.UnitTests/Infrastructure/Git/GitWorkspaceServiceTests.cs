using System.Net;
using System.Text;
using GodForge.Application.Common.Interfaces;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.Git;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace GodForge.UnitTests.Infrastructure.Git;

public sealed class GitWorkspaceServiceTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.10.20")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("203.0.113.10")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    public void IsRestrictedAddress_RejectsNonPublicRanges(string value)
    {
        Assert.True(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse(value)));
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    public void IsRestrictedAddress_AllowsPublicAddresses(string value)
    {
        Assert.False(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse(value)));
    }

    [Fact]
    public void IsRestrictedAddress_NormalizesIpv4MappedIpv6()
    {
        Assert.True(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse("::ffff:127.0.0.1")));
    }

    [Fact]
    public async Task ExceedsNullDelimitedEntryLimitAsync_StopsAfterLimitIsExceeded()
    {
        await using var stream = new MemoryStream("one\0two\0three\0"u8.ToArray());

        var exceeded = await GitWorkspaceService.ExceedsNullDelimitedEntryLimitAsync(stream, 2);

        Assert.True(exceeded);
    }

    [Fact]
    public async Task ExceedsNullDelimitedEntryLimitAsync_AllowsEntriesAtConfiguredLimit()
    {
        await using var stream = new MemoryStream("one\0two\0"u8.ToArray());

        var exceeded = await GitWorkspaceService.ExceedsNullDelimitedEntryLimitAsync(stream, 2);

        Assert.False(exceeded);
    }

    [Fact]
    public void GetNextLimitMonitorInterval_UsesBoundedExponentialBackoff()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(20), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(30), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(20)));
        Assert.Equal(TimeSpan.FromSeconds(30), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task SyncAsync_WhenDistributedLockFails_ReleasesRepositoryLockEntry()
    {
        var repositoryLockProvider = new Mock<IRepositoryLockProvider>();
        repositoryLockProvider
            .Setup(provider => provider.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var settings = Options.Create(new RepositoryProcessingSettings
        {
            WorkspaceRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            GitCommandTimeoutSeconds = 30
        });
        var service = new GitWorkspaceService(
            settings,
            repositoryLockProvider.Object,
            NullLogger<GitWorkspaceService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SyncAsync(
            Guid.NewGuid(),
            "https://github.com/example/repository.git",
            "main",
            CancellationToken.None));

        Assert.Equal(0, GitWorkspaceService.RepositoryLockCount);
        repositoryLockProvider.Verify(
            provider => provider.AcquireAsync(It.IsAny<Guid>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("http://evil.example.com/repo.git")]
    [InlineData("http://user:pass@localhost:13000/org/repo.git")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    public async Task SyncHostedAsync_RejectsUnpinnedOrCredentialedUrls(string cloneUrl)
    {
        var repositoryLockProvider = new Mock<IRepositoryLockProvider>();
        var settings = Options.Create(new RepositoryProcessingSettings
        {
            WorkspaceRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            GitCommandTimeoutSeconds = 30
        });
        var forgejo = Options.Create(new ForgejoSettings
        {
            Enabled = true,
            BaseUrl = "http://forgejo:3000",
            PublicUrl = "http://localhost:13000",
            AllowLocalHttp = true,
            ApiToken = "test-token"
        });
        var service = new GitWorkspaceService(
            settings,
            repositoryLockProvider.Object,
            NullLogger<GitWorkspaceService>.Instance,
            forgejo);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SyncHostedAsync(
            Guid.NewGuid(),
            cloneUrl,
            "main",
            CancellationToken.None));
    }

    [Theory]
    [InlineData("ref: refs/heads/master\tHEAD\n0123456789abcdef0123456789abcdef01234567\tHEAD\n", "master")]
    [InlineData("ref: refs/heads/release/4.3\tHEAD\r\n", "release/4.3")]
    [InlineData("0123456789abcdef0123456789abcdef01234567\tHEAD\n", null)]
    [InlineData("ref: refs/heads/../escape\tHEAD\n", null)]
    [InlineData("", null)]
    public void ParseRemoteHeadBranch_ResolvesValidSymrefOnly(string lsRemoteOutput, string? expected)
    {
        var actual = GitWorkspaceService.ParseRemoteHeadBranch(lsRemoteOutput);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task CheckLsTreeLongLimitsAsync_RejectsOversizedBlobsAndExcessiveFilesPreCheckout()
    {
        var treeBytes = Encoding.UTF8.GetBytes(
            "100644 blob 0123456789abcdef0123456789abcdef01234567    600\tassets/hero.png\0" +
            "100644 blob 1123456789abcdef0123456789abcdef01234567    500\tassets/boss.png\0");

        await using var withinStream = new MemoryStream(treeBytes);
        Assert.Null(await GitWorkspaceService.CheckLsTreeLongLimitsAsync(withinStream, maximumEntries: 2, maximumBytes: 1100));

        await using var oversizedBytesStream = new MemoryStream(treeBytes);
        var sizeViolation = await GitWorkspaceService.CheckLsTreeLongLimitsAsync(oversizedBytesStream, maximumEntries: 10, maximumBytes: 1000);
        Assert.NotNull(sizeViolation);
        Assert.Contains("size limit", sizeViolation, StringComparison.OrdinalIgnoreCase);

        await using var tooManyFilesStream = new MemoryStream(treeBytes);
        var countViolation = await GitWorkspaceService.CheckLsTreeLongLimitsAsync(tooManyFilesStream, maximumEntries: 1, maximumBytes: 10000);
        Assert.NotNull(countViolation);
        Assert.Contains("file-count limit", countViolation, StringComparison.OrdinalIgnoreCase);
    }
}
