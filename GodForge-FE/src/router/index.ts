import { createRouter, createWebHistory } from 'vue-router';
import { destinations } from '@/features/workspace/navigation';
import { revisionQuery, branchQuery } from '@/features/workspace/context';
import { captureInvitationToken } from '../features/workspace/workspaceState';
import { useAuthStore } from '../stores/auth.store';

const router = createRouter({
    history: createWebHistory(import.meta.env.BASE_URL),
    routes: [
        {
            path: '/',
            name: 'landing',
            component: () => import('../views/LandingView.vue')
        },
        {
            path: '/dashboard',
            component: () => import('../layouts/WorkspaceLayout.vue'),
            meta: { requiresAuth: true },
            children: [
                { path: '/my-projects', name: 'myProjects', component: () => import('../views/MyProjectsView.vue') },
                { path: '/my-work', name: 'myWork', component: () => import('../views/MyWorkView.vue') },
                { path: '/notifications', name: 'notifications', component: () => import('../views/NotificationCenterView.vue') },
                { path: '/organizations', name: 'organizations', component: () => import('../views/DashboardView.vue') },
                { path: '/profile', name: 'accountProfile', component: () => import('../views/UserProfileView.vue') },
                { path: '/account/preferences', name: 'accountPreferences', component: () => import('../views/AccountPreferencesView.vue') },
                { path: '/account/sessions', name: 'accountSessions', component: () => import('../views/AccountSessionsView.vue') },
                { path: '', name: 'dashboard', component: () => import('../views/DashboardView.vue') },
                { path: '/organizations/:organizationId', name: 'organizationOverview', component: () => import('../views/OrganizationOverviewView.vue') },
                { path: '/organizations/:organizationId/projects', name: 'organizationProjects', component: () => import('../views/OrganizationProjectsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId', name: 'projectDetail', component: () => import('../views/ProjectDetailView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/repository', name: 'projectRepository', component: () => import('../views/ProjectRepositoryView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/work', name: 'projectWorkItems', component: () => import('../views/ProjectWorkItemsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/pull-requests', name: 'projectPullRequests', component: () => import('../views/ProjectPullRequestsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/planning', name: 'projectPlanning', component: () => import('../views/ProjectPlanningView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/workload', name: 'projectWorkload', component: () => import('../views/ProjectWorkloadView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/revisions', name: 'projectRevisions', component: () => import('../views/ProjectRevisionsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/health', name: 'projectHealth', component: () => import('../views/ProjectHealthView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/graph', name: 'projectDependencyGraph', component: () => import('../views/ProjectDependencyGraphView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/scenes', name: 'projectScenes', component: () => import('../views/ProjectSceneExplorerView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/code-intelligence', name: 'projectCodeIntelligence', component: () => import('../views/ProjectCodeIntelligenceView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/assets', name: 'projectAssets', component: () => import('../views/ProjectAssetExplorerView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/ai-advisory', name: 'projectAiAdvisory', component: () => import('../views/ProjectAiAdvisoryView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/findings', name: 'projectFindings', component: () => import('../views/ProjectFindingsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/vault', name: 'projectAssetVault', component: () => import('../views/ProjectAssetVaultView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/jobs', name: 'projectJobs', component: () => import('../views/ProjectJobsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/reports', name: 'projectReports', component: () => import('../views/ProjectReportsView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/members', name: 'projectMembers', component: () => import('../views/ProjectMembersView.vue') },
                { path: '/organizations/:organizationId/projects/:projectId/settings', name: 'projectSettings', component: () => import('../views/ProjectSettingsView.vue') },
                { path: '/organizations/:organizationId/members', name: 'organizationMembers', component: () => import('../views/OrganizationMembersView.vue') },
                { path: '/organizations/:organizationId/invitations', name: 'organizationInvitations', component: () => import('../views/OrganizationInvitationsView.vue') },
                { path: '/organizations/:organizationId/settings', name: 'organizationSettings', component: () => import('../views/OrganizationSettingsView.vue') },
                { path: '/organization-invitations/accept', name: 'organizationInvitationAccept', component: () => import('../views/OrganizationInvitationAcceptView.vue') },
            ]
        },
        {
            path: '/u',
            component: () => import('../layouts/PublicProfileLayout.vue'),
            children: [
                { path: ':username', name: 'userProfile', component: () => import('../views/UserProfileView.vue') },
            ]
        },
        {
            path: '/login',
            name: 'login',
            component: () => import('../views/LoginView.vue'),
            meta: { requiresGuest: true }
        },
        {
            path: '/register',
            name: 'register',
            component: () => import('../views/RegisterView.vue'),
            meta: { requiresGuest: true }
        },
        {
            path: '/forgot-password',
            name: 'forgotPassword',
            component: () => import('../views/ForgotPasswordView.vue'),
            meta: { requiresGuest: true }
        },
        {
            path: '/reset-password',
            name: 'resetPassword',
            component: () => import('../views/ResetPasswordView.vue')
        },
        {
            path: '/:pathMatch(.*)*',
            name: 'notFound',
            component: () => import('../views/NotFoundView.vue')
        }
    ]
});

for (const item of destinations) {
    const record = router.getRoutes().find(record => record.name === item.name);
    if (record) Object.assign(record.meta, { layout: item.layout, scope: item.scope, revision: item.revision, access: item.access });
}

// Preserve immutable revision links across tools, including the earlier commitSha spelling.
router.beforeEach((to, from) => {
    if (!to.meta.revision) return;
    const explicit = revisionQuery(to.query);
    const sameProject = from.meta.revision && to.name !== from.name && to.params.projectId === from.params.projectId && to.params.organizationId === from.params.organizationId;
    const inherited = sameProject ? revisionQuery(from.query) : '';
    const explicitBranch = branchQuery(to.query);
    const inheritedBranch = sameProject ? branchQuery(from.query) : '';
    if (to.query.commitSha || (!explicit && inherited) || (!explicitBranch && inheritedBranch)) {
        const query: typeof to.query = { ...to.query };
        if (explicit || inherited) query.commit = explicit || inherited;
        if (explicitBranch || inheritedBranch) query.branch = explicitBranch || inheritedBranch;
        delete query.commitSha;
        return { path: to.path, query, hash: to.hash, replace: true };
    }
});
router.beforeEach(async (to) => {
    if (to.name === 'organizationInvitationAccept' && to.query.token) {
        captureInvitationToken(to.query.token);
    }

    const authStore = useAuthStore();
    await authStore.initialize();

    if (!authStore.initialized) {
        // Authentication status is unknown due to a transient failure.
        // Do not convert dependency failure into logout.
        return true;
    }

    const isAuthenticated = authStore.isAuthenticated;

    if (to.meta.requiresAuth && !isAuthenticated) {
        const returnTo =
            to.name === 'organizationInvitationAccept'
                ? '/organization-invitations/accept'
                : to.fullPath;
        return { name: 'login', query: { returnTo } };
    } else if (to.meta.requiresGuest && isAuthenticated) {
        // Redirect away from login/register if already logged in
        return { name: 'dashboard' };
    }
});

export default router;
