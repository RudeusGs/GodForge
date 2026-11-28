import { i18n } from './index';

function lookup(prefix: string, raw?: string | null): string {
    if (!raw) return '—';
    const key = `${prefix}.${raw}`;
    if (i18n.global.te(key)) {
        return i18n.global.t(key);
    }
    return raw;
}

const STATUS_KEY_MAP: Record<string, string> = {
    active: 'active',
    archived: 'archived',
    deleting: 'deleting',
    suspended: 'suspended',
    removed: 'removed',
    ready: 'ready',
    pending: 'pending',
    notprovisioned: 'notProvisioned',
    unconfigured: 'unconfigured',
    configured: 'configured',
    cloning: 'cloning',
    provisioningpending: 'provisioningPending',
    provisioning: 'provisioning',
    provisioningfailed: 'provisioningFailed',
    recoveryrequired: 'recoveryRequired',
    conflict: 'conflict',
    error: 'failed',
    disabled: 'disabled',
    queued: 'queued',
    running: 'running',
    processing: 'processing',
    retrying: 'retrying',
    completed: 'completed',
    succeeded: 'succeeded',
    failed: 'failed',
    deadlettered: 'deadLettered',
    cancelled: 'cancelled',
    canceled: 'cancelled',
    timeout: 'timeout',
    timedout: 'timeout',
    degraded: 'degraded',
    valid: 'valid',
    warning: 'warning',
    invalid: 'invalid',
    suspicious: 'suspicious',
    open: 'open',
    in_progress: 'inProgress',
    inprogress: 'inProgress',
    resolved: 'resolved',
    ignored: 'ignored',
    false_positive: 'falsePositive',
    falsepositive: 'falsePositive',
    reopened: 'reopened',
    clean: 'clean',
    quarantined: 'quarantined',
    accepted: 'accepted',
    revoked: 'revoked',
    expired: 'expired',
    allowed: 'allowed',
    denied: 'denied',
    ok: 'ok',
    missing: 'missing',
    incremental: 'incremental',
    full: 'full',
};

const JOB_TYPE_MAP: Record<string, string> = {
    provisionhostedrepository: 'provisionHostedRepository',
    reconcilehostedrepository: 'reconcileHostedRepository',
    provisionforgejoidentity: 'provisionForgejoIdentity',
    clonerepository: 'cloneRepository',
    fetchrepository: 'fetchRepository',
    inventoryrepository: 'inventoryRepository',
    parseproject: 'parseProject',
    analyzeproject: 'analyzeProject',
    buildaicontext: 'buildAiContext',
    runaianalysis: 'runAiAnalysis',
    finalizeanalysis: 'finalizeAnalysis',
    diffscene: 'diffScene',
    generatepreview: 'generatePreview',
    notificationdispatch: 'notificationDispatch',
    generatereport: 'generateReport',
};

export function formatRoleLabel(role?: string | null): string {
    return lookup('common.roles', role);
}

export function formatStatusLabel(status?: string | null): string {
    if (!status) return '—';
    const normalized = status.toLowerCase().replace(/[\s_-]+/g, '');
    const mapped = STATUS_KEY_MAP[normalized] ?? STATUS_KEY_MAP[status.toLowerCase()];
    if (mapped) {
        return lookup('common.status', mapped);
    }
    return lookup('common.status', 'pending');
}

export function formatJobTypeLabel(jobType?: string | null): string {
    if (!jobType) return '—';
    const normalized = jobType.toLowerCase().replace(/[\s_-]+/g, '');
    const mapped = JOB_TYPE_MAP[normalized];
    if (mapped) {
        return lookup('common.jobTypes', mapped);
    }
    return lookup('common.jobTypes', 'backgroundTask');
}

export function formatSeverityLabel(severity?: string | null): string {
    if (!severity) return '—';
    return lookup('common.severity', severity.toLowerCase());
}

export function formatVisibilityLabel(visibility?: string | null): string {
    if (!visibility) return '—';
    return lookup('common.visibility', visibility.toLowerCase());
}

export function formatEntityTypeLabel(entityType?: string | null): string {
    if (!entityType) return '—';
    return lookup('common.entityTypes', entityType.toLowerCase());
}
