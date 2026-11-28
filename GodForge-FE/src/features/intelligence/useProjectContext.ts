import { computed, onScopeDispose, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import type { Organization, Project } from '@/api/workspace/workspace.models';
import type { RevisionSummary } from '@/api/intelligence.api';
import { revisionQuery, useWorkspaceContext } from '@/features/workspace/context';
import { hasProjectRole } from '@/features/workspace/projectWorkspace';
import { WorkspaceUnavailable, workspaceError } from '@/features/workspace/workspaceState';

export function useProjectIntelligenceContext(withRevisions = true) {
    const route = useRoute();
    const router = useRouter();
    const context = useWorkspaceContext();
    const org = ref<Organization | null>(null);
    const project = ref<Project | null>(null);
    const revisions = ref<RevisionSummary[]>([]);
    const selectedCommit = computed({
        get: () => project.value ? revisionQuery(route.query) || revisions.value[0]?.commitSha || '' : '',
        set: (commit: string) => { void router.push({ path: route.path, query: { ...route.query, commit, commitSha: undefined } }); },
    });
    const loading = ref(true);
    const error = ref('');
    let generation = 0;
    onScopeDispose(() => { generation++; });
    async function loadContext() {
        const gen = ++generation;
        loading.value = true;
        error.value = '';
        try {
            const pair = await context.resolve(String(route.params.organizationId), String(route.params.projectId));
            if (!hasProjectRole(pair.project.currentUserRole)) throw new WorkspaceUnavailable();
            const snapshots = withRevisions ? (await context.revisions.get(pair.project.id)).data : [];
            if (gen !== generation) return null;
            revisions.value = snapshots ?? [];
            org.value = pair.org;
            project.value = pair.project;
            return { ...pair, revisions: revisions.value, commitSha: selectedCommit.value };
        } catch (cause) {
            if (gen === generation) error.value = workspaceError(cause);
            return null;
        } finally { if (gen === generation) loading.value = false; }
    }
    return { org, project, revisions, selectedCommit, loading, error, loadContext };
}
