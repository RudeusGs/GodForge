using FluentValidation;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Domain.Common;

namespace GodForge.Application.Features.Repositories.Commands.TriggerRepositoryAnalysis;

public sealed class TriggerRepositoryAnalysisCommandValidator : AbstractValidator<TriggerRepositoryAnalysisCommand>
{
    public TriggerRepositoryAnalysisCommandValidator()
    {
        RuleFor(x => x.ProjectId).NotEmpty();
        RuleFor(x => x.Branch).MaximumLength(150);
        RuleFor(x => x.AnalysisProfile)
            .NotEmpty()
            .Must(AiAdvisoryModes.IsSupported)
            .WithMessage("AnalysisProfile must select a supported AI advisory mode, not a deterministic analysis profile key.");
        RuleFor(x => x.OutputLocale)
            .Must(locale => OutputLocales.TryNormalize(locale, out _))
            .WithErrorCode("UNSUPPORTED_OUTPUT_LOCALE")
            .WithMessage("OutputLocale must be one of: vi-VN, en-US.");
    }
}
