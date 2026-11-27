import { i18n as messageCatalog } from '@/i18n';
import { formatUserFacingErrorSummary } from '@/i18n/errors';
import axios from 'axios';
import { onScopeDispose, ref, shallowRef } from 'vue';

// Clear old tenant data immediately; only the latest request may publish a result.
export function useResource<T>(
    fetcher: () => Promise<T>,
    onSuccess?: (result: T) => void
) {
    const data = shallowRef<T>();
    const loading = ref(false);
    const error = ref('');
    let generation = 0;
    let disposed = false;
    function reset() {
        generation++;
        data.value = undefined;
        loading.value = false;
        error.value = '';
    }
    async function load() {
        const current = ++generation;
        data.value = undefined;
        error.value = '';
        loading.value = true;
        try {
            const result = await fetcher();
            if (!disposed && current === generation) {
                data.value = result;
                onSuccess?.(result);
            }
        } catch (cause) {
            if (!disposed && current === generation) error.value = workspaceError(cause);
        } finally {
            if (!disposed && current === generation) loading.value = false;
        }
    }
    onScopeDispose(() => {
        disposed = true;
        generation++;
    });
    return { data, loading, error, load, reset };
}

export const ORGANIZATION_MAX_NAME_LENGTH = 160;
export const PROJECT_MAX_NAME_LENGTH = 80;
export const WORKSPACE_MAX_SLUG_LENGTH = 80;
export const SLUG_PATTERN = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;

export function isValidOrganizationName(value: string): boolean {
    const trimmed = value.trim();
    return trimmed.length >= 1 && trimmed.length <= ORGANIZATION_MAX_NAME_LENGTH;
}

export function isValidProjectName(value: string): boolean {
    const trimmed = value.trim();
    return trimmed.length >= 1 && trimmed.length <= PROJECT_MAX_NAME_LENGTH;
}

export function isValidWorkspaceSlug(value: string): boolean {
    const trimmed = value.trim();
    return (
        trimmed.length >= 1 &&
        trimmed.length <= WORKSPACE_MAX_SLUG_LENGTH &&
        SLUG_PATTERN.test(trimmed)
    );
}

export function validateOrganizationFields(name: string, slug: string): string {
    if (!isValidOrganizationName(name)) {
        return `Organization name must be between 1 and ${ORGANIZATION_MAX_NAME_LENGTH} characters.`;
    }
    if (!isValidWorkspaceSlug(slug)) {
        return `Slug must be 1–${WORKSPACE_MAX_SLUG_LENGTH} characters using lowercase letters, numbers, and single hyphens.`;
    }
    return '';
}

export class WorkspaceUnavailable extends Error {
    constructor(message?: string) {
        super(message);
        this.name = 'WorkspaceUnavailable';
    }
}

export const workspaceRevision = ref(0);

export function notifyWorkspaceChanged() {
    workspaceRevision.value++;
}

let pendingInvitationToken = '';

export function captureInvitationToken(token: unknown) {
    if (typeof token === 'string' && token.trim()) {
        pendingInvitationToken = token.trim();
    }
}

export function getPendingInvitationToken(): string {
    return pendingInvitationToken;
}

export function clearPendingInvitationToken() {
    pendingInvitationToken = '';
}

export function extractErrorCode(cause: unknown): string | undefined {
    if (axios.isAxiosError<{ error?: { code?: string } }>(cause)) {
        return cause.response?.data?.error?.code;
    }
    return undefined;
}

export function extractStatus(cause: unknown): number | undefined {
    if (axios.isAxiosError(cause)) {
        return cause.response?.status;
    }
    return undefined;
}

export function workspaceError(cause: unknown): string {
    if (cause instanceof WorkspaceUnavailable) {
        return messageCatalog.global.t('feedback.thisWorkspaceIsUnavailableOrYouNo');
    }
    return formatUserFacingErrorSummary(cause);
}

export function canCreateProject(role: string, status: string) {
    return status === 'active' && ['organizationOwner', 'organizationAdmin'].includes(role);
}

export function canManageOrganization(role: string, status: string) {
    return status === 'active' && ['organizationOwner', 'organizationAdmin'].includes(role);
}

export function canInviteMembers(role: string, status: string) {
    return status === 'active' && ['organizationOwner', 'organizationAdmin'].includes(role);
}

export function canInviteAdmin(role: string, status: string) {
    return status === 'active' && role === 'organizationOwner';
}

export function canTransferOrganizationOwnership(role: string, status: string) {
    return status === 'active' && role === 'organizationOwner';
}

export function canDeleteOrganization(role: string, status: string) {
    return status === 'active' && role === 'organizationOwner';
}

export function canManageMember(actorRole: string, orgStatus: string, targetRole: string) {
    if (orgStatus !== 'active') return false;
    if (actorRole === 'organizationOwner') return true;
    if (actorRole === 'organizationAdmin') {
        return targetRole === 'organizationMember';
    }
    return false;
}
