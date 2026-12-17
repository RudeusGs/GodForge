import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { onScopeDispose, ref, type Ref } from 'vue';
import { inMemoryAccessToken } from '@/api/auth/authSession';

export type WorkspaceRealtimeEventType =
    | 'job.updated'
    | 'repository.updated'
    | 'analysis.completed'
    | 'report.updated'
    | 'finding.updated'
    | 'asset.updated'
    | 'git-identity.updated'
    | 'notification.created'
    | 'discussion.updated'
    | 'pull_request.updated'
    | 'work_item.updated';

export interface WorkspaceRealtimeEvent {
    eventType: WorkspaceRealtimeEventType | string;
    projectId?: string | null;
    userId?: string | null;
    jobId?: string | null;
    status?: string | null;
    progress?: number | null;
    stage?: string | null;
    errorCode?: string | null;
    timestamp?: string | null;
}

type EventListener = (event: WorkspaceRealtimeEvent) => void;

const listeners = new Set<EventListener>();
export const realtimeConnected = ref(false);

let connection: HubConnection | null = null;
let startPromise: Promise<void> | null = null;
let activeProjectId: string | null = null;
let joinedProjectId: string | null = null;

function resolveHubUrl(): string {
    const raw = (import.meta.env.VITE_API_BASE_URL || '/api/v1').trim();
    if (/^https?:\/\//i.test(raw)) {
        try {
            const parsed = new URL(raw);
            return `${parsed.origin}/hubs/workspace`;
        } catch {
            return '/hubs/workspace';
        }
    }
    return '/hubs/workspace';
}

function dispatch(event: WorkspaceRealtimeEvent) {
    for (const listener of Array.from(listeners)) {
        try {
            listener(event);
        } catch {
            // Isolate individual view subscribers so one error never breaks other live views.
        }
    }
}

let syncQueue: Promise<void> = Promise.resolve();
let connectionEpoch = 0;

function syncProjectGroup(): Promise<void> {
    const run = async () => {
        const hub = connection;
        if (!hub || hub.state !== HubConnectionState.Connected) return;
        const target = activeProjectId;
        if (joinedProjectId && joinedProjectId !== target) {
            const previous = joinedProjectId;
            joinedProjectId = null;
            try {
                await hub.invoke('LeaveProject', previous);
            } catch {
                // Ignore transient leave errors.
            }
        }
        if (hub !== connection || hub.state !== HubConnectionState.Connected) return;
        const currentTarget = activeProjectId;
        if (currentTarget && joinedProjectId !== currentTarget) {
            try {
                await hub.invoke('JoinProject', currentTarget);
                if (hub === connection && activeProjectId === currentTarget) {
                    joinedProjectId = currentTarget;
                } else if (hub === connection && hub.state === HubConnectionState.Connected) {
                    await hub.invoke('LeaveProject', currentTarget).catch(() => {});
                }
            } catch {
                // Authorization or transient disconnect; server state remains re-fetchable via REST.
            }
        }
    };
    syncQueue = syncQueue.then(run, run);
    return syncQueue;
}

function ensureConnection(): HubConnection {
    if (connection) return connection;
    const hub = new HubConnectionBuilder()
        .withUrl(resolveHubUrl(), {
            accessTokenFactory: () => inMemoryAccessToken.value || '',
        })
        .withAutomaticReconnect([0, 1500, 3000, 5000, 10000])
        .configureLogging(LogLevel.Warning)
        .build();

    hub.on('workspaceEvent', (payload: WorkspaceRealtimeEvent) => {
        if (!payload || typeof payload.eventType !== 'string') return;
        dispatch(payload);
    });

    hub.onreconnected(() => {
        realtimeConnected.value = true;
        joinedProjectId = null;
        void syncProjectGroup();
    });

    hub.onreconnecting(() => {
        realtimeConnected.value = false;
    });

    hub.onclose(() => {
        realtimeConnected.value = false;
        joinedProjectId = null;
    });

    connection = hub;
    return hub;
}

export async function connectWorkspaceRealtime(): Promise<void> {
    if (typeof window === 'undefined' || import.meta.env.MODE === 'test') return;
    if (!inMemoryAccessToken.value) return;

    const hub = ensureConnection();
    if (hub.state === HubConnectionState.Connected) {
        realtimeConnected.value = true;
        await syncProjectGroup();
        return;
    }
    if (startPromise) return startPromise;

    const myEpoch = ++connectionEpoch;
    startPromise = hub
        .start()
        .then(async () => {
            if (myEpoch !== connectionEpoch || connection !== hub) {
                await hub.stop().catch(() => {});
                return;
            }
            realtimeConnected.value = true;
            await syncProjectGroup();
        })
        .catch(() => {
            if (myEpoch === connectionEpoch) realtimeConnected.value = false;
        })
        .finally(() => {
            if (myEpoch === connectionEpoch) startPromise = null;
        });

    return startPromise;
}

export async function disconnectWorkspaceRealtime(): Promise<void> {
    connectionEpoch++;
    activeProjectId = null;
    joinedProjectId = null;
    startPromise = null;
    realtimeConnected.value = false;
    if (!connection) return;
    const hub = connection;
    connection = null;
    try {
        await hub.stop();
    } catch {
        // Ignore stop errors during logout/unmount.
    }
}

export function setRealtimeProjectScope(projectId?: string | null) {
    const normalized = projectId && projectId.trim() ? projectId.trim() : null;
    activeProjectId = normalized;
    void syncProjectGroup();
}

export function subscribeWorkspaceEvents(listener: EventListener): () => void {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
}

export function emitLocalWorkspaceEvent(event: WorkspaceRealtimeEvent) {
    dispatch({
        ...event,
        timestamp: event.timestamp ?? new Date().toISOString(),
    });
}

/**
 * Subscribes a Vue component/composable to real-time events for a project (or global user events),
 * coalescing rapid bursts via a short debounce so views refresh smoothly without redundant requests.
 */
export function useRealtimeSubscription(options: {
    projectId?: Ref<string | undefined | null> | (() => string | undefined | null);
    eventTypes: readonly string[];
    onEvent: (event: WorkspaceRealtimeEvent) => void | Promise<void>;
    debounceMs?: number;
}) {
    const types = new Set(options.eventTypes);
    const delay = options.debounceMs ?? 150;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let disposed = false;

    const resolveProjectId = () => {
        if (!options.projectId) return null;
        return typeof options.projectId === 'function' ? options.projectId() : options.projectId.value;
    };

    const unsubscribe = subscribeWorkspaceEvents(event => {
        if (disposed || !types.has(event.eventType)) return;
        const expectedProjectId = resolveProjectId();
        if (expectedProjectId && event.projectId && event.projectId.toLowerCase() !== expectedProjectId.toLowerCase()) {
            return;
        }
        if (timer) clearTimeout(timer);
        if (delay <= 0) {
            void options.onEvent(event);
            return;
        }
        timer = setTimeout(() => {
            timer = undefined;
            if (!disposed) void options.onEvent(event);
        }, delay);
    });

    onScopeDispose(() => {
        disposed = true;
        if (timer) clearTimeout(timer);
        unsubscribe();
    });
}
