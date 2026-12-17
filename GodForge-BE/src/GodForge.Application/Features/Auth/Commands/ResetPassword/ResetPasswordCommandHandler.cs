using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using MediatR;

namespace GodForge.Application.Features.Auth.Commands.ResetPassword;

public sealed class ResetPasswordCommandHandler : IRequestHandler<ResetPasswordCommand, Result>
{
    private readonly IUserRepository _users;
    private readonly IAuthChallengeRepository _challenges;
    private readonly ISecretHashService _secretHash;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IUserSessionRepository _sessions;
    private readonly ISessionValidationService _sessionValidation;
    private readonly IAuditWriter _auditWriter;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ResetPasswordCommandHandler(
        IUserRepository users,
        IAuthChallengeRepository challenges,
        ISecretHashService secretHash,
        IPasswordHasher passwordHasher,
        IRefreshTokenRepository refreshTokens,
        IUserSessionRepository sessions,
        ISessionValidationService sessionValidation,
        IAuditWriter auditWriter,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _users = users;
        _challenges = challenges;
        _secretHash = secretHash;
        _passwordHasher = passwordHasher;
        _refreshTokens = refreshTokens;
        _sessions = sessions;
        _sessionValidation = sessionValidation;
        _auditWriter = auditWriter;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        // A refresh can update the token/session versions while reset is revoking them.
        // Retry from authoritative state, including the single-use challenge, so a valid
        // reset can revoke the replacement token without accepting a consumed challenge.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return await ResetAsync(request, cancellationToken);
            }
            catch (ConcurrencyConflictException)
            {
                _unitOfWork.ClearTrackedChanges();
            }
        }

        return InvalidToken();
    }

    private async Task<Result> ResetAsync(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var user = await _users.GetByEmailAsync(request.Email, cancellationToken);
        if (user is null || user.Status != Domain.Enums.UserStatus.Active || user.DeletedAt is not null)
            return InvalidToken();

        var challenge = await _challenges.GetActiveAsync(user.NormalizedEmail, AuthChallengePurposes.PasswordReset, cancellationToken);
        if (challenge is null || !challenge.IsActive(now))
            return InvalidToken();

        if (!_secretHash.Verify(request.Token, challenge.SecretHash))
        {
            var retries = 3;
            while (retries-- > 0)
            {
                try
                {
                    challenge.RecordFailedAttempt(now);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                    break;
                }
                catch (ConcurrencyConflictException)
                {
                    if (retries == 0) break;
                    _unitOfWork.ClearTrackedChanges();
                    challenge = await _challenges.GetActiveAsync(user.NormalizedEmail, AuthChallengePurposes.PasswordReset, cancellationToken);
                    if (challenge is null || !challenge.IsActive(now)) break;
                }
            }
            return InvalidToken();
        }

        challenge.Consume(now);
        user.UpdatePassword(_passwordHasher.HashPassword(request.NewPassword), now);
        user.ClearPasswordResetToken(now);
        await _refreshTokens.RevokeAllForUserAsync(user.Id, "password-reset", now, cancellationToken);
        var revokedSessionIds = await _sessions.RevokeAllForUserAsync(user.Id, "password-reset", now, cancellationToken);
        await _auditWriter.WriteSecurityAsync(user.Id, "auth.password_reset", "high", new { SessionsRevoked = true }, cancellationToken);

        // Disable positive session caching before the password/security-stamp revocation is committed.
        // If the distributed cache is unavailable, fail before persistence rather than committing a
        // security change that another API instance could temporarily miss.
        await _sessionValidation.InvalidateSessionsAsync(revokedSessionIds, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    private static Result InvalidToken()
        => Result.Failure(ApplicationError.Validation("AUTH_RESET_TOKEN_INVALID", "Invalid or expired reset token."));
}
