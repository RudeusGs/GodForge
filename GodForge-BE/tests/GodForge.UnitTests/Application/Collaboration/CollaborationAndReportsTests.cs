using System.Text;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Reports;
using Xunit;

namespace GodForge.UnitTests.Application.Collaboration;

public sealed class CollaborationAndReportsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FindingState_TransitionsTrackVersionRequireReasonForIgnoreAndReopenOnRecurrence()
    {
        var state = FindingState.Create(Guid.NewGuid(), "key-1", "RULE-01", "scenes/main.tscn", "Main", "abc1234", "high", Now);
        Assert.Equal(FindingWorkflowStatus.Open, state.Status);
        Assert.Equal(1, state.Version);

        Assert.Throws<ArgumentException>(() => state.TransitionStatus(FindingWorkflowStatus.Ignored, "", null, Now));
        Assert.Throws<ArgumentException>(() => state.TransitionStatus(FindingWorkflowStatus.FalsePositive, null, null, Now));

        state.Assign(Guid.NewGuid(), "critical", Now.AddDays(3), Now.AddMinutes(5));
        Assert.Equal(2, state.Version);
        Assert.Equal("critical", state.Priority);

        state.TransitionStatus(FindingWorkflowStatus.Resolved, "Fixed in commit", "def5678", Now.AddMinutes(10));
        Assert.Equal(FindingWorkflowStatus.Resolved, state.Status);
        Assert.Equal(3, state.Version);

        state.RecordOccurrence("ghi9012", Now.AddMinutes(20));
        Assert.Equal(FindingWorkflowStatus.Reopened, state.Status);
        Assert.Equal("ghi9012", state.LastSeenCommitSha);
    }

    [Fact]
    public void SimplePdfReportBuilder_GeneratesValidPdf14JsonAndCsvWithProvenance()
    {
        var builder = new SimplePdfReportBuilder();
        var health = new RevisionHealthDto(
            Guid.NewGuid(), "0123456789abcdef0123456789abcdef01234567",
            86, 95, 80, 90, 100, 85,
            1, 1, 0, 0,
            "1.0.0", "1.0.0", "current-default-v1", "full",
            Now,
            [
                new HealthFindingItemDto(
                    Guid.NewGuid(), "k1", "GODOT_RESOURCE_MISSING", "Dependency", "critical",
                    "scenes/main.tscn", null, "Missing res://missing.tres", "Restore resource",
                    false, "open", "high", null, null, Now)
            ]);

        var pdf = builder.BuildReport("pdf", "GodForge Demo Studio", "Emberfall RPG", "http://forgejo/demo/emberfall.git", health, null, Now);
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal("pdf", pdf.Extension);
        var pdfText = Encoding.ASCII.GetString(pdf.Bytes);
        Assert.StartsWith("%PDF-1.4", pdfText, StringComparison.Ordinal);
        Assert.Contains("%%EOF", pdfText, StringComparison.Ordinal);
        Assert.Contains("Emberfall RPG", pdfText, StringComparison.Ordinal);
        Assert.Contains("GODOT_RESOURCE_MISSING", pdfText, StringComparison.Ordinal);
        Assert.Contains("parserVersion", pdf.ProvenanceJson, StringComparison.Ordinal);

        var json = builder.BuildReport("json", "GodForge Demo Studio", "Emberfall RPG", null, health, null, Now);
        Assert.Equal("application/json", json.ContentType);
        Assert.Contains("0123456789abcdef", Encoding.UTF8.GetString(json.Bytes), StringComparison.Ordinal);

        var csv = builder.BuildReport("csv", "GodForge Demo Studio", "Emberfall RPG", null, health, null, Now);
        Assert.Equal("text/csv", csv.ContentType);
        var csvText = Encoding.UTF8.GetString(csv.Bytes);
        Assert.Contains("StableKey,RuleCode,Category,Severity", csvText, StringComparison.Ordinal);
        Assert.Contains("GODOT_RESOURCE_MISSING", csvText, StringComparison.Ordinal);
    }
}
