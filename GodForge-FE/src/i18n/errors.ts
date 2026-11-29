import axios from 'axios';

export type ErrorLocale = 'vi-VN' | 'en-US';

let localeProvider: () => ErrorLocale = () => 'en-US';

export function registerErrorLocaleProvider(provider: () => ErrorLocale) {
    localeProvider = provider;
}

function activeLocale(): ErrorLocale {
    return localeProvider();
}

export interface UserFacingError {
    code?: string;
    title: string;
    description: string;
    retryable: boolean;
    recommendedActions: string[];
    fieldErrors?: Record<string, string>;
    referenceId?: string;
}

interface ErrorCopyEntry {
    title: string;
    description: string;
    retryable: boolean;
    recommendedActions: string[];
}

type ErrorCatalog = Record<string, ErrorCopyEntry>;

const EN_CATALOG: ErrorCatalog = {
    GENERIC: {
        title: 'Action could not be completed',
        description: 'Something interrupted this request before it could finish. Your work has been preserved.',
        retryable: true,
        recommendedActions: ['Try the action again in a moment.', 'Refresh the workspace if the state looks outdated.'],
    },
    NETWORK_UNAVAILABLE: {
        title: 'Unable to reach GodForge',
        description: 'The workspace server did not respond. Check your connection and please retry.',
        retryable: true,
        recommendedActions: ['Check your connection and retry.', 'If running locally, confirm the API service is healthy.'],
    },
    UNAUTHORIZED: {
        title: 'Sign in required',
        description: 'Your session is no longer active or has expired.',
        retryable: false,
        recommendedActions: ['Sign in again to continue working.'],
    },
    SECURITY_FORBIDDEN: {
        title: 'Access restricted',
        description: 'You do not have permission for this action.',
        retryable: false,
        recommendedActions: ['Ask an organization or project owner if you need elevated permissions.'],
    },
    REPOSITORY_PERMISSION_DENIED: {
        title: 'Repository permission required',
        description: 'Only a Project Owner or Maintainer can configure, recover, or manage this repository.',
        retryable: false,
        recommendedActions: ['Contact a Project Owner or Maintainer to update repository settings.'],
    },
    NOT_FOUND: {
        title: 'Workspace resource unavailable',
        description: 'This workspace, project, or resource is unavailable or could not be found.',
        retryable: false,
        recommendedActions: ['Return to your organizations or projects list and verify the link.'],
    },
    CONCURRENCY_CONFLICT: {
        title: 'Workspace changed elsewhere',
        description: 'The workspace changed in another session while you were editing it. Refresh and try again.',
        retryable: true,
        recommendedActions: ['Refresh to load the latest state and apply your changes again.'],
    },
    VALIDATION_ERROR: {
        title: 'Check the entered details',
        description: 'Check the entered details and try again.',
        retryable: false,
        recommendedActions: ['Review the highlighted fields and try again.'],
    },
    AUTH_INVALID_CREDENTIALS: {
        title: 'Incorrect email or password',
        description: 'The email address or password you entered could not be verified.',
        retryable: true,
        recommendedActions: ['Check your email and password and try again.', 'Use password reset if you no longer remember your password.'],
    },
    AUTH_EMAIL_EXISTS: {
        title: 'Email already registered',
        description: 'An account with this email address already exists.',
        retryable: false,
        recommendedActions: ['Sign in with your existing account or use a different email address.'],
    },
    AUTH_OTP_INVALID: {
        title: 'Verification code did not match',
        description: 'The 6-digit verification code is incorrect or has already been used.',
        retryable: true,
        recommendedActions: ['Re-enter the code from your latest email or request a new verification code.'],
    },
    AUTH_OTP_EXPIRED: {
        title: 'Verification code expired',
        description: 'Your verification code has expired.',
        retryable: true,
        recommendedActions: ['Request a fresh verification code and complete registration.'],
    },
    AUTH_RATE_LIMITED: {
        title: 'Too many requests',
        description: 'Please wait a moment before sending another request.',
        retryable: true,
        recommendedActions: ['Wait a few seconds and retry.'],
    },
    AUTH_SESSION_LIMIT_REACHED: {
        title: 'Active session limit reached',
        description: 'Your account already has the maximum number of concurrent active sessions.',
        retryable: false,
        recommendedActions: ['Revoke an older session in Account Security and try again.'],
    },
    INVITE_INVALID_OR_EXPIRED: {
        title: 'Invitation is no longer valid',
        description: 'This invitation link is invalid, expired, revoked, or was issued for a different email address.',
        retryable: false,
        recommendedActions: ['Ask an organization owner or admin to send a new invitation.'],
    },
    INVITE_ALREADY_PENDING: {
        title: 'Invitation already sent',
        description: 'An active invitation is already pending for this email address.',
        retryable: false,
        recommendedActions: ['Check the pending invitations list or resend after revoking the previous invitation.'],
    },
    LAST_OWNER_REQUIRED: {
        title: 'Owner required',
        description: 'At least one active owner is required for this organization and its projects.',
        retryable: false,
        recommendedActions: ['Assign another active owner before changing or removing this role.'],
    },
    MEMBERSHIP_NOT_FOUND: {
        title: 'Member not found',
        description: 'This membership no longer exists or is already inactive.',
        retryable: false,
        recommendedActions: ['Refresh the member list to see the current team.'],
    },
    MEMBERSHIP_ALREADY_EXISTS: {
        title: 'Already a member',
        description: 'This user is already an active member of this workspace.',
        retryable: false,
        recommendedActions: ['Edit their existing role from the members list instead.'],
    },
    ORGANIZATION_SLUG_EXISTS: {
        title: 'Address already in use',
        description: 'Another organization or project already uses this slug.',
        retryable: false,
        recommendedActions: ['Choose a different slug and try again.'],
    },
    ORGANIZATION_SLUG_RESERVED: {
        title: 'Reserved workspace address',
        description: 'This slug is reserved by GodForge and cannot be used.',
        retryable: false,
        recommendedActions: ['Choose a different slug name.'],
    },
    ORGANIZATION_QUOTA_EXCEEDED: {
        title: 'Organization limit reached',
        description: 'Your account has reached the maximum number of organizations.',
        retryable: false,
        recommendedActions: ['Use an existing organization or archive an unused one.'],
    },
    ORGANIZATION_INVITATION_QUOTA_EXCEEDED: {
        title: 'Pending invitation limit reached',
        description: 'This organization has reached the limit of pending invitations.',
        retryable: false,
        recommendedActions: ['Revoke unused invitations before sending new ones.'],
    },
    ORGANIZATION_NOT_ACTIVE: {
        title: 'Organization is not active',
        description: 'This organization is archived or being removed and cannot be modified.',
        retryable: false,
        recommendedActions: ['Restore the organization or switch to an active organization.'],
    },
    PROJECT_ARCHIVED: {
        title: 'Project is archived',
        description: 'Archived projects are read-only until restored.',
        retryable: false,
        recommendedActions: ['Restore the project in Project Settings before making changes.'],
    },
    PROJECT_NOT_ACTIVE: {
        title: 'Project is not active',
        description: 'This project or its organization is not active and cannot accept changes.',
        retryable: false,
        recommendedActions: ['Verify the project and organization are active before retrying.'],
    },
    SETTINGS_POLICY_RESTRICTED: {
        title: 'Restricted by policy',
        description: 'This capability is restricted by current platform or organization policy.',
        retryable: false,
        recommendedActions: ['Review organization capability settings with an owner.'],
    },
    IDEMPOTENCY_KEY_REUSED: {
        title: 'Duplicate submission detected',
        description: 'This request identifier was already used with different data.',
        retryable: true,
        recommendedActions: ['Refresh and submit the updated form again.'],
    },
    FORGEJO_NOT_CONFIGURED: {
        title: 'Managed Git hosting is not enabled',
        description: 'This GodForge environment does not have managed Forgejo repository hosting configured.',
        retryable: false,
        recommendedActions: [
            'Connect an existing external HTTPS Git repository instead.',
            'Or enable managed Forgejo hosting on the server before creating hosted repositories.',
        ],
    },
    FORGEJO_UNAVAILABLE: {
        title: 'Git hosting service temporarily unavailable',
        description: 'GodForge could not reach the hosted Git service to complete this step. Your project is intact and safe.',
        retryable: true,
        recommendedActions: [
            'Wait a moment and retry.',
            'You can also edit the repository configuration or connect an external HTTPS repository.',
        ],
    },
    HOSTED_GIT_UNAVAILABLE: {
        title: 'Git hosting service temporarily unavailable',
        description: 'The hosted Git service did not respond in time. Your project is intact—please retry shortly.',
        retryable: true,
        recommendedActions: [
            'Retry once the Git service recovers.',
            'Or switch to connecting an existing external HTTPS Git repository.',
        ],
    },
    FORGEJO_SERVICE_ACCOUNT_INVALID: {
        title: 'Hosted Git service configuration needs attention',
        description: 'The server hosting integration could not authenticate safely with the Git provider.',
        retryable: false,
        recommendedActions: [
            'Contact your workspace administrator to verify the hosting service token.',
            'Meanwhile, you can connect an existing external HTTPS Git repository.',
        ],
    },
    FORGEJO_PROVISIONER_UNAUTHORIZED: {
        title: 'Automatic Git identity service needs attention',
        description: 'The automatic Git account provisioning credential is not accepted by the Git provider.',
        retryable: false,
        recommendedActions: ['Ask an administrator to verify the isolated identity provisioning credential.'],
    },
    FORGEJO_WEBHOOK_NOT_CONFIGURED: {
        title: 'Repository webhook setup incomplete',
        description: 'Automatic push synchronization webhooks are not configured on this server.',
        retryable: false,
        recommendedActions: ['Contact your workspace administrator to check the Forgejo webhook configuration.'],
    },
    FORGEJO_WEBHOOK_UNCONFIRMED: {
        title: 'Could not confirm repository webhook',
        description: 'The Git provider did not confirm the push synchronization webhook yet.',
        retryable: true,
        recommendedActions: ['Retry repository setup or refresh the repository status in a moment.'],
    },
    FORGEJO_RECONCILIATION_INCOMPLETE: {
        title: 'Repository permissions still syncing',
        description: 'Git provider access permissions could not be confirmed yet and will retry automatically.',
        retryable: true,
        recommendedActions: ['Refresh in a few moments to confirm access synchronization.'],
    },
    FORGEJO_RESPONSE_INVALID: {
        title: 'Unexpected response from Git provider',
        description: 'The hosted Git service returned an unexpected response while processing this request.',
        retryable: true,
        recommendedActions: ['Retry the operation in a moment.'],
    },
    FORGEJO_RESPONSE_TOO_LARGE: {
        title: 'Git provider response exceeded safety limit',
        description: 'The repository response exceeded GodForge safety bounds.',
        retryable: false,
        recommendedActions: ['Browse a smaller directory or inspect the repository locally via Git.'],
    },
    FORGEJO_IDENTITY_CONFLICT: {
        title: 'Git account conflict detected',
        description: 'This Git provider identity is already associated with another account or could not be matched safely.',
        retryable: false,
        recommendedActions: ['Contact an administrator or retry provisioning to assign a unique managed Git identity.'],
    },
    FORGEJO_IDENTITY_INVALID: {
        title: 'Git identity could not be verified',
        description: 'The Git account credentials could not be validated.',
        retryable: false,
        recommendedActions: ['Use automatic Git identity setup or verify your account details and try again.'],
    },
    FORGEJO_IDENTITY_RETRY_EXHAUSTED: {
        title: 'Automatic Git identity setup paused',
        description: 'GodForge tried several times to prepare your managed Git identity while the provider was unavailable.',
        retryable: true,
        recommendedActions: ['Select Retry Git identity setup once the Git service is reachable.'],
    },
    GIT_IDENTITY_PROVISIONING_DISABLED: {
        title: 'Automatic Git identity setup is unavailable',
        description: 'This server does not have automatic managed Git account provisioning enabled.',
        retryable: false,
        recommendedActions: ['You can still browse repositories inside GodForge or connect an external HTTPS repository.'],
    },
    GIT_IDENTITY_NOT_READY: {
        title: 'Git identity is still being prepared',
        description: 'Your personal Git account is not ready yet, so SSH keys cannot be registered right now.',
        retryable: true,
        recommendedActions: ['Wait a few seconds for automatic setup to finish, or trigger Retry setup.'],
    },
    GIT_SSH_KEY_INVALID: {
        title: 'Invalid SSH public key',
        description: 'Paste a valid OpenSSH public key starting with ssh-ed25519, ssh-rsa, or ecdsa-sha2.',
        retryable: false,
        recommendedActions: ['Copy the full contents of your .pub file (never your private key) and try again.'],
    },
    GIT_SSH_KEY_DUPLICATE: {
        title: 'SSH key already registered',
        description: 'This SSH public key is already added to your Git account.',
        retryable: false,
        recommendedActions: ['Use this existing key to clone over SSH, or paste a different public key.'],
    },
    GIT_SSH_KEY_NOT_FOUND: {
        title: 'SSH key not found',
        description: 'That SSH key has already been removed.',
        retryable: false,
        recommendedActions: ['Refresh your SSH keys list.'],
    },
    REPOSITORY_NOT_CONNECTED: {
        title: 'No repository connected',
        description: 'This project does not have a Git repository configured yet.',
        retryable: false,
        recommendedActions: ['Create a private hosted repository or connect an existing external HTTPS repository.'],
    },
    REPOSITORY_ALREADY_CONNECTED: {
        title: 'Repository already configured',
        description: 'A repository is already connected to this project.',
        retryable: false,
        recommendedActions: ['Refresh the page to open the connected repository.'],
    },
    REPOSITORY_PROVIDER_INVALID: {
        title: 'Unsupported Git repository URL or provider',
        description: 'External linked repositories require a valid HTTPS Git URL from GitHub, GitLab, Bitbucket, or a generic HTTPS server.',
        retryable: false,
        recommendedActions: ['Enter an HTTPS repository URL (for example https://github.com/org/repo.git) and try again.'],
    },
    REPOSITORY_PROVISION_FAILED: {
        title: 'Could not create repository',
        description: 'Hosted repository creation did not complete. Your project is unaffected and you can recover below.',
        retryable: true,
        recommendedActions: [
            'Retry creating the repository.',
            'Edit the repository name or default branch and try again.',
            'Switch to connecting an existing external HTTPS repository, or abandon the failed setup.',
        ],
    },
    REPOSITORY_PROVISIONING_IN_PROGRESS: {
        title: 'Repository creation is still running',
        description: 'A background provisioning job is actively creating this repository.',
        retryable: true,
        recommendedActions: ['Wait for the active creation step to finish before changing settings.'],
    },
    REPOSITORY_RECOVERY_REQUIRED: {
        title: 'Checking repository state before continuing',
        description: 'A repository matching this project may already exist on the Git provider. GodForge will verify and recover it safely rather than creating a duplicate.',
        retryable: true,
        recommendedActions: [
            'Select Verify & recover repository to attach the existing repository cleanly.',
            'Wait a moment and retry if the Git service was temporarily offline.',
        ],
    },
    REPOSITORY_ABANDON_NOT_ALLOWED: {
        title: 'Cannot abandon this repository setup',
        description: 'Only a failed, uncreated hosted repository setup can be abandoned safely.',
        retryable: false,
        recommendedActions: ['Refresh the repository view to inspect its current status.'],
    },
    REPOSITORY_RECOVERY_NOT_APPLICABLE: {
        title: 'Recovery not needed',
        description: 'This repository is no longer in a failed or recovery-required state.',
        retryable: false,
        recommendedActions: ['Refresh the repository view to continue working.'],
    },
    REPOSITORY_BINARY_FILE: {
        title: 'Binary file cannot be previewed as text',
        description: 'This file contains binary data and is not displayed in the text viewer.',
        retryable: false,
        recommendedActions: ['Inspect it via Asset Explorer, Asset Vault, or a local Git clone.'],
    },
    REPOSITORY_BLOB_TOO_LARGE: {
        title: 'File too large for inline preview',
        description: 'This file exceeds the safe inline text preview size limit.',
        retryable: false,
        recommendedActions: ['Clone the repository locally to view or edit large files.'],
    },
    REPOSITORY_TREE_TOO_LARGE: {
        title: 'Directory exceeds preview limit',
        description: 'This directory contains more entries than can be displayed safely in a single view.',
        retryable: false,
        recommendedActions: ['Browse a subdirectory or inspect the full repository locally.'],
    },
    REPOSITORY_PATH_INVALID: {
        title: 'Invalid file path',
        description: 'The requested file or directory path is invalid or outside the repository.',
        retryable: false,
        recommendedActions: ['Navigate back to the repository root directory.'],
    },
    REPOSITORY_REF_INVALID: {
        title: 'Invalid branch or commit reference',
        description: 'The selected branch name or commit SHA is not valid.',
        retryable: false,
        recommendedActions: ['Select an available branch from the branch selector.'],
    },
    REPOSITORY_SYNC_FAILED: {
        title: 'Could not synchronize repository',
        description: 'GodForge could not fetch data from the configured Git URL. Make sure the repository is publicly accessible over HTTPS and contains at least one branch.',
        retryable: true,
        recommendedActions: [
            'Verify the HTTPS repository URL is public and reachable, then retry.',
            'Confirm the repository is not empty and check the default branch name.',
        ],
    },
    JOB_RETRY_EXHAUSTED: {
        title: 'Background job stopped after retries',
        description: 'The background worker could not finish this operation after multiple attempts.',
        retryable: true,
        recommendedActions: ['Check that the Git service is reachable and retry the operation.'],
    },
    M2_OPERATION_INTERRUPTED: {
        title: 'Operation interrupted',
        description: 'The background operation was interrupted before completion.',
        retryable: true,
        recommendedActions: ['Retry the operation to verify state and continue safely.'],
    },
    WORKER_DELIVERY_FAILED: {
        title: 'Background delivery delayed',
        description: 'The background worker could not finish processing this task yet.',
        retryable: true,
        recommendedActions: ['Wait a moment for automatic recovery or retry the task.'],
    },
    ANALYSIS_INCOMPLETE: {
        title: 'Project analysis required first',
        description: 'Completed deterministic analysis for the selected commit is required before continuing.',
        retryable: false,
        recommendedActions: ['Run deterministic analysis for this revision first.'],
    },
    ANALYSIS_PROFILE_INVALID: {
        title: 'Invalid analysis profile',
        description: 'Select an active compatible analysis profile supported by this project.',
        retryable: false,
        recommendedActions: ['Choose a standard analysis profile and try again.'],
    },
    UNSUPPORTED_OUTPUT_LOCALE: {
        title: 'Unsupported output language',
        description: 'Choose either Vietnamese (vi-VN) or English (en-US) for generated output.',
        retryable: false,
        recommendedActions: ['Switch the output language to Vietnamese or English and retry.'],
    },
    REPORT_NOT_READY: {
        title: 'Report is still being generated',
        description: 'Your technical report is still processing in the background.',
        retryable: true,
        recommendedActions: ['Refresh status in a few seconds to download the finished report.'],
    },
    PROFILE_NOT_FOUND: {
        title: 'Profile not found',
        description: 'This user profile does not exist or is set to private.',
        retryable: false,
        recommendedActions: ['Check the username or return to your dashboard.'],
    },
    PROFILE_USERNAME_TAKEN: {
        title: 'Username already taken',
        description: 'Another GodForge member is already using this username.',
        retryable: false,
        recommendedActions: ['Try a different username.'],
    },
    PROFILE_USERNAME_RESERVED: {
        title: 'Reserved username',
        description: 'This username is reserved by GodForge.',
        retryable: false,
        recommendedActions: ['Choose a different username.'],
    },
    PROFILE_USERNAME_INVALID: {
        title: 'Invalid username format',
        description: 'Use 1–39 letters, numbers, or single hyphens starting and ending with a letter or number.',
        retryable: false,
        recommendedActions: ['Update the username format and try again.'],
    },
    PROFILE_USERNAME_IMMUTABLE: {
        title: 'Username already set',
        description: 'Your profile username has already been set and cannot be changed.',
        retryable: false,
        recommendedActions: ['Continue using your existing profile link.'],
    },
    PROFILE_SELF_FOLLOW_FORBIDDEN: {
        title: 'Cannot follow yourself',
        description: 'You cannot follow your own profile.',
        retryable: false,
        recommendedActions: ['Follow other studio teammates instead.'],
    },
    PROFILE_README_VERSION_CONFLICT: {
        title: 'README changed in another tab',
        description: 'A newer version of your profile README was saved elsewhere. Your current draft is preserved below.',
        retryable: true,
        recommendedActions: ['Copy your draft if needed, reload the latest version, and save again.'],
    },
    PROFILE_AVATAR_INVALID: {
        title: 'Avatar image could not be uploaded',
        description: 'Please upload a valid PNG, JPEG, WebP, or GIF image up to 2 MB.',
        retryable: false,
        recommendedActions: ['Choose a standard raster image (PNG, JPG, WebP, or GIF) under 2 MB.'],
    },
    PROFILE_PIN_INVALID: {
        title: 'Pinned selection is invalid',
        description: 'One or more selected pins are unavailable or exceed the maximum of 6 pinned items.',
        retryable: false,
        recommendedActions: ['Review your selected pins and try saving again.'],
    },
    PROFILE_YEAR_INVALID: {
        title: 'Selected year is out of range',
        description: 'Please choose an available year from your contribution history.',
        retryable: false,
        recommendedActions: ['Select Last 12 months or an available year button.'],
    },
};

