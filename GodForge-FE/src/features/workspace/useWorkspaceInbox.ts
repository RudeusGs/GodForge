import { computed, onBeforeUnmount, onMounted, ref, watch, inject, provide, type InjectionKey } from 'vue';
import { useRouter } from 'vue-router';
import { collaborationApi, type NotificationItem } from '@/api/collaboration.api';
import { organizationsApi, type IncomingInvitation } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { notifyWorkspaceChanged, workspaceError, workspaceRevision } from '@/features/workspace/workspaceState';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';

function createInbox() {
    const router = useRouter();
    const items = ref<NotificationItem[]>([]);
    const invitations = ref<IncomingInvitation[]>([]);
    const unread = ref(0);
    const invitationCount = ref(0);
    const notificationTotal = ref(0);
    const page = ref(1);
    const invitationPage = ref(1);
    const pageSize = 15;
    const unreadOnly = ref(false);
    const loading = ref(false);
    const busy = ref('');
    const error = ref('');
    const invitationError = ref('');
    const count = computed(() => unread.value + invitationCount.value);
    let generation = 0;
    let disposed = false;
    let timer: ReturnType<typeof setInterval> | undefined;

    async function refresh() {
        if (disposed) return;
        const gen = ++generation;
        loading.value = true;
        const [notifications, unreadResult, incoming] = await Promise.allSettled([
            collaborationApi.listNotifications({ unreadOnly: unreadOnly.value, page: page.value, pageSize }),
            collaborationApi.listNotifications({ unreadOnly: true, page: 1, pageSize: 1 }),
            organizationsApi.incoming(invitationPage.value, pageSize),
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
    async function markRead(id: string) {
        if (busy.value) return;
        busy.value = id;
        try { await collaborationApi.markNotificationRead(id); await refresh(); }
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
    async function openNotification(item: NotificationItem): Promise<boolean> {
        if (busy.value || !item.projectId) return false;
        busy.value = item.id;
        try {
            // Never navigate to an arbitrary server-provided URL. Resolve the current authorized project first.
            const { data: project } = await projectsApi.get(item.projectId);
            const params = { organizationId: project.organizationId, projectId: project.id };
            const findingPrefix = `/projects/${item.projectId}/findings/`;
            const workItemPrefix = `/projects/${item.projectId}/work-items/`;
            const prPrefix = `/projects/${item.projectId}/pull-requests/`;
            const type = item.type ?? '';

            let routeName = 'projectDetail';
            let query: Record<string, string> = {};

            if (type === 'finding_assigned' || type === 'finding_commented' || item.link?.startsWith(findingPrefix)) {
                routeName = 'projectFindings';
                const key = item.link?.startsWith(findingPrefix) ? decodeURIComponent(item.link.slice(findingPrefix.length)) : '';
                if (key) query = { finding: key };
            } else if (
                type.startsWith('work_item_') ||
                type.startsWith('acceptance_') ||
                type === 'dependency_resolved' ||
                type === 'deadline_upcoming' ||
                type === 'member_reassignment_required' ||
                item.link?.startsWith(workItemPrefix)
            ) {
                routeName = 'projectWorkItems';
                const key = item.link?.startsWith(workItemPrefix) ? decodeURIComponent(item.link.slice(workItemPrefix.length)) : '';
                if (key) query = { workItem: key };
                else if (type === 'member_reassignment_required') query = { needsReassignment: 'true' };
            } else if (
                type.startsWith('pr_') ||
                type.startsWith('review_') ||
                type === 'changes_requested' ||
                item.link?.startsWith(prPrefix)
            ) {
                routeName = 'projectPullRequests';
                const prId = item.link?.startsWith(prPrefix) ? decodeURIComponent(item.link.slice(prPrefix.length)) : '';
                if (prId) query = { pr: prId };
            } else if (type.startsWith('milestone_')) {
                routeName = 'projectPlanning';
            } else if (type.startsWith('discussion_') || type === 'mention') {
                routeName = 'projectRepository';
            }

            if (!item.isRead) await collaborationApi.markNotificationRead(item.id);
            await router.push({ name: routeName, params, query });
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
    useRealtimeSubscription({ eventTypes: ['notification.created'], debounceMs: 250, onEvent: refreshVisible });
    watch(workspaceRevision, refreshVisible);
    onMounted(() => { void refresh(); document.addEventListener('visibilitychange', refreshVisible); timer = setInterval(refreshVisible, 30000); });
    onBeforeUnmount(() => { disposed = true; generation++; if (timer) clearInterval(timer); document.removeEventListener('visibilitychange', refreshVisible); });
    return { items, invitations, unread, invitationCount, notificationTotal, page, invitationPage, pageSize, unreadOnly, count, loading, busy, error, invitationError, refresh, changePage, setUnreadOnly, markRead, markAll, openNotification, accept };
}
const key: InjectionKey<ReturnType<typeof createInbox>> = Symbol('workspace-inbox');
export function provideWorkspaceInbox() { const inbox = createInbox(); provide(key, inbox); return inbox; }
export function useWorkspaceInbox() { return inject(key, null) ?? createInbox(); }
