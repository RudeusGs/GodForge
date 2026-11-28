using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Analysis.Queries.GetAiAdvisory;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using Moq;
using Xunit;

namespace GodForge.UnitTests.Application.Features.Analysis.Queries.GetAiAdvisory;

public sealed class GetAiAdvisoryQueryHandlerTests
{
    private readonly Mock<IProjectRepository> _projectsMock = new();
    private readonly Mock<IAiAnalysisRepository> _aiRepositoryMock = new();
    private readonly Mock<IAuthorizationService> _authorizationMock = new();
    private readonly GetAiAdvisoryQueryHandler _handler;

    public GetAiAdvisoryQueryHandlerTests()
    {
        _authorizationMock
            .Setup(a => a.HasPermissionAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                Permissions.AnalysisRead,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _handler = new GetAiAdvisoryQueryHandler(
            _projectsMock.Object,
            _aiRepositoryMock.Object,
            _authorizationMock.Object);
    }

    [Fact]
    public async Task Handle_ProjectNotFound_ReturnsNotFound()
    {
        // Arrange
        var projectId = Guid.NewGuid();
        _projectsMock.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Project?)null);

        var query = new GetAiAdvisoryQuery(projectId, Guid.NewGuid());

        // Act
        var result = await _handler.Handle(query, CancellationToken.None);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal("PROJECT_NOT_FOUND", result.Error?.Code);
    }

    [Fact]
    public async Task Handle_NoAdvisoryFound_ReturnsNotFound()
    {
        // Arrange
        var projectId = Guid.NewGuid();
        var project = Project.Create(Guid.NewGuid(), "Test Project", "test-project", "Desc", "4.2.1", ProjectVisibility.Private, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _projectsMock.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(project);

        _aiRepositoryMock.Setup(a => a.GetLatestByProjectAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AiAnalysisRun?)null);

        var query = new GetAiAdvisoryQuery(projectId, Guid.NewGuid());

        // Act
        var result = await _handler.Handle(query, CancellationToken.None);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal("ADVISORY_NOT_FOUND", result.Error?.Code);
    }

    [Fact]
    public async Task Handle_Success_ReturnsAdvisoryWithFindings()
    {
        // Arrange
        var projectId = Guid.NewGuid();
        var repositoryId = Guid.NewGuid();
        var project = Project.Create(Guid.NewGuid(), "Test Project", "test-project", "Desc", "4.2.1", ProjectVisibility.Private, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _projectsMock.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(project);

        var run = AiAnalysisRun.Create(
            projectId,
            repositoryId,
            "abc1234",
            "health_overview",
            "gemini",
            "gemini-1.5-pro",
            "health-overview-v1",
            "hash123",
            DateTimeOffset.UtcNow.AddMinutes(-5));

        run.MarkCompleted("Great repo", 1000, 500, null, null, DateTimeOffset.UtcNow);

        _aiRepositoryMock.Setup(a => a.GetLatestByProjectAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(run);

        var finding = AiFinding.Create(
            run.Id,
            "general",
            "warning",
            "Missing script",
            "Script not found",
            "Add the script",
            0.9m,
            "[]",
            "fingerprint123",
            DateTimeOffset.UtcNow);

        _aiRepositoryMock.Setup(a => a.GetFindingsByRunAsync(run.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<AiFinding> { finding });

        var query = new GetAiAdvisoryQuery(projectId, Guid.NewGuid());

        // Act
        var result = await _handler.Handle(query, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.NotNull(result.Value.Advisory);
        Assert.Equal(run.Id, result.Value.Advisory!.Id);
        Assert.Equal("gemini", result.Value.Advisory.Provider);
        Assert.Equal("completed", result.Value.Advisory.Status);

        Assert.Single(result.Value.Findings);
        Assert.Equal("warning", result.Value.Findings[0].Severity);
        Assert.Equal("Missing script", result.Value.Findings[0].Title);
    }

    [Fact]
    public async Task Handle_UnsupportedLocale_ReturnsValidationError()
    {
        var result = await _handler.Handle(
            new GetAiAdvisoryQuery(Guid.NewGuid(), Guid.NewGuid(), null, "fr-FR"),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("UNSUPPORTED_OUTPUT_LOCALE", result.Error?.Code);
    }

    [Fact]
    public async Task Handle_WhenRequestedLocaleMissing_ReturnsExplicitMismatchWithAlternateAdvisory()
    {
        var projectId = Guid.NewGuid();
        var repoId = Guid.NewGuid();
        var sha = new string('a', 40);
        var project = Project.Create(Guid.NewGuid(), "Test Project", "test-project", "Desc", "4.3", ProjectVisibility.Private, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _projectsMock.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);

        var enRun = AiAnalysisRun.Create(projectId, repoId, sha, "health_overview", "gemini", "gemini-3.8-flash", "health-overview-v2", "h1", DateTimeOffset.UtcNow.AddMinutes(-2), GodForge.Domain.Common.OutputLocales.English);
        enRun.MarkCompleted("English summary.", 200, 100, null, null, DateTimeOffset.UtcNow);
        _aiRepositoryMock.Setup(a => a.GetCompletedByProjectAsync(projectId, sha, It.IsAny<CancellationToken>()))
            .ReturnsAsync([enRun]);
        _aiRepositoryMock.Setup(a => a.GetFindingsByRunAsync(enRun.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var result = await _handler.Handle(new GetAiAdvisoryQuery(projectId, Guid.NewGuid(), sha, "vi-VN"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.MatchedRequestedLocale);
        Assert.Null(result.Value.Advisory);
        Assert.Equal("vi-VN", result.Value.RequestedLocale);
        Assert.NotNull(result.Value.AlternateAdvisory);
        Assert.Equal("en-US", result.Value.AlternateAdvisory!.OutputLocale);
        Assert.Equal(["en-US"], result.Value.AvailableLocales);
    }

    [Fact]
    public async Task Handle_WhenLegacyRunExists_MarksIsLegacyLocaleTrueWithoutArbitraryAssignment()
    {
        var projectId = Guid.NewGuid();
        var repoId = Guid.NewGuid();
        var sha = new string('c', 40);
        var project = Project.Create(Guid.NewGuid(), "Test Project", "test-project", "Desc", "4.3", ProjectVisibility.Private, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _projectsMock.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);

        var legacyRun = AiAnalysisRun.Create(projectId, repoId, sha, "health_overview", "gemini", "gemini-3.8-flash", "health-overview-v1", "h1", DateTimeOffset.UtcNow.AddMinutes(-5), outputLocale: null);
        legacyRun.MarkCompleted("Historical summary.", 200, 100, null, null, DateTimeOffset.UtcNow);
        _aiRepositoryMock.Setup(a => a.GetCompletedByProjectAsync(projectId, sha, It.IsAny<CancellationToken>()))
            .ReturnsAsync([legacyRun]);
        _aiRepositoryMock.Setup(a => a.GetFindingsByRunAsync(legacyRun.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var result = await _handler.Handle(new GetAiAdvisoryQuery(projectId, Guid.NewGuid(), sha, "vi-VN"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.MatchedRequestedLocale);
        Assert.True(result.Value.HasLegacyAdvisory);
        Assert.NotNull(result.Value.AlternateAdvisory);
        Assert.Null(result.Value.AlternateAdvisory!.OutputLocale);
        Assert.True(result.Value.AlternateAdvisory.IsLegacyLocale);
    }
    [Fact]
    public async Task Handle_WithoutReadPermission_ReturnsNotFoundToMaskTenantExistence()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        _authorizationMock.Setup(a => a.HasPermissionAsync(
                actorId,
                projectId,
                Permissions.AnalysisRead,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _handler.Handle(
            new GetAiAdvisoryQuery(projectId, actorId),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("PROJECT_NOT_FOUND", result.Error?.Code);
        _projectsMock.Verify(
            project => project.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

}
