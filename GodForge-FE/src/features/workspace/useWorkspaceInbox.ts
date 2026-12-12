import { computed, onBeforeUnmount, onMounted, ref, watch, inject, provide, type InjectionKey } from 'vue';
import { useRouter } from 'vue-router';
import {
    collaborationApi,
    type ActionRequiredSummary,
    type NotificationItem,
    type NotificationTarget,
} from '@/api/collaboration.api';
import { organizationsApi, type IncomingInvitation } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { resolveNotificationRoute, resolveTargetRoute } from '@/features/workspace/deepLinks';
import { notifyWorkspaceChanged, workspaceError, workspaceRevision } from '@/features/workspace/workspaceState';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';

function createInbox() {
    const router = useRouter();
    const items = ref<NotificationItem[]>([]);
    const invitations = ref<IncomingInvitation[]>([]);
    const actionRequired = ref<ActionRequiredSummary | null>(null);
    const unread = ref(0);
    const invitationCount = ref(0);
    const notificationTotal = ref(0);
    const page = ref(1);
    const invitationPage = ref(1);
    const pageSize = 15;
    const unreadOnly = ref(false);
    const categoryFilter = ref<string>('all');
    const loading = ref(false);
    const busy = ref('');
    const error = ref('');
    const invitationError = ref('');
    const actionRequiredCount = computed(() => actionRequired.value?.totalCount ?? 0);
    const count = computed(() => unread.value + invitationCount.value);
    let generation = 0;
    let disposed = false;
    let timer: ReturnType<typeof setInterval> | undefined;

    async function refresh() {
        if (disposed) return;
        const gen = ++generation;
        loading.value = true;
        const [notifications, unreadResult, incoming, actionReqResult] = await Promise.allSettled([
            collaborationApi.listNotifications({
                unreadOnly: unreadOnly.value,
                category: categoryFilter.value !== 'all' ? categoryFilter.value : undefined,
                page: page.value,
                pageSize,
            }),
            collaborationApi.listNotifications({ unreadOnly: true, page: 1, pageSize: 1 }),
            organizationsApi.incoming(invitationPage.value, pageSize),
            collaborationApi.getActionRequired({ limit: 30 }),
        ]);
        if (disposed || gen !== generation) return;
        if (notifications.status === 'fulfilled') {
            items.value = notifications.value.data ?? [];
            notificationTotal.value = notifications.value.meta?.totalCount ?? items.value.length;
            error.value = '';
        } else error.value = workspaceError(notifications.reason);
        if (unreadResult.status === 'fulfilled') unread.value = unreadResult.value.meta?.totalCount ?? unreadResult.value.data?.length ?? 0;
        else if (!error.value) error.value = workspaceError(unreadResult.reason);
        if (incoming.status === 'fulfilled') {
            invitations.value = incoming.value.data ?? [];
            invitationCount.value = incoming.value.meta?.totalCount ?? invitations.value.length;
            invitationError.value = '';
        } else invitationError.value = workspaceError(incoming.reason);
        if (actionReqResult.status === 'fulfilled') {
            actionRequired.value = actionReqResult.value.data ?? null;
        }
        loading.value = false;
        const maxPage = Math.max(1, Math.ceil(notificationTotal.value / pageSize));
        const maxInvitationPage = Math.max(1, Math.ceil(invitationCount.value / pageSize));
        if ((notifications.status === 'fulfilled' && page.value > maxPage) || (incoming.status === 'fulfilled' && invitationPage.value > maxInvitationPage)) {
            if (notifications.status === 'fulfilled') page.value = Math.min(page.value, maxPage);
            if (incoming.status === 'fulfilled') invitationPage.value = Math.min(invitationPage.value, maxInvitationPage);
            await refresh();
        }
    }
    function refreshVisible() { if (document.visibilityState === 'visible' && !loading.value && !busy.value) void refresh(); }
    function changePage(next: number, invite = false) {
        const target = invite ? invitationPage : page;
        const total = invite ? invitationCount.value : notificationTotal.value;
        if (next < 1 || next > Math.max(1, Math.ceil(total / pageSize))) return;
        target.value = next;
        void refresh();
    }
    function setUnreadOnly(value: boolean) { unreadOnly.value = value; page.value = 1; void refresh(); }
    function setCategoryFilter(value: string) { categoryFilter.value = value || 'all'; page.value = 1; void refresh(); }
    async function markRead(id: string) {
        if (busy.value) return;
        busy.value = id;
        try { await collaborationApi.markNotificationRead(id); await refresh(); }
        catch (cause) { error.value = workspaceError(cause); }
        finally { busy.value = ''; }
    }
    async function markUnread(id: string) {
        if (busy.value) return;
        busy.value = id;
        try { await collaborationApi.markNotificationUnread(id); await refresh(); }
        catch (cause) { error.value = workspaceError(cause); }
        finally { busy.value = ''; }
    }
    async function archive(id: string) {
        if (busy.value) return;
        busy.value = id;
        try { await collaborationApi.archiveNotification(id); await refresh(); }
        catch (cause) { error.value = workspaceError(cause); }
        finally { busy.value = ''; }
    }
    async function markAll() {
        if (busy.value) return;
        busy.value = 'all';
        try { await collaborationApi.markAllNotificationsRead(); page.value = 1; await refresh(); }
        catch (cause) { error.value = workspaceError(cause); }
        finally { busy.value = ''; }
    }
    async function openTarget(target: NotificationTarget): Promise<boolean> {
        const location = resolveTargetRoute(target, target.organizationId, target.projectId);
        if (!location) return false;
        await router.push(location);
        return true;
    }
    async function openNotification(item: NotificationItem): Promise<boolean> {
        if (busy.value || !item.projectId) return false;
        busy.value = item.id;
        try {
            // Always verify current authorized project (or use verified organizationId from backend projection).
            let organizationId = item.organizationId ?? '';
            if (!organizationId) {
                const { data: project } = await projectsApi.get(item.projectId);
                organizationId = project.organizationId;
            }
            const location = resolveNotificationRoute(item, organizationId, item.projectId);
            if (!item.isRead) await collaborationApi.markNotificationRead(item.id);
            await router.push(location);
            await refresh();
            return true;
        } catch (cause) { error.value = workspaceError(cause); return false; }
        finally { busy.value = ''; }
    }
    async function accept(invitation: IncomingInvitation) {
        if (busy.value) return;
        busy.value = invitation.id;
        invitationError.value = '';
        try {
            const result = await organizationsApi.acceptIncoming(invitation.organizationId, invitation.id);
            invitationPage.value = 1;
            notifyWorkspaceChanged();
            await router.push({ name: 'organizationProjects', params: { organizationId: result.data.organization.id } });
            await refresh();
        } catch (cause) { invitationError.value = workspaceError(cause); }
        finally { busy.value = ''; }
    }
    useRealtimeSubscription({
        eventTypes: ['notification.created', 'work_item.updated', 'pull_request.updated'],
        debounceMs: 250,
        onEvent: refreshVisible,
    });
    watch(workspaceRevision, refreshVisible);
    onMounted(() => { void refresh(); document.addEventListener('visibilitychange', refreshVisible); timer = setInterval(refreshVisible, 30000); });
    onBeforeUnmount(() => { disposed = true; generation++; if (timer) clearInterval(timer); document.removeEventListener('visibilitychange', refreshVisible); });
    return {
        items, invitations, actionRequired, actionRequiredCount, unread, invitationCount, notificationTotal,
        page, invitationPage, pageSize, unreadOnly, categoryFilter, count, loading, busy, error, invitationError,
        refresh, changePage, setUnreadOnly, setCategoryFilter, markRead, markUnread, archive, markAll,
        openNotification, openTarget, accept,
    };
}
const key: InjectionKey<ReturnType<typeof createInbox>> = Symbol('workspace-inbox');
export function provideWorkspaceInbox() { const inbox = createInbox(); provide(key, inbox); return inbox; }
export function useWorkspaceInbox() { return inject(key, null) ?? createInbox(); }
