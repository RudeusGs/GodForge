using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Auth.DTOs;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using MediatR;

namespace GodForge.Application.Features.Auth.Commands.Register;

public sealed class RegisterCommandHandler : IRequestHandler<RegisterCommand, Result<UserDto>>
{
    private readonly IUserRepository _users;
    private readonly IAuthChallengeRepository _challenges;
    private readonly ISecretHashService _secretHash;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAuditWriter _auditWriter;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAutomaticGitIdentityEnqueuer? _gitIdentityEnqueuer;
    private readonly IProfileRegistrationProvisioner? _profileProvisioner;

    public RegisterCommandHandler(
        IUserRepository users,
        IAuthChallengeRepository challenges,
        ISecretHashService secretHash,
        IPasswordHasher passwordHasher,
        IAuditWriter auditWriter,
        IClock clock,
        IUnitOfWork unitOfWork,
        IAutomaticGitIdentityEnqueuer? gitIdentityEnqueuer = null,
        IProfileRegistrationProvisioner? profileProvisioner = null)
    {
        _users = users;
        _challenges = challenges;
        _secretHash = secretHash;
        _passwordHasher = passwordHasher;
        _auditWriter = auditWriter;
        _clock = clock;
        _unitOfWork = unitOfWork;
        _gitIdentityEnqueuer = gitIdentityEnqueuer;
        _profileProvisioner = profileProvisioner;
    }

    public async Task<Result<UserDto>> Handle(RegisterCommand request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var normalizedEmail = User.NormalizeEmail(request.Email);
        var challenge = await _challenges.GetActiveAsync(normalizedEmail, AuthChallengePurposes.Registration, cancellationToken);
        if (challenge is null || now >= challenge.ExpiresAt)
            return ApplicationError.Validation("AUTH_OTP_EXPIRED", "OTP expired or not found. Please request a new one.");
        if (!challenge.IsActive(now))
            return ApplicationError.Validation("AUTH_OTP_INVALID", "Invalid OTP verification code.");

        if (!_secretHash.Verify(request.Otp, challenge.SecretHash))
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
                    challenge = await _challenges.GetActiveAsync(normalizedEmail, AuthChallengePurposes.Registration, cancellationToken);
                    if (challenge is null || !challenge.IsActive(now)) break;
                }
            }
            return ApplicationError.Validation("AUTH_OTP_INVALID", "Invalid OTP verification code.");
        }

        if (await _users.GetByEmailAsync(request.Email, cancellationToken) is not null)
            return ApplicationError.Conflict("AUTH_EMAIL_EXISTS", "Email is already in use.");

        var user = User.Create(request.Email, request.DisplayName, _passwordHasher.HashPassword(request.Password), now);
        user.MarkEmailVerified(now);
        challenge.Consume(now);
        await _users.AddAsync(user, cancellationToken);
        if (_profileProvisioner is not null)
        {
            await _profileProvisioner.ProvisionForNewUserAsync(user.Id, user.DisplayName, now, cancellationToken);
        }
        if (_gitIdentityEnqueuer is not null)
        {
            await _gitIdentityEnqueuer.EnqueueForNewUserAsync(
                user.Id,
                user.DisplayName,
                Guid.NewGuid().ToString("N"),
                now,
                cancellationToken);
        }
        await _auditWriter.WriteSecurityAsync(user.Id, "auth.registration_completed", "informational", null, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return ApplicationError.Validation("AUTH_OTP_INVALID", "The OTP has already been consumed.");
        }
        catch (UniqueConstraintConflictException exception)
            when (exception.Constraint == UniqueConstraintKind.UserNormalizedEmail)
        {
            return ApplicationError.Conflict("AUTH_EMAIL_EXISTS", "Email is already in use.");
        }

        return UserDto.From(user);
    }
}