const VI_CATALOG: ErrorCatalog = {
    GENERIC: {
        title: 'Không thể hoàn tất thao tác',
        description: 'Yêu cầu đã bị gián đoạn trước khi hoàn tất. Dữ liệu bạn đã nhập vẫn được giữ nguyên.',
        retryable: true,
        recommendedActions: ['Thử thực hiện lại sau giây lát.', 'Làm mới không gian làm việc nếu trạng thái chưa cập nhật.'],
    },
    NETWORK_UNAVAILABLE: {
        title: 'Không thể kết nối tới GodForge',
        description: 'Máy chủ không phản hồi. Hãy kiểm tra kết nối mạng hoặc xác nhận dịch vụ GodForge đang hoạt động.',
        retryable: true,
        recommendedActions: ['Kiểm tra kết nối mạng rồi thử lại.', 'Nếu chạy cục bộ, hãy kiểm tra dịch vụ API đang sẵn sàng.'],
    },
    UNAUTHORIZED: {
        title: 'Cần đăng nhập lại',
        description: 'Phiên làm việc của bạn đã hết hạn hoặc không còn hiệu lực.',
        retryable: false,
        recommendedActions: ['Đăng nhập lại để tiếp tục làm việc.'],
    },
    SECURITY_FORBIDDEN: {
        title: 'Không đủ quyền truy cập',
        description: 'Bạn không có quyền thực hiện thao tác này.',
        retryable: false,
        recommendedActions: ['Liên hệ Chủ sở hữu tổ chức hoặc dự án nếu bạn cần cấp thêm quyền.'],
    },
    REPOSITORY_PERMISSION_DENIED: {
        title: 'Cần quyền quản trị kho mã nguồn',
        description: 'Chỉ Chủ sở hữu dự án hoặc Người bảo trì mới có thể thiết lập, khôi phục hoặc quản lý kho mã nguồn.',
        retryable: false,
        recommendedActions: ['Nhờ Chủ sở hữu dự án hoặc Người bảo trì thực hiện thay đổi này.'],
    },
    NOT_FOUND: {
        title: 'Tài nguyên không khả dụng',
        description: 'Không tìm thấy không gian làm việc, dự án hoặc tài nguyên này, hoặc bạn không còn quyền truy cập.',
        retryable: false,
        recommendedActions: ['Quay lại danh sách tổ chức hoặc dự án để kiểm tra lại.'],
    },
    CONCURRENCY_CONFLICT: {
        title: 'Dữ liệu vừa thay đổi ở nơi khác',
        description: 'Nội dung này đã được cập nhật trong lúc bạn đang thao tác.',
        retryable: true,
        recommendedActions: ['Tải lại trạng thái mới nhất rồi thực hiện lại thao tác.'],
    },
    VALIDATION_ERROR: {
        title: 'Vui lòng kiểm tra thông tin đã nhập',
        description: 'Một hoặc nhiều trường thông tin chưa đúng định dạng yêu cầu.',
        retryable: false,
        recommendedActions: ['Kiểm tra lại các trường được đánh dấu rồi gửi lại.'],
    },
    AUTH_INVALID_CREDENTIALS: {
        title: 'Email hoặc mật khẩu không đúng',
        description: 'Không thể xác thực địa chỉ email hoặc mật khẩu bạn vừa nhập.',
        retryable: true,
        recommendedActions: ['Kiểm tra lại email và mật khẩu rồi thử lại.', 'Dùng chức năng đặt lại mật khẩu nếu bạn quên mật khẩu.'],
    },
    AUTH_EMAIL_EXISTS: {
        title: 'Email đã được đăng ký',
        description: 'Địa chỉ email này đã gắn với một tài khoản GodForge khác.',
        retryable: false,
        recommendedActions: ['Đăng nhập bằng tài khoản hiện có hoặc sử dụng một địa chỉ email khác.'],
    },
    AUTH_OTP_INVALID: {
        title: 'Mã xác thực không khớp',
        description: 'Mã OTP 6 chữ số không chính xác hoặc đã được sử dụng trước đó.',
        retryable: true,
        recommendedActions: ['Nhập lại mã từ email mới nhất hoặc yêu cầu gửi mã xác thực mới.'],
    },
    AUTH_OTP_EXPIRED: {
        title: 'Mã xác thực đã hết hạn',
        description: 'Mã OTP của bạn đã quá thời gian hiệu lực.',
        retryable: true,
        recommendedActions: ['Yêu cầu gửi mã xác thực mới để hoàn tất đăng ký.'],
    },
    AUTH_RATE_LIMITED: {
        title: 'Quá nhiều yêu cầu liên tiếp',
        description: 'Vui lòng đợi một lát trước khi tiếp tục thao tác.',
        retryable: true,
        recommendedActions: ['Chờ vài giây rồi thử lại.'],
    },
    AUTH_SESSION_LIMIT_REACHED: {
        title: 'Đã đạt giới hạn phiên đăng nhập',
        description: 'Tài khoản của bạn đang có tối đa số phiên hoạt động cùng lúc.',
        retryable: false,
        recommendedActions: ['Thu hồi bớt phiên cũ trong mục Bảo mật tài khoản rồi thử lại.'],
    },
    INVITE_INVALID_OR_EXPIRED: {
        title: 'Lời mời không còn hợp lệ',
        description: 'Liên kết lời mời đã hết hạn, bị thu hồi, hoặc không dành cho địa chỉ email hiện tại.',
        retryable: false,
        recommendedActions: ['Nhờ chủ sở hữu hoặc quản trị viên tổ chức gửi lại lời mời mới.'],
    },
    INVITE_ALREADY_PENDING: {
        title: 'Lời mời đang chờ xác nhận',
        description: 'Đã có một lời mời đang hoạt động được gửi tới địa chỉ email này.',
        retryable: false,
        recommendedActions: ['Kiểm tra danh sách lời mời đang chờ hoặc thu hồi lời mời cũ trước khi gửi lại.'],
    },
    LAST_OWNER_REQUIRED: {
        title: 'Cần giữ lại ít nhất một chủ sở hữu',
        description: 'Tổ chức hoặc dự án phải luôn có tối thiểu một chủ sở hữu đang hoạt động.',
        retryable: false,
        recommendedActions: ['Hãy chỉ định thêm chủ sở hữu khác trước khi thay đổi vai trò này.'],
    },
    MEMBERSHIP_NOT_FOUND: {
        title: 'Không tìm thấy thành viên',
        description: 'Quyền thành viên này không còn tồn tại hoặc đã bị gỡ bỏ.',
        retryable: false,
        recommendedActions: ['Làm mới danh sách thành viên để xem trạng thái mới nhất.'],
    },
    MEMBERSHIP_ALREADY_EXISTS: {
        title: 'Người dùng đã là thành viên',
        description: 'Tài khoản này đã có mặt trong không gian làm việc hiện tại.',
        retryable: false,
        recommendedActions: ['Cập nhật vai trò trực tiếp trong danh sách thành viên.'],
    },
    ORGANIZATION_SLUG_EXISTS: {
        title: 'Định danh (slug) đã được sử dụng',
        description: 'Đã có tổ chức hoặc dự án khác dùng địa chỉ định danh này.',
        retryable: false,
        recommendedActions: ['Chọn một định danh (slug) khác rồi thử lại.'],
    },
    ORGANIZATION_SLUG_RESERVED: {
        title: 'Định danh thuộc danh sách hệ thống',
        description: 'Tên định danh này được hệ thống bảo lưu và không thể sử dụng.',
        retryable: false,
        recommendedActions: ['Vui lòng chọn một tên định danh khác.'],
    },
    ORGANIZATION_QUOTA_EXCEEDED: {
        title: 'Đã đạt giới hạn tổ chức',
        description: 'Tài khoản của bạn đã đạt số lượng tổ chức tối đa cho phép.',
        retryable: false,
        recommendedActions: ['Sử dụng tổ chức hiện có hoặc lưu trữ bớt tổ chức không còn dùng.'],
    },
    ORGANIZATION_INVITATION_QUOTA_EXCEEDED: {
        title: 'Đã đạt giới hạn lời mời đang chờ',
        description: 'Tổ chức đã đạt số lượng lời mời chờ xác nhận tối đa.',
        retryable: false,
        recommendedActions: ['Thu hồi các lời mời không còn cần thiết trước khi mời thêm.'],
    },
    ORGANIZATION_NOT_ACTIVE: {
        title: 'Tổ chức không ở trạng thái hoạt động',
        description: 'Tổ chức này đang lưu trữ hoặc đang xóa nên không thể thay đổi.',
        retryable: false,
        recommendedActions: ['Khôi phục tổ chức hoặc chuyển sang một tổ chức đang hoạt động.'],
    },
    PROJECT_ARCHIVED: {
        title: 'Dự án đang ở trạng thái lưu trữ',
        description: 'Dự án đã lưu trữ chỉ cho phép xem cho tới khi được khôi phục.',
        retryable: false,
        recommendedActions: ['Khôi phục dự án trong phần Cài đặt dự án trước khi thao tác.'],
    },
    PROJECT_NOT_ACTIVE: {
        title: 'Dự án chưa sẵn sàng để thay đổi',
        description: 'Dự án hoặc tổ chức chủ quản hiện không ở trạng thái hoạt động.',
        retryable: false,
        recommendedActions: ['Kiểm tra lại trạng thái của tổ chức và dự án rồi thử lại.'],
    },
    SETTINGS_POLICY_RESTRICTED: {
        title: 'Bị giới hạn bởi chính sách',
        description: 'Tính năng này đang bị giới hạn bởi chính sách của nền tảng hoặc tổ chức.',
        retryable: false,
        recommendedActions: ['Kiểm tra chính sách tổ chức cùng chủ sở hữu.'],
    },
    IDEMPOTENCY_KEY_REUSED: {
        title: 'Phát hiện yêu cầu trùng lặp',
        description: 'Yêu cầu này đã được gửi trước đó với thông tin khác.',
        retryable: true,
        recommendedActions: ['Làm mới biểu mẫu và gửi lại thông tin mới nhất.'],
    },
    FORGEJO_NOT_CONFIGURED: {
        title: 'Dịch vụ lưu trữ Git nội bộ chưa được bật',
        description: 'Môi trường GodForge hiện tại chưa bật dịch vụ lưu trữ kho Git Forgejo nội bộ.',
        retryable: false,
        recommendedActions: [
            'Bạn có thể chọn "Kết nối kho mã nguồn có sẵn" bằng URL HTTPS.',
            'Hoặc bật cấu hình dịch vụ Forgejo trên máy chủ trước khi tạo kho nội bộ.',
        ],
    },
    FORGEJO_UNAVAILABLE: {
        title: 'Dịch vụ Git tạm thời không khả dụng',
        description: 'GodForge tạm thời chưa thể kết nối tới máy chủ lưu trữ Git để hoàn tất bước này. Dự án của bạn vẫn an toàn.',
        retryable: true,
        recommendedActions: [
            'Đợi vài giây rồi nhấn Thử lại.',
            'Bạn cũng có thể chỉnh sửa cấu hình kho hoặc chuyển sang kết nối kho mã nguồn bên ngoài.',
        ],
    },
    HOSTED_GIT_UNAVAILABLE: {
        title: 'Dịch vụ Git tạm thời không khả dụng',
        description: 'Máy chủ lưu trữ Git không phản hồi kịp thời. Dự án và cấu hình của bạn không bị mất.',
        retryable: true,
        recommendedActions: [
            'Thử lại khi dịch vụ Git hoạt động trở lại.',
            'Hoặc chuyển sang kết nối kho mã nguồn HTTPS bên ngoài.',
        ],
    },
    FORGEJO_SERVICE_ACCOUNT_INVALID: {
        title: 'Cấu hình dịch vụ lưu trữ Git cần kiểm tra',
        description: 'Tài khoản dịch vụ lưu trữ Git trên máy chủ chưa thể xác thực an toàn.',
        retryable: false,
        recommendedActions: [
            'Liên hệ quản trị viên để kiểm tra cấu hình dịch vụ Git.',
            'Trong lúc chờ, bạn vẫn có thể kết nối một kho Git HTTPS có sẵn.',
        ],
    },
    FORGEJO_PROVISIONER_UNAUTHORIZED: {
        title: 'Dịch vụ cấp tài khoản Git tự động cần kiểm tra',
        description: 'Thông tin xác thực của dịch vụ tạo tài khoản Git tự động chưa được máy chủ Git chấp nhận.',
        retryable: false,
        recommendedActions: ['Liên hệ quản trị viên để kiểm tra cấu hình dịch vụ cấp tài khoản Git.'],
    },
    FORGEJO_WEBHOOK_NOT_CONFIGURED: {
        title: 'Chưa cấu hình đồng bộ tự động (webhook)',
        description: 'Máy chủ chưa được cấu hình webhook để tự động đồng bộ khi có commit mới.',
        retryable: false,
        recommendedActions: ['Liên hệ quản trị viên để kiểm tra cấu hình webhook của dịch vụ Git.'],
    },
    FORGEJO_WEBHOOK_UNCONFIRMED: {
        title: 'Chưa xác nhận được webhook đồng bộ',
        description: 'Máy chủ Git chưa xác nhận thiết lập webhook tự động đồng bộ mã nguồn.',
        retryable: true,
        recommendedActions: ['Thử lại quá trình thiết lập hoặc làm mới trạng thái kho sau ít phút.'],
    },
    FORGEJO_RECONCILIATION_INCOMPLETE: {
        title: 'Đang tiếp tục đồng bộ quyền truy cập kho',
        description: 'Quyền truy cập trên máy chủ Git chưa thể xác nhận ngay và hệ thống sẽ tự động thử lại.',
        retryable: true,
        recommendedActions: ['Làm mới sau ít giây để xác nhận quyền truy cập đã đồng bộ xong.'],
    },
    FORGEJO_RESPONSE_INVALID: {
        title: 'Phản hồi không hợp lệ từ máy chủ Git',
        description: 'Máy chủ Git trả về dữ liệu ngoài dự kiến khi xử lý yêu cầu này.',
        retryable: true,
        recommendedActions: ['Thử thực hiện lại thao tác sau ít giây.'],
    },
    FORGEJO_RESPONSE_TOO_LARGE: {
        title: 'Dữ liệu vượt quá giới hạn an toàn',
        description: 'Phản hồi từ kho mã nguồn vượt quá giới hạn hiển thị an toàn của GodForge.',
        retryable: false,
        recommendedActions: ['Mở một thư mục nhỏ hơn hoặc kiểm tra trực tiếp bằng Git trên máy cá nhân.'],
    },
    FORGEJO_IDENTITY_CONFLICT: {
        title: 'Phát hiện xung đột danh tính Git',
        description: 'Tài khoản Git này đã gắn với một người dùng khác hoặc không thể xác minh quyền sở hữu an toàn.',
        retryable: false,
        recommendedActions: ['Thử tạo lại tài khoản Git tự động hoặc liên hệ quản trị viên để hỗ trợ.'],
    },
    FORGEJO_IDENTITY_INVALID: {
        title: 'Không thể xác minh tài khoản Git',
        description: 'Thông tin xác thực tài khoản Git không hợp lệ.',
        retryable: false,
        recommendedActions: ['Sử dụng tính năng tự động cấp tài khoản Git hoặc kiểm tra lại thông tin.'],
    },
    FORGEJO_IDENTITY_RETRY_EXHAUSTED: {
        title: 'Quá trình chuẩn bị tài khoản Git tạm dừng',
        description: 'Hệ thống đã thử khởi tạo tài khoản Git tự động nhiều lần nhưng máy chủ Git tạm thời chưa sẵn sàng.',
        retryable: true,
        recommendedActions: ['Nhấn "Thử chuẩn bị lại tài khoản Git" khi dịch vụ Git hoạt động lại.'],
    },
    GIT_IDENTITY_PROVISIONING_DISABLED: {
        title: 'Tự động cấp tài khoản Git chưa được bật',
        description: 'Máy chủ hiện tại chưa bật tính năng tự động khởi tạo tài khoản Git cá nhân.',
        retryable: false,
        recommendedActions: ['Bạn vẫn có thể xem mã nguồn trong GodForge hoặc kết nối kho HTTPS bên ngoài.'],
    },
    GIT_IDENTITY_NOT_READY: {
        title: 'Tài khoản Git của bạn đang được chuẩn bị',
        description: 'Hệ thống đang hoàn tất tài khoản Git cá nhân nên chưa thể thêm khóa SSH ngay lúc này.',
        retryable: true,
        recommendedActions: ['Đợi vài giây để quá trình tự động hoàn tất hoặc nhấn Thử lại.'],
    },
    GIT_SSH_KEY_INVALID: {
        title: 'Khóa công khai SSH không hợp lệ',
        description: 'Hãy dán khóa công khai OpenSSH hợp lệ bắt đầu bằng ssh-ed25519, ssh-rsa hoặc ecdsa-sha2.',
        retryable: false,
        recommendedActions: ['Sao chép toàn bộ nội dung tệp .pub (tuyệt đối không dán khóa bí mật) rồi thử lại.'],
    },
    GIT_SSH_KEY_DUPLICATE: {
        title: 'Khóa SSH đã tồn tại',
        description: 'Khóa công khai SSH này đã được đăng ký cho tài khoản Git của bạn.',
        retryable: false,
        recommendedActions: ['Bạn có thể dùng khóa hiện có để clone qua SSH, hoặc thêm một khóa khác.'],
    },
    GIT_SSH_KEY_NOT_FOUND: {
        title: 'Không tìm thấy khóa SSH',
        description: 'Khóa SSH này đã được xóa trước đó.',
        retryable: false,
        recommendedActions: ['Làm mới danh sách khóa SSH.'],
    },
    REPOSITORY_NOT_CONNECTED: {
        title: 'Chưa kết nối kho mã nguồn',
        description: 'Dự án này hiện chưa được cấu hình kho mã nguồn Git.',
        retryable: false,
        recommendedActions: ['Tạo kho mã nguồn riêng tư mới hoặc kết nối kho Git HTTPS có sẵn.'],
    },
    REPOSITORY_ALREADY_CONNECTED: {
        title: 'Kho mã nguồn đã được kết nối',
        description: 'Dự án này hiện đã có kho mã nguồn.',
        retryable: false,
        recommendedActions: ['Làm mới trang để mở kho mã nguồn hiện tại.'],
    },
    REPOSITORY_PROVIDER_INVALID: {
        title: 'Địa chỉ kho Git hoặc nhà cung cấp chưa được hỗ trợ',
        description: 'Kho liên kết ngoài yêu cầu địa chỉ HTTPS hợp lệ từ GitHub, GitLab, Bitbucket hoặc máy chủ Git HTTPS.',
        retryable: false,
        recommendedActions: ['Nhập đường dẫn HTTPS hợp lệ (ví dụ https://github.com/org/repo.git) rồi thử lại.'],
    },
    REPOSITORY_PROVISION_FAILED: {
        title: 'Chưa thể tạo kho mã nguồn',
        description: 'Quá trình tạo kho mã nguồn chưa hoàn tất. Dự án của bạn không bị ảnh hưởng và bạn có thể khôi phục ngay bên dưới.',
        retryable: true,
        recommendedActions: [
            'Thử tạo lại kho mã nguồn.',
            'Chỉnh sửa tên kho hoặc nhánh mặc định rồi thử lại.',
            'Chuyển sang kết nối kho mã nguồn bên ngoài hoặc hủy thiết lập lỗi.',
        ],
    },
    REPOSITORY_PROVISIONING_IN_PROGRESS: {
        title: 'Đang trong quá trình tạo kho mã nguồn',
        description: 'Tác vụ nền hiện vẫn đang khởi tạo kho mã nguồn cho dự án này.',
        retryable: true,
        recommendedActions: ['Vui lòng chờ tiến trình hiện tại hoàn tất trước khi thay đổi cấu hình.'],
    },
    REPOSITORY_RECOVERY_REQUIRED: {
        title: 'Đang kiểm tra trạng thái kho mã nguồn trước khi tiếp tục',
        description: 'Kho mã nguồn tương ứng với dự án này có thể đã được tạo trên máy chủ Git. Hệ thống sẽ xác minh và khôi phục an toàn để tránh tạo trùng lặp.',
        retryable: true,
        recommendedActions: [
            'Nhấn "Kiểm tra & khôi phục kho" để gắn lại kho hiện có một cách an toàn.',
            'Nếu dịch vụ Git đang gián đoạn, hãy đợi ít giây rồi thử lại.',
        ],
    },
    REPOSITORY_ABANDON_NOT_ALLOWED: {
        title: 'Không thể hủy thiết lập kho này',
        description: 'Chỉ có thể hủy thiết lập kho nội bộ đang ở trạng thái lỗi và chưa được tạo thành công.',
        retryable: false,
        recommendedActions: ['Làm mới trang để xem trạng thái mới nhất của kho mã nguồn.'],
    },
    REPOSITORY_RECOVERY_NOT_APPLICABLE: {
        title: 'Không cần khôi phục',
        description: 'Kho mã nguồn hiện không còn ở trạng thái lỗi hay chờ kiểm tra khôi phục.',
        retryable: false,
        recommendedActions: ['Làm mới trang để tiếp tục làm việc với kho mã nguồn.'],
    },
    REPOSITORY_BINARY_FILE: {
        title: 'Không thể xem tệp nhị phân dạng văn bản',
        description: 'Tệp này chứa dữ liệu nhị phân nên không hiển thị trực tiếp trong trình xem mã nguồn.',
        retryable: false,
        recommendedActions: ['Xem qua Khám phá tài nguyên, Kho bảo mật hoặc clone kho về máy.'],
    },
    REPOSITORY_BLOB_TOO_LARGE: {
        title: 'Tệp quá lớn để xem trực tiếp',
        description: 'Dung lượng tệp vượt quá giới hạn xem nhanh trên trình duyệt.',
        retryable: false,
        recommendedActions: ['Clone kho mã nguồn về máy để mở tệp lớn.'],
    },
    REPOSITORY_TREE_TOO_LARGE: {
        title: 'Thư mục có quá nhiều tệp',
        description: 'Số lượng mục trong thư mục vượt quá giới hạn hiển thị an toàn một lần.',
        retryable: false,
        recommendedActions: ['Mở thư mục con hoặc duyệt trực tiếp trên bản clone cục bộ.'],
    },
    REPOSITORY_PATH_INVALID: {
        title: 'Đường dẫn tệp không hợp lệ',
        description: 'Đường dẫn tệp hoặc thư mục được yêu cầu không hợp lệ.',
        retryable: false,
        recommendedActions: ['Quay về thư mục gốc của kho mã nguồn.'],
    },
    REPOSITORY_REF_INVALID: {
        title: 'Nhánh hoặc mã commit không hợp lệ',
        description: 'Tên nhánh hoặc mã commit được chọn không tồn tại hoặc sai định dạng.',
        retryable: false,
        recommendedActions: ['Chọn một nhánh hợp lệ trong danh sách nhánh.'],
    },
    REPOSITORY_SYNC_FAILED: {
        title: 'Không thể đồng bộ kho mã nguồn',
        description: 'GodForge chưa thể tải dữ liệu từ địa chỉ Git đã cung cấp. Hãy kiểm tra kho có công khai qua HTTPS và đã có ít nhất một nhánh.',
        retryable: true,
        recommendedActions: [
            'Kiểm tra đường dẫn HTTPS công khai và thử nhấn Đồng bộ lại.',
            'Đảm bảo kho mã nguồn không rỗng và có nhánh hợp lệ.',
        ],
    },
    JOB_RETRY_EXHAUSTED: {
        title: 'Tác vụ nền đã dừng sau nhiều lần thử',
        description: 'Hệ thống nền chưa thể hoàn tất tác vụ này sau khi đã thử lại tối đa số lần cho phép.',
        retryable: true,
        recommendedActions: ['Kiểm tra dịch vụ Git đã sẵn sàng rồi thử chạy lại thao tác.'],
    },
    M2_OPERATION_INTERRUPTED: {
        title: 'Thao tác nền bị gián đoạn',
        description: 'Tác vụ nền đã bị gián đoạn trước khi hoàn tất.',
        retryable: true,
        recommendedActions: ['Thử lại để hệ thống kiểm tra trạng thái và tiếp tục an toàn.'],
    },
    WORKER_DELIVERY_FAILED: {
        title: 'Tác vụ nền đang chậm trễ',
        description: 'Hệ thống nền chưa thể xử lý xong tác vụ này ngay lúc này.',
        retryable: true,
        recommendedActions: ['Đợi hệ thống tự khôi phục hoặc thử lại sau ít phút.'],
    },
    ANALYSIS_INCOMPLETE: {
        title: 'Cần chạy phân tích dự án trước',
        description: 'Cần hoàn tất phân tích xác định cho phiên bản được chọn trước khi tiếp tục.',
        retryable: false,
        recommendedActions: ['Chạy phân tích xác định cho phiên bản này trước.'],
    },
    ANALYSIS_PROFILE_INVALID: {
        title: 'Hồ sơ phân tích không hợp lệ',
        description: 'Vui lòng chọn một hồ sơ phân tích đang hoạt động và tương thích.',
        retryable: false,
        recommendedActions: ['Chọn hồ sơ phân tích hợp lệ rồi thử lại.'],
    },
    UNSUPPORTED_OUTPUT_LOCALE: {
        title: 'Ngôn ngữ đầu ra chưa được hỗ trợ',
        description: 'Vui lòng chọn Tiếng Việt (vi-VN) hoặc English (en-US) cho nội dung tạo ra.',
        retryable: false,
        recommendedActions: ['Chuyển ngôn ngữ đầu ra sang Tiếng Việt hoặc Tiếng Anh rồi thử lại.'],
    },
    REPORT_NOT_READY: {
        title: 'Báo cáo đang được khởi tạo',
        description: 'Báo cáo kỹ thuật đang được xử lý ở chế độ nền và chưa sẵn sàng tải xuống.',
        retryable: true,
        recommendedActions: ['Làm mới trạng thái sau vài giây để tải báo cáo hoàn chỉnh.'],
    },
    PROFILE_NOT_FOUND: {
        title: 'Không tìm thấy hồ sơ',
        description: 'Hồ sơ người dùng này không tồn tại hoặc đang để ở chế độ riêng tư.',
        retryable: false,
        recommendedActions: ['Kiểm tra lại tên người dùng hoặc quay về bảng điều khiển.'],
    },
    PROFILE_USERNAME_TAKEN: {
        title: 'Tên người dùng đã được sử dụng',
        description: 'Đã có thành viên khác sử dụng tên hồ sơ này.',
        retryable: false,
        recommendedActions: ['Vui lòng chọn một tên người dùng khác.'],
    },
    PROFILE_USERNAME_RESERVED: {
        title: 'Tên người dùng thuộc danh sách hệ thống',
        description: 'Tên này được hệ thống bảo lưu và không thể đăng ký.',
        retryable: false,
        recommendedActions: ['Vui lòng chọn một tên khác.'],
    },
    PROFILE_USERNAME_INVALID: {
        title: 'Tên người dùng chưa hợp lệ',
        description: 'Chỉ dùng 1–39 chữ cái, chữ số hoặc dấu gạch ngang (bắt đầu và kết thúc bằng chữ hoặc số).',
        retryable: false,
        recommendedActions: ['Kiểm tra lại định dạng rồi thử lại.'],
    },
    PROFILE_USERNAME_IMMUTABLE: {
        title: 'Tên người dùng đã được cố định',
        description: 'Bạn đã đặt tên người dùng hồ sơ trước đó và không thể đổi lại.',
        retryable: false,
        recommendedActions: ['Tiếp tục sử dụng đường dẫn hồ sơ hiện tại của bạn.'],
    },
    PROFILE_SELF_FOLLOW_FORBIDDEN: {
        title: 'Không thể tự theo dõi chính mình',
        description: 'Bạn không thể theo dõi hồ sơ của chính mình.',
        retryable: false,
        recommendedActions: ['Hãy theo dõi hồ sơ của các thành viên khác trong nhóm.'],
    },
    PROFILE_README_VERSION_CONFLICT: {
        title: 'README vừa được cập nhật ở nơi khác',
        description: 'Một phiên bản mới hơn của README hồ sơ đã được lưu ở tab khác. Bản nháp của bạn vẫn đang được giữ nguyên.',
        retryable: true,
        recommendedActions: ['Sao chép lại nội dung cần giữ, tải phiên bản mới nhất rồi lưu lại.'],
    },
    PROFILE_AVATAR_INVALID: {
        title: 'Ảnh đại diện không hợp lệ',
        description: 'Vui lòng chọn tệp ảnh PNG, JPEG, WebP hoặc GIF hợp lệ có dung lượng tối đa 2 MB.',
        retryable: false,
        recommendedActions: ['Chọn một ảnh PNG, JPG, WebP hoặc GIF nhỏ hơn 2 MB rồi thử lại.'],
    },
    PROFILE_PIN_INVALID: {
        title: 'Danh sách ghim chưa hợp lệ',
        description: 'Một hoặc nhiều mục đã chọn không khả dụng hoặc vượt quá giới hạn 6 mục ghim.',
        retryable: false,
        recommendedActions: ['Kiểm tra lại các mục đã chọn rồi lưu lại.'],
    },
    PROFILE_YEAR_INVALID: {
        title: 'Năm được chọn không hợp lệ',
        description: 'Vui lòng chọn một năm có trong lịch sử đóng góp của hồ sơ.',
        retryable: false,
        recommendedActions: ['Chọn 12 tháng gần đây hoặc một năm hợp lệ trên thanh chọn năm.'],
    },
};

