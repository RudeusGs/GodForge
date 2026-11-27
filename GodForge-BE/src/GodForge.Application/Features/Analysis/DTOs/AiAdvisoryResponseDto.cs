namespace GodForge.Application.Features.Analysis.DTOs;

public sealed record AiAdvisoryResponseDto(
    AiAdvisoryDto? Advisory,
    IReadOnlyList<AiFindingDto> Findings,
    string? RequestedLocale = null,
    bool MatchedRequestedLocale = true,
    IReadOnlyList<string>? AvailableLocales = null,
    bool HasLegacyAdvisory = false,
    AiAdvisoryDto? AlternateAdvisory = null,
    IReadOnlyList<AiFindingDto>? AlternateFindings = null);

public sealed record AiAdvisoryDto(
    Guid Id,
    Guid ProjectId,
    Guid RepositoryId,
    string CommitSha,
    string Provider,
    string Model,
    string Status,
    string? Summary,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? PromptVersion = null,
    int? InputTokenCount = null,
    int? OutputTokenCount = null,
    string? ErrorCode = null,
    string? OutputLocale = null,
    bool IsLegacyLocale = false);
