<script setup lang="ts">
import { computed, nextTick, onScopeDispose, provide, ref, shallowRef, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { useAuthStore } from '@/stores/auth.store';
import type { Organization, Project } from '@/api/workspace/workspace.models';
import { createWorkspaceContext, revisionQuery, branchQuery, workspaceContextKey } from '@/features/workspace/context';
import { destinations, permitted, permittedDestinations, railedDestinations, type Destination } from '@/features/workspace/navigation';
import { workspaceError, workspaceRevision } from '@/features/workspace/workspaceState';
import {
    connectWorkspaceRealtime,
    disconnectWorkspaceRealtime,
    setRealtimeProjectScope,
    useRealtimeSubscription,
} from '@/features/realtime/workspaceRealtime';
import OrganizationSwitcher from '@/features/workspace/OrganizationSwitcher.vue';
import MyProjectList from '@/components/workspace/MyProjectList.vue';
import GfCommandPalette from '@/components/ui/GfCommandPalette.vue';
import GfNotificationsMenu from '@/components/ui/GfNotificationsMenu.vue';
import IncomingInvitations from '@/components/workspace/IncomingInvitations.vue';
import { provideWorkspaceInbox } from '@/features/workspace/useWorkspaceInbox';
import StudioLanguageSwitcher from '@/components/studio/StudioLanguageSwitcher.vue';
import GfThemeToggle from '@/components/ui/GfThemeToggle.vue';
import GodForgeMark from '@/components/auth/GodForgeMark.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const { t } = useI18n();
provideWorkspaceInbox();
const context = createWorkspaceContext();
provide(workspaceContextKey, context);
const org = shallowRef<Organization>();
const project = shallowRef<Project>();
const orgId = computed(() => String(route.params.organizationId ?? ''));
const projectId = computed(() => String(route.params.projectId ?? ''));
const identity = computed(() => orgId.value + '/' + projectId.value);
const scope = computed(() => String(route.meta.scope ?? 'global'));
const current = computed(() => destinations.find(item => item.name === route.name));
// The rail only lists destinations that are (a) reachable in the current scope,
// (b) permitted for the current actor and (c) given a permanent navigation slot.
// Hidden destinations (AI Advisory, Protected Assets) stay routable and appear in
// the command palette, but they do not compete for rail space.
const links = computed(() => railedDestinations.filter(item => item.scope === scope.value && permitted(item, org.value, project.value)));
const commandLinks = computed(() => permittedDestinations(org.value, project.value).filter(item => item.scope === scope.value || item.scope === 'global'));
const groups = computed(() => {
    const order = ['workspace', 'project', 'explore', 'quality', 'delivery', 'manage', 'account'];
    const present = [...new Set(links.value.map(item => item.group))];
    return present.sort((a, b) => {
        const ai = order.indexOf(a); const bi = order.indexOf(b);
        return (ai === -1 ? order.length : ai) - (bi === -1 ? order.length : bi);
    });
});
watch(
    () => [projectId.value, route.query.commit, route.query.commitSha, route.query.branch] as const,
    ([pid]) => {
        if (!pid) return;
        const c = revisionQuery(route.query);
        const b = branchQuery(route.query);
        if (c || b) context.rememberRevision(pid, c, b);
    },
    { immediate: true },
);
function destinationTarget(item: Destination) {
    if (!item.revision || !projectId.value) return { name: item.name };
    const remembered = context.getRememberedRevision(projectId.value);
    const commit = revisionQuery(route.query) || remembered?.commit || '';
    const branch = branchQuery(route.query) || remembered?.branch || '';
    const query: Record<string, string> = {};
    if (commit) query.commit = commit;
    if (branch) query.branch = branch;
    return Object.keys(query).length ? { name: item.name, query } : { name: item.name };
}
// Groups are expanded by default; the user may collapse them and the preference is
// remembered per actor. The group holding the active route is always expanded so the
// current location can never become invisible.
const collapsedGroups = ref<Set<string>>(new Set());
const activeGroup = computed(() => links.value.find(item => item.name === route.name)?.group);
const groupOpen = (group: string) => group === activeGroup.value || !collapsedGroups.value.has(group);
const groupKey = 'godforge:rail-groups:' + (auth.user?.id ?? 'anon');
function toggleGroup(group: string) {
    if (group === activeGroup.value) return;
    const next = new Set(collapsedGroups.value);
    if (next.has(group)) next.delete(group); else next.add(group);
    collapsedGroups.value = next;
    try { localStorage.setItem(groupKey, JSON.stringify([...next])); } catch { /* optional */ }
}
try {
    const saved = localStorage.getItem(groupKey);
    if (saved) {
        const parsed: unknown = JSON.parse(saved);
        if (Array.isArray(parsed)) collapsedGroups.value = new Set(parsed.filter(v => typeof v === 'string'));
    }
} catch { /* optional */ }
const denied = computed(() => current.value && !permitted(current.value, org.value, project.value));
const failure = ref('');
const pending = ref(false);
let generation = 0;
async function resolveScope() {
    const gen = ++generation;
    pending.value = !!orgId.value && !org.value;
    failure.value = '';
    if (!orgId.value) return;
    try {
        const value = projectId.value ? await context.resolve(orgId.value, projectId.value)
            : { org: (await context.organization.get(orgId.value)).data, project: undefined };
        if (gen === generation) { org.value = value.org; project.value = value.project; }
    } catch (cause) {
        if (gen === generation) { org.value = undefined; project.value = undefined; failure.value = workspaceError(cause); }
    } finally { if (gen === generation) pending.value = false; }
}
watch([orgId, projectId], ([id, nextProjectId], [previous]) => {
    org.value = undefined;
    project.value = undefined;
    if (id !== previous) context.clear(); else context.clearProject();
    setRealtimeProjectScope(nextProjectId || null);
    void resolveScope();
}, { immediate: true, flush: 'sync' });
watch(() => auth.isAuthenticated, authenticated => {
    if (authenticated) {
        void connectWorkspaceRealtime();
    } else {
        void disconnectWorkspaceRealtime();
    }
}, { immediate: true });
useRealtimeSubscription({
    projectId,
    eventTypes: ['repository.updated', 'analysis.completed'],
    debounceMs: 120,
    onEvent: () => {
        context.clearProject();
    },
});
watch(workspaceRevision, () => { context.clear(); void resolveScope(); }, { flush: 'sync' });
const focus = ref(false);
provide('studioFocusMode', focus);
const drawer = ref(false);
const switcher = ref(false);
const picker = ref<'organizations' | 'projects'>('organizations');
const account = ref<HTMLDetailsElement>();
const main = ref<HTMLElement>();
const lastWorkspace = ref('/dashboard');
const collapseKey = 'godforge:rail:' + auth.user?.id;
const preference = ref<boolean>();
try { const saved = localStorage.getItem(collapseKey); if (saved !== null) preference.value = saved === '1'; } catch { /* optional */ }
const isCanvasLayout = computed(() => String(route.meta.layout) === 'canvas');
const canvasRailExpanded = ref(false);
watch(() => route.path, () => {
    canvasRailExpanded.value = false;
});
const collapsed = computed(() => {
    if (isCanvasLayout.value) return !canvasRailExpanded.value;
    return preference.value ?? ['canvas', 'editor'].includes(String(route.meta.layout));
});
function toggleRail() {
    if (focus.value) { focus.value = false; return; }
    if (isCanvasLayout.value) {
        canvasRailExpanded.value = !canvasRailExpanded.value;
        return;
    }
    preference.value = !collapsed.value;
    try { localStorage.setItem(collapseKey, preference.value ? '1' : '0'); } catch { /* optional */ }
}
const positions = new Map<string, number>();
let observer: ResizeObserver | undefined;
watch(() => route.path, async (path, previous) => {
    observer?.disconnect();
    if (previous && main.value) {
        if (positions.size >= 80) positions.delete(positions.keys().next().value!);
        positions.set(previous, main.value.scrollTop);
    }
    if (scope.value !== 'account') lastWorkspace.value = path;
    drawer.value = false; switcher.value = false; focus.value = false;
    if (account.value) account.value.open = false;
    await nextTick();
    const container = main.value;
    if (!container || route.path !== path) return;
    const top = positions.get(path) ?? 0;
    container.scrollTop = top;
    container.focus({ preventScroll: true });
    if (top && container.firstElementChild) {
        observer = new ResizeObserver(() => {
            container.scrollTop = top;
            if (container.scrollTop >= top) observer?.disconnect();
        });
        observer.observe(container.firstElementChild);
    }
}, { immediate: true, flush: 'pre' });
onScopeDispose(() => { generation++; context.clear(); observer?.disconnect(); });
async function logout() {
    try { await auth.logout(); } catch { /* Sign-in shows revocation status. */ }
    await router.replace({ name: 'login', query: { authReason: auth.lastAuthClearReason ?? 'logout' } });
}
function escape() {
    drawer.value = false; switcher.value = false; focus.value = false;
    if (account.value?.open) { account.value.open = false; account.value.querySelector('summary')?.focus(); }
}
</script>
<template>
    <div class="app-shell" :class="{ 'rail-small': collapsed, 'rail-hidden': focus, 'drawer-open': drawer, 'studio-canvas-shell': isCanvasLayout }" @keydown.esc="escape">
        <a href="#workspace-main" class="skip-link">{{ t('common.nav.skipToWorkspace') }}</a>
        <header class="workspace-topbar">
            <button class="gf-icon-btn desktop-rail" :aria-label="t(collapsed || focus ? 'common.nav.expandSidebar' : 'common.nav.collapseSidebar')" @click="toggleRail"><i class="bi bi-layout-sidebar" /></button>
            <button class="gf-icon-btn mobile-rail" :aria-expanded="drawer" aria-controls="workspace-navigation" :aria-label="t('common.nav.navigation')" @click="drawer = !drawer"><i class="bi bi-list" /></button>
            <router-link class="brand-link" to="/dashboard" aria-label="GodForge"><GodForgeMark studio /></router-link>
            <div class="context-selector">
                <button class="context-trigger" :aria-label="t('common.shell.switchWorkspace')" :aria-expanded="switcher" @click="switcher = !switcher; picker = project ? 'projects' : 'organizations'">
                    <i class="bi" :class="project ? 'bi-folder2' : 'bi-buildings'" /><span>{{ project?.name || org?.name || t('common.nav.workspace') }}</span><i class="bi bi-chevron-expand" />
                </button>
                <template v-if="switcher">
                    <button tabindex="-1" class="popover-backdrop" :aria-label="t('common.actions.close')" @click="switcher = false" />
                    <div class="context-popover">
                        <div class="local-tabs"><button :aria-pressed="picker === 'organizations'" @click="picker = 'organizations'">{{ t('common.nav.organizations') }}</button><button :aria-pressed="picker === 'projects'" @click="picker = 'projects'">{{ t('common.nav.myProjects') }}</button></div>
                        <OrganizationSwitcher v-if="picker === 'organizations'" :selected="orgId" /><MyProjectList v-else />
                    </div>
                </template>
            </div>
            <span v-if="current" class="view-crumb">{{ t(current.label) }}</span>
            <div class="global-tools">
                <GfCommandPalette :links="commandLinks" /><GfNotificationsMenu />
                <div class="wide-tools"><StudioLanguageSwitcher compact /><GfThemeToggle /></div>
                <details ref="account" class="relative">
                    <summary class="account-trigger" :aria-label="t('common.nav.account')">{{ (auth.user?.displayName || 'A').slice(0,1) }}</summary>
                    <div class="account-popover">
                        <div class="account-popover-header">
                            <strong>{{ auth.user?.displayName }}</strong>
                            <small>{{ auth.user?.email }}</small>
                        </div>
                        <div class="compact-tools mb-2 px-1"><StudioLanguageSwitcher compact /><GfThemeToggle /></div>
                        <router-link v-for="item in destinations.filter(d => d.scope === 'account')" :key="item.name" :to="{ name: item.name }"><i class="bi" :class="item.icon" aria-hidden="true" />{{ t(item.label) }}</router-link>
                        <button type="button" class="account-signout" @click="logout"><i class="bi bi-box-arrow-right" aria-hidden="true" />{{ t('common.actions.signOut') }}</button>
                    </div>
                </details>
            </div>
        </header>
        <div class="workspace-body">
            <button v-if="drawer" tabindex="-1" class="drawer-backdrop" :aria-label="t('common.actions.close')" @click="drawer = false" />
            <nav id="workspace-navigation" :aria-label="t('common.nav.navigation')" class="primary-rail">
                <router-link v-if="scope !== 'global'" class="scope-back" :title="t(scope === 'project' ? 'common.nav.projects' : 'common.nav.workspace')" :to="scope === 'project' ? {name:'organizationProjects',params:{organizationId:orgId}} : scope === 'account' ? lastWorkspace : '/dashboard'"><i class="bi bi-arrow-left" /><span>{{ scope === 'project' ? org?.name || t('common.nav.projects') : t('common.nav.workspace') }}</span></router-link>
                <section v-for="group in groups" :key="group" class="rail-group">
                    <button
                        type="button"
                        class="rail-group-toggle"
                        :aria-expanded="groupOpen(group)"
                        :aria-controls="'rail-group-' + group"
                        @click="toggleGroup(group)"
                    >
                        <span>{{ t('common.nav.' + group) }}</span>
                        <i class="bi bi-chevron-down rail-group-caret" :class="{ collapsed: !groupOpen(group) }" aria-hidden="true" />
                    </button>
                    <ul v-show="groupOpen(group)" :id="'rail-group-' + group" class="rail-group-list">
                        <li v-for="item in links.filter(link => link.group === group)" :key="item.name">
                            <router-link :to="destinationTarget(item)" :title="t(item.label)" :aria-label="t(item.label)" class="rail-link" exact-active-class="selected"><i class="bi" :class="item.icon" aria-hidden="true" /><span>{{ t(item.label) }}</span></router-link>
                        </li>
                    </ul>
                </section>
            </nav>
            <main id="workspace-main" ref="main" tabindex="-1" :data-layout="route.meta.layout || 'management'" @wheel.passive="observer?.disconnect()" @touchstart.passive="observer?.disconnect()">
                <div class="route-content">
                    <div v-if="pending" role="status" class="shell-state-card">
                        <span class="h-4 w-4 shrink-0 animate-spin rounded-full border-2 border-[var(--gf-brand)] border-t-transparent" aria-hidden="true" />
                        <p class="text-sm text-[var(--gf-text-secondary)]">{{ t('common.shell.loading') }}</p>
                    </div>
                    <div v-else-if="failure" role="alert" class="shell-state-card shell-state-card--danger">
                        <i class="bi bi-exclamation-octagon mt-0.5 text-base" aria-hidden="true" />
                        <div class="space-y-3">
                            <p class="text-sm font-medium">{{ failure }}</p>
                            <button type="button" class="workspace-button text-xs" @click="resolveScope">{{ t('common.actions.retry') }}</button>
                        </div>
                    </div>
                    <div v-else-if="denied" role="alert" class="shell-state-card shell-state-card--warning">
                        <i class="bi bi-shield-exclamation mt-0.5 text-base" aria-hidden="true" />
                        <p class="text-sm font-medium">{{ t('common.errors.forbidden') }}</p>
                    </div>
                    <template v-else>
                        <IncomingInvitations v-if="route.name === 'dashboard' || route.name === 'organizations'" />
                        <router-view v-slot="{ Component }"><component :is="Component" :key="identity + ':' + String(route.name)" /></router-view>
                    </template>
                </div>
            </main>
        </div>
    </div>
</template>
<style src="../styles/shell.css"></style>
