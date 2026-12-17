import { onScopeDispose, ref } from 'vue';
import { repositoryApi } from '@/api/repository/repository.api';
import { subscribeWorkspaceEvents } from '@/features/realtime/workspaceRealtime';
import { workspaceError } from '@/features/workspace/workspaceState';
import { resolveErrorCode } from '@/i18n/errors';
import { formatStatusLabel } from '@/i18n/labels';

export type JobTerminalStatus = 'Completed' | 'Failed' | 'Timeout' | 'DeadLettered' | 'Cancelled';

/**
 * Monitors exactly ONE background job.
 *
 * Lifecycle guarantees:
 * - The monitor tracks the EXACT job id it was given. A job is never "assumed" to be
 *   the most recent one; a stale poll for a superseded job is discarded.
 * - `jobId` is cleared only AFTER the completion callback settles, so a consumer that
 *   reacts to completion still observes the job id it was waiting for.
 * - Tracking a second job while one is in flight REPLACES the first one explicitly and
 *   reports the superseded job through the `superseded` callback, so the caller can
 *   stop showing a "running" notice for a job nobody is watching anymore.
 * - The monitor is disposed with the surrounding scope; no timer survives unmount.
 */
export function useJobMonitor() {
    const jobId = ref('');
    const jobStatus = ref<string>('');
    let timer: ReturnType<typeof setTimeout> | undefined;
    let unsubscribeRealtime: (() => void) | undefined;
    let disposed = false;

    function clearTimer() {
        if (timer) {
            clearTimeout(timer);
            timer = undefined;
        }
    }

    function clearRealtime() {
        if (unsubscribeRealtime) {
            unsubscribeRealtime();
            unsubscribeRealtime = undefined;
        }
    }

    onScopeDispose(() => {
        disposed = true;
        clearTimer();
        clearRealtime();
        jobId.value = '';
        jobStatus.value = '';
    });

    function track(
        projectId: string,
        id: string,
        complete: (status: JobTerminalStatus) => Promise<void> | void,
        failed: (message: string) => void,
        superseded?: () => void,
    ) {
        if (disposed) return;
        if (!id) {
            failed(workspaceError(new Error('The server did not return a job identifier.')));
            return;
        }
        // A second job supersedes the first: stop watching it and tell the caller.
        if (jobId.value && jobId.value !== id) {
            clearTimer();
            clearRealtime();
            superseded?.();
        }
        clearTimer();
        clearRealtime();
        jobId.value = id;
        jobStatus.value = 'Running';
        let interruptions = 0;
        let inFlight = false;

        async function poll() {
            if (disposed || inFlight) return;
            inFlight = true;
            try {
                const { data } = await repositoryApi.operation(projectId, id);
                // The job may have been superseded while the request was in flight.
                if (disposed || jobId.value !== id) return;
                interruptions = 0;
                jobStatus.value = data.status;
                if (data.status === 'Completed') {
                    clearRealtime();
                    // Keep `jobId` populated while the completion handler runs so the
                    // handler can still reference the job it was told about.
                    await complete('Completed');
                    if (!disposed && jobId.value === id) {
                        jobId.value = '';
                        jobStatus.value = '';
                    }
                    return;
                }
                if (['Failed', 'Timeout', 'DeadLettered', 'Cancelled'].includes(data.status)) {
                    clearRealtime();
                    failed(data.errorCode ? resolveErrorCode(data.errorCode).title : formatStatusLabel(data.status));
                    if (!disposed && jobId.value === id) {
                        jobId.value = '';
                        jobStatus.value = '';
                    }
                    return;
                }
            } catch (cause) {
                if (disposed || jobId.value !== id) return;
                if (++interruptions >= 3) {
                    clearRealtime();
                    failed(workspaceError(cause));
                    if (!disposed && jobId.value === id) {
                        jobId.value = '';
                        jobStatus.value = '';
                    }
                    return;
                }
            } finally {
                inFlight = false;
            }
            if (!disposed && jobId.value === id) timer = setTimeout(poll, 2500);
        }

        unsubscribeRealtime = subscribeWorkspaceEvents(event => {
            if (disposed || jobId.value !== id) return;
            if (event.eventType !== 'job.updated' && event.eventType !== 'analysis.completed' && event.eventType !== 'report.updated') return;
            if (event.jobId && event.jobId.toLowerCase() !== id.toLowerCase()) return;
            if (event.projectId && event.projectId.toLowerCase() !== projectId.toLowerCase()) return;
            clearTimer();
            void poll();
        });

        timer = setTimeout(poll, 2500);
    }

    return { jobId, jobStatus, track };
}