const CODE_ALIASES: Record<string, string> = {
    PROVIDER_UNAVAILABLE: 'HOSTED_GIT_UNAVAILABLE',
    REPOSITORY_PROVIDER_NOT_FOUND: 'FORGEJO_UNAVAILABLE',
    PROJECT_NOT_FOUND: 'NOT_FOUND',
    ORGANIZATION_NOT_FOUND: 'NOT_FOUND',
    JOB_NOT_FOUND: 'NOT_FOUND',
    ADVISORY_NOT_FOUND: 'NOT_FOUND',
    PROJECT_NAME_EXISTS: 'ORGANIZATION_SLUG_EXISTS',
    PROJECT_SLUG_EXISTS: 'ORGANIZATION_SLUG_EXISTS',
    FORBIDDEN: 'SECURITY_FORBIDDEN',
    AUTH_TOKEN_EXPIRED: 'UNAUTHORIZED',
    AUTH_TOKEN_REVOKED: 'UNAUTHORIZED',
    AUTH_SESSION_EXPIRED: 'UNAUTHORIZED',
    REPOSITORY_PROVISION_OBSOLETE: 'CONCURRENCY_CONFLICT',
};

function catalogFor(locale: ErrorLocale): ErrorCatalog {
    return locale === 'vi-VN' ? VI_CATALOG : EN_CATALOG;
}

