using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Intelligence.Queries;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Security;
using Moq;

namespace GodForge.UnitTests.Features.Intelligence;

public sealed class ExplorationAndExportUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("scene", "scenes/main.tscn", GraphNodeSubtypes.Scene)]
    [InlineData("script", "scripts/player.gd", GraphNodeSubtypes.GdScript)]
    [InlineData("script", "scripts/Player.cs", GraphNodeSubtypes.CSharp)]
    [InlineData("resource", "data/theme.tres", GraphNodeSubtypes.Resource)]
    [InlineData("asset", "textures/hero.png", GraphNodeSubtypes.Texture)]
    [InlineData("asset", "shaders/water.gdshader", GraphNodeSubtypes.Shader)]
    [InlineData("asset", "audio/bgm.ogg", GraphNodeSubtypes.Audio)]
    [InlineData("asset", "fonts/ui.ttf", GraphNodeSubtypes.Font)]
    [InlineData("asset", "anim/walk.anim", GraphNodeSubtypes.Animation)]
    [InlineData("resource", "project.godot", GraphNodeSubtypes.Project)]
    public void GraphNodeSubtypes_ClassifiesCanonicalGodotFileTypes(string nodeType, string path, string expected)
    {
        Assert.Equal(expected, GraphNodeSubtypes.Classify(nodeType, path));
    }

    [Fact]
    public void SecretRedactor_RedactWithReport_CountsAndClassifiesKnownSecrets()
    {
        var redactor = new SecretRedactor();
        // Construct synthetic non-live token patterns via concatenation to avoid static scanner false positives.
        var fakeGoogleKey = "AIza" + "SyA12345678901234567890123456789012";
        var fakeGithubPat = "ghp_" + "1234567890abcdef1234567890abcdef1234";
        var fakeJwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9" + ".eyJzdWIiOiIxMjM0NTY3ODkwIn0" + ".abcDEF1234567890";
        var raw = $"var api_key = \"{fakeGoogleKey}\"\nvar gh = \"{fakeGithubPat}\"\nvar auth = \"Bearer {fakeJwt}\"\npassword = \"super_secret_password_123\"\n";

        var report = redactor.RedactWithReport(raw);

        Assert.True(report.RedactedCount >= 3);
        Assert.NotEmpty(report.MatchedCategories);
        Assert.DoesNotContain(fakeGoogleKey, report.RedactedContent);
        Assert.DoesNotContain(fakeGithubPat, report.RedactedContent);
        Assert.DoesNotContain("super_secret_password_123", report.RedactedContent);
    }

    [Fact]
    public void AiContextExportRules_Normalize_DefaultsCompactAndClampsLimits()
    {
        var req = new AiContextExportRequest
        {
            Format = "ZIP",
            Scope = "MODULES",
            Preset = "compact",
            TraversalDepth = 99,
            MaxBytes = 1000L * 1024 * 1024,
            MaxRecords = 999_999
        };

        var normalized = AiContextExportRules.Normalize(req, new string('a', 40), null, "en-US");

        Assert.Equal("zip", normalized.Format);
        Assert.Equal("modules", normalized.Scope);
        Assert.Equal("compact", normalized.Preset);
        Assert.Equal(6, normalized.TraversalDepth);
        Assert.Equal(50L * 1024 * 1024, normalized.MaxBytes);
        Assert.Equal(250_000, normalized.MaxRecords);
        Assert.False(normalized.IncludeFullSource);
        Assert.False(normalized.IncludeSourceExcerpts);
        Assert.NotNull(normalized.Sections);
        Assert.False(normalized.Sections!.AiAdvisory);
    }

    [Fact]
    public async Task CreateAiContextExport_NonMember_ReturnsNotFoundForTenantSecrecy()
    {
        var (handler, mocks) = BuildCreateHandler();
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ProjectsRead, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var res = await handler.Handle(new CreateAiContextExportCommand(Guid.NewGuid(), Guid.NewGuid(), new AiContextExportRequest(), "corr-1"), CancellationToken.None);

        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.NotFound, res.Error!.Type);
    }

    [Fact]
    public async Task CreateAiContextExport_ViewerWithoutExportPermission_ReturnsForbidden()
    {
        var (handler, mocks) = BuildCreateHandler();
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ProjectsRead, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var res = await handler.Handle(new CreateAiContextExportCommand(Guid.NewGuid(), Guid.NewGuid(), new AiContextExportRequest(), "corr-2"), CancellationToken.None);

        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.Forbidden, res.Error!.Type);
    }

    [Fact]
    public async Task CreateAiContextExport_FullSourceWithoutRepositoryRead_ReturnsForbidden()
    {
        var (handler, mocks) = BuildCreateHandler();
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ProjectsRead, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ReportsExport, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        mocks.Auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.RepositoryRead, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var res = await handler.Handle(new CreateAiContextExportCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new AiContextExportRequest { IncludeFullSource = true },
            "corr-3"), CancellationToken.None);

        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.Forbidden, res.Error!.Type);
    }

    [Fact]
    public async Task CreateAiContextExport_MissingAnalysis_ReturnsConflict()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        var proj = Project.Create(orgId, "Demo", "demo", null, "4.3", ProjectVisibility.Private, actorId, Now);

        var (handler, mocks) = BuildCreateHandler();
        mocks.Auth.Setup(a => a.HasPermissionAsync(actorId, projectId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        mocks.Projects.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(proj);
        mocks.Intelligence.Setup(i => i.GetRevisionSummaryAsync(projectId, "latest", It.IsAny<CancellationToken>())).ReturnsAsync((RevisionSummaryDto?)null);

        var res = await handler.Handle(new CreateAiContextExportCommand(projectId, actorId, new AiContextExportRequest(), "corr-4"), CancellationToken.None);

        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.Conflict, res.Error!.Type);
        Assert.Equal("ANALYSIS_INCOMPLETE", res.Error!.Code);
    }

    [Fact]
    public async Task CreateAiContextExport_ValidRequest_QueuesDurableJobOutboxAndAuditAtomically()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        var sha = new string('f', 40);
        var proj = Project.Create(orgId, "Game", "game", null, "4.3", ProjectVisibility.Private, actorId, Now);
        var rev = new RevisionSummaryDto(Guid.NewGuid(), sha, sha[..8], "main", "ready", 80, 0, 0, 0, 2, 4, 4, 10, "1.0.0", "1.0.0", "full", Now);

        var (handler, mocks) = BuildCreateHandler();
        mocks.Auth.Setup(a => a.HasPermissionAsync(actorId, projectId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        mocks.Projects.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(proj);
        mocks.Intelligence.Setup(i => i.GetRevisionSummaryAsync(projectId, "latest", It.IsAny<CancellationToken>())).ReturnsAsync(rev);

        var res = await handler.Handle(new CreateAiContextExportCommand(
            projectId,
            actorId,
            new AiContextExportRequest { Format = "zip", Scope = "full_project", OutputLocale = "vi-VN" },
            "corr-5",
            "idem-key-1"), CancellationToken.None);

        Assert.True(res.IsSuccess);
        Assert.Equal("zip", res.Value.Format);
        Assert.Equal("full_project", res.Value.Scope);
        Assert.Equal("vi-VN", res.Value.OutputLocale);
        Assert.Equal(sha, res.Value.CommitSha);

        mocks.Jobs.Verify(j => j.AddAsync(It.Is<Job>(x => x.Type == JobType.BuildAiContext && x.QueueName == WorkerQueueNames.RepositoryContext), It.IsAny<CancellationToken>()), Times.Once);
        mocks.Collab.Verify(c => c.AddPendingReportExportAsync(It.Is<ReportExport>(x => x.Type == AiContextExportRules.ExportType && x.Format == "zip"), It.IsAny<CancellationToken>()), Times.Once);
        mocks.Outbox.Verify(o => o.EnqueueAsync(WorkerQueueNames.RepositoryContext, It.IsAny<AiContextExportJobMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        mocks.Audit.Verify(a => a.WriteAuditAsync(actorId, projectId, "context.export_requested", "ai_context_export", It.IsAny<Guid?>(), "succeeded", It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        mocks.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed record HandlerMocks(
        Mock<ICollaborationStore> Collab,
        Mock<IProjectIntelligenceStore> Intelligence,
        Mock<IProjectRepository> Projects,
        Mock<IGitRepositoryRepository> Repos,
        Mock<IJobRepository> Jobs,
        Mock<IOutboxWriter> Outbox,
        Mock<IAuthorizationService> Auth,
        Mock<IAuditWriter> Audit,
        Mock<IActivityWriter> Activity,
        Mock<IUnitOfWork> UnitOfWork);

    private static (CreateAiContextExportCommandHandler Handler, HandlerMocks Mocks) BuildCreateHandler()
    {
        var collab = new Mock<ICollaborationStore>();
        var intel = new Mock<IProjectIntelligenceStore>();
        var projects = new Mock<IProjectRepository>();
        var repos = new Mock<IGitRepositoryRepository>();
        var jobs = new Mock<IJobRepository>();
        var outbox = new Mock<IOutboxWriter>();
        var auth = new Mock<IAuthorizationService>();
        var audit = new Mock<IAuditWriter>();
        var activity = new Mock<IActivityWriter>();
        var uow = new Mock<IUnitOfWork>();
        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(Now);

        var handler = new CreateAiContextExportCommandHandler(
            collab.Object, intel.Object, projects.Object, repos.Object,
            jobs.Object, outbox.Object, auth.Object, audit.Object,
            activity.Object, uow.Object, clock.Object);

        return (handler, new HandlerMocks(collab, intel, projects, repos, jobs, outbox, auth, audit, activity, uow));
    }
}
