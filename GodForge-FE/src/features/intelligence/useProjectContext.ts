import { computed, onScopeDispose, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import type { Organization, Project } from '@/api/workspace/workspace.models';
import type { RevisionSummary } from '@/api/intelligence.api';
import { useRealtimeSubscription } from '@/features/realtime/workspaceRealtime';
import { revisionQuery, useWorkspaceContext } from '@/features/workspace/context';
import { hasProjectRole } from '@/features/workspace/projectWorkspace';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { WorkspaceUnavailable, workspaceError } from '@/features/workspace/workspaceState';

export function useProjectIntelligenceContext(withRevisions = true) {
    const route = useRoute();
    const router = useRouter();
    const context = useWorkspaceContext();
    const org = ref<Organization | null>(null);
    const project = ref<Project | null>(null);
    const revisions = ref<RevisionSummary[]>([]);
    const realtimeVersion = ref(0);
    const selectedCommit = computed({
        get: () => {
            if (!project.value) return '';
            return revisionQuery(route.query)
                || context.getRememberedRevision(project.value.id)?.commit
                || revisions.value[0]?.commitSha
                || '';
        },
        set: (commit: string) => {
            if (project.value) context.rememberRevision(project.value.id, commit);
            void router.push({ path: route.path, query: { ...route.query, commit, commitSha: undefined } });
        },
    });
    const loading = ref(true);
    const error = ref('');
    const active = computed(() => org.value?.status === 'active' && project.value?.status === 'active');

    const permissions = useProjectPermissions({
        role: () => project.value?.currentUserRole,
        mutable: () => active.value,
    });
    const canAnalyze = computed(() => permissions.canTriggerAnalysis.value);
    const canExport = computed(() => permissions.canExportReports.value);
    let generation = 0;
    onScopeDispose(() => { generation++; });

    async function loadContext(silent = false) {
        const gen = ++generation;
        if (!silent) {
            loading.value = true;
            error.value = '';
        }
        try {
            if (silent) context.clearProject();
            const pair = await context.resolve(String(route.params.organizationId), String(route.params.projectId));
            if (!hasProjectRole(pair.project.currentUserRole)) throw new WorkspaceUnavailable();
            const snapshots = withRevisions ? (await context.revisions.get(pair.project.id)).data : [];
            if (gen !== generation) return null;
            revisions.value = snapshots ?? [];
            org.value = pair.org;
            project.value = pair.project;
            return { ...pair, revisions: revisions.value, commitSha: selectedCommit.value };
        } catch (cause) {
            if (!silent && gen === generation) error.value = workspaceError(cause);
            return null;
        } finally {
            if (!silent && gen === generation) loading.value = false;
        }
    }

    useRealtimeSubscription({
        projectId: () => project.value?.id || String(route.params.projectId ?? ''),
        eventTypes: ['analysis.completed', 'repository.updated'],
        debounceMs: 250,
        onEvent: async () => {
            if (!project.value) return;
            await loadContext(true);
            realtimeVersion.value++;
        },
    });

    return { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion, canAnalyze, canExport };
}
