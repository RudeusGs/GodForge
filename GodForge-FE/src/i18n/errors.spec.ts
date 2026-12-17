import { AxiosError } from 'axios';
import { afterEach, describe, expect, it } from 'vitest';
import { setAppLocale } from './index';
import { resolveErrorCode, resolveUserFacingError } from './errors';
import { formatJobTypeLabel, formatStatusLabel } from './labels';

function makeApiError(status: number, code: string, correlationId = 'corr-1234567890') {
    return new AxiosError(
        'Request failed',
        undefined,
        undefined,
        undefined,
        {
            status,
            statusText: 'Error',
            headers: {},
            config: {} as never,
            data: { error: { code, message: `RAW_INTERNAL_MSG_${code}`, correlationId } },
        },
    );
}

afterEach(() => {
    setAppLocale('en-US');
});

describe('Centralized bilingual error resolution & labels', () => {
    const keyCodes = [
        'FORGEJO_NOT_CONFIGURED',
        'FORGEJO_UNAVAILABLE',
        'HOSTED_GIT_UNAVAILABLE',
        'FORGEJO_IDENTITY_CONFLICT',
        'FORGEJO_IDENTITY_RETRY_EXHAUSTED',
        'GIT_IDENTITY_NOT_READY',
        'GIT_SSH_KEY_INVALID',
        'GIT_SSH_KEY_DUPLICATE',
        'REPOSITORY_PROVISION_FAILED',
        'REPOSITORY_PROVISIONING_IN_PROGRESS',
        'REPOSITORY_RECOVERY_REQUIRED',
        'REPOSITORY_ABANDON_NOT_ALLOWED',
        'REPOSITORY_ALREADY_CONNECTED',
        'REPOSITORY_PERMISSION_DENIED',
        'CONCURRENCY_CONFLICT',
        'UNSUPPORTED_OUTPUT_LOCALE',
        'WORK_ITEM_ACCEPTANCE_REQUIRED',
        'WORK_ITEM_ACCEPTANCE_BLOCKED',
        'WORK_ITEM_SELF_ACCEPTANCE_FORBIDDEN',
        'WORK_ITEM_DEPENDENCY_CYCLE',
        'WORK_ITEM_IMMUTABLE_STATE',
        'PULL_REQUEST_MERGE_BLOCKED',
        'PULL_REQUEST_SELF_APPROVAL_FORBIDDEN',
        'PULL_REQUEST_HEAD_MISMATCH',
        'ASSET_QUARANTINED',
        'ASSET_PERMISSION_DENIED',
        'AUTH_ACCOUNT_LOCKED',
        'PROJECT_NAME_EXISTS',
    ];

    it('resolves all key error codes in English and Vietnamese without exposing raw codes', () => {
        for (const locale of ['en-US', 'vi-VN'] as const) {
            setAppLocale(locale);
            for (const code of keyCodes) {
                const err = resolveUserFacingError(makeApiError(409, code));
                expect(err.title.length).toBeGreaterThan(3);
                expect(err.description.length).toBeGreaterThan(8);
                expect(err.recommendedActions.length).toBeGreaterThan(0);
                expect(err.title).not.toContain(code);
                expect(err.description).not.toContain(code);
                expect(err.description).not.toContain('RAW_INTERNAL_MSG_');
                expect(err.referenceId).toBe('corr-1234567890');
            }
        }
    });

    it('never exposes unknown backend codes or raw exception messages', () => {
        const unknownCode = 'INTERNAL_SQL_EXPLOSION_999';
        setAppLocale('vi-VN');
        const vi = resolveErrorCode(unknownCode, 500);
        expect(vi.title).not.toContain(unknownCode);
        expect(vi.description).not.toContain(unknownCode);
        expect(vi.title).toContain('Không thể');

        setAppLocale('en-US');
        const en = resolveErrorCode(unknownCode, 500);
        expect(en.title).not.toContain(unknownCode);
        expect(en.description).not.toContain(unknownCode);
    });

    it('updates resolved error copy dynamically when switching EN <-> VI', () => {
        setAppLocale('en-US');
        const en = resolveErrorCode('REPOSITORY_RECOVERY_REQUIRED', 409);
        setAppLocale('vi-VN');
        const vi = resolveErrorCode('REPOSITORY_RECOVERY_REQUIRED', 409);

        expect(en.title).toContain('Checking repository state');
        expect(vi.title).toContain('Đang kiểm tra trạng thái kho mã nguồn');
    });

    it('localizes all repository, identity, and job status/type enums in both languages', () => {
        const statuses = [
            'ProvisioningPending',
            'Provisioning',
            'ProvisioningFailed',
            'RecoveryRequired',
            'Ready',
            'NotProvisioned',
            'DeadLettered',
        ];
        const jobTypes = [
            'ProvisionHostedRepository',
            'ReconcileHostedRepository',
            'ProvisionForgejoIdentity',
            'FetchRepository',
            'AnalyzeProject',
            'GenerateReport',
        ];

        for (const locale of ['en-US', 'vi-VN'] as const) {
            setAppLocale(locale);
            for (const status of statuses) {
                const label = formatStatusLabel(status);
                expect(label.length).toBeGreaterThan(0);
                if (status !== 'Ready' || locale === 'vi-VN') {
                    expect(label).not.toBe(status);
                }
            }
            for (const jobType of jobTypes) {
                const label = formatJobTypeLabel(jobType);
                expect(label).not.toBe(jobType);
            }
        }
    });
});