function lookupEntry(code?: string | null, status?: number, locale: ErrorLocale = activeLocale()): ErrorCopyEntry {
    const catalog = catalogFor(locale);
    if (code) {
        const normalized = code.trim().toUpperCase();
        const canonical = CODE_ALIASES[normalized] ?? normalized;
        if (catalog[canonical]) {
            return catalog[canonical];
        }
    }

    if (status === 401) return catalog.UNAUTHORIZED;
    if (status === 403) return catalog.SECURITY_FORBIDDEN;
    if (status === 404) return catalog.NOT_FOUND;
    if (status === 409) return catalog.CONCURRENCY_CONFLICT;
    if (status === 429) return catalog.AUTH_RATE_LIMITED;
    if (status === 400 || status === 422) return catalog.VALIDATION_ERROR;
    if (status === 502 || status === 503 || status === 504) return catalog.HOSTED_GIT_UNAVAILABLE;
    if (status === undefined) return catalog.NETWORK_UNAVAILABLE;
    return catalog.GENERIC;
}

export function extractErrorReferenceId(cause: unknown): string | undefined {
    if (axios.isAxiosError<{ error?: { correlationId?: string } }>(cause)) {
        const id = cause.response?.data?.error?.correlationId;
        if (typeof id === 'string' && id.trim().length > 0 && id.trim().length <= 80) {
            return id.trim();
        }
    }
    return undefined;
}

export function extractFieldErrors(cause: unknown): Record<string, string> | undefined {
    if (!axios.isAxiosError<{ error?: { details?: unknown } }>(cause)) return undefined;
    const details = cause.response?.data?.error?.details;
    if (!details || typeof details !== 'object' || Array.isArray(details)) return undefined;
    const result: Record<string, string> = {};
    for (const [key, value] of Object.entries(details as Record<string, unknown>)) {
        if (typeof value === 'string' && value.trim()) {
            result[key] = value.trim();
        } else if (Array.isArray(value) && typeof value[0] === 'string' && value[0].trim()) {
            result[key] = value[0].trim();
        }
    }
    return Object.keys(result).length > 0 ? result : undefined;
}

export function resolveErrorCode(
    code?: string | null,
    status?: number,
    referenceId?: string,
    locale: ErrorLocale = activeLocale(),
): UserFacingError {
    const entry = lookupEntry(code, status, locale);
    return {
        code: code ?? undefined,
        title: entry.title,
        description: entry.description,
        retryable: entry.retryable,
        recommendedActions: [...entry.recommendedActions],
        referenceId,
    };
}

export function resolveUserFacingError(cause: unknown, locale: ErrorLocale = activeLocale()): UserFacingError {
    if (typeof cause === 'string') {
        return resolveErrorCode(cause, 500, undefined, locale);
    }

    if (axios.isAxiosError<{ error?: { code?: string; correlationId?: string; details?: unknown } }>(cause)) {
        const status = cause.response?.status;
        const code = cause.response?.data?.error?.code;
        const referenceId = extractErrorReferenceId(cause);
        const fieldErrors = extractFieldErrors(cause);
        const entry = lookupEntry(code, status, locale);
        return {
            code: code ?? undefined,
            title: entry.title,
            description: entry.description,
            retryable: entry.retryable,
            recommendedActions: [...entry.recommendedActions],
            fieldErrors,
            referenceId,
        };
    }

    if (cause instanceof Error && cause.name === 'WorkspaceUnavailable') {
        return resolveErrorCode('NOT_FOUND', 404, undefined, locale);
    }

    return resolveErrorCode(undefined, undefined, undefined, locale);
}

export function formatUserFacingErrorSummary(causeOrCode: unknown, locale: ErrorLocale = activeLocale()): string {
    const resolved = resolveUserFacingError(causeOrCode, locale);
    return resolved.description;
}
