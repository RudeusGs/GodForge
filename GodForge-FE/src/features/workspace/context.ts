import { inject, type InjectionKey } from 'vue';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { projectsApi } from '@/api/workspace/projects.api';
import { intelligenceApi } from '@/api/intelligence.api';
import { WorkspaceUnavailable } from './workspaceState';

// One entry per resource inside the current shell. Concurrent consumers share even the first request.
function currentRequest<T>(fetch: (id: string) => Promise<T>) {
    let entry: { id: string; promise: Promise<T> } | undefined;
    function get(id: string) {
        if (entry?.id === id) return entry.promise;
        const promise = fetch(id).catch(error => {
            if (entry?.promise === promise) entry = undefined;
            throw error;
        });
        entry = { id, promise };
        return promise;
    }
    return { get, clear: () => { entry = undefined; } };
}

export function createWorkspaceContext() {
    const organization = currentRequest(organizationsApi.get);
    const project = currentRequest(projectsApi.get);
    const revisions = currentRequest((id: string) => intelligenceApi.listRevisions(id, { page: 1, pageSize: 50 }));
    const rememberedRevisions = new Map<string, { commit: string; branch?: string }>();
    function rememberRevision(projectId: string, commit?: string | null, branch?: string | null) {
        if (!projectId) return;
        const cleanCommit = (commit ?? '').trim();
        const cleanBranch = (branch ?? '').trim();
        if (!cleanCommit && !cleanBranch) return;
        const prev = rememberedRevisions.get(projectId);
        rememberedRevisions.set(projectId, {
            commit: cleanCommit || prev?.commit || '',
            branch: cleanBranch || prev?.branch,
        });
    }
    function getRememberedRevision(projectId: string) {
        return projectId ? rememberedRevisions.get(projectId) : undefined;
    }
    function clearProject() { project.clear(); revisions.clear(); }
    async function resolve(organizationId: string, projectId: string) {
        const proj = await project.get(projectId);
        if (proj.data.organizationId !== organizationId) throw new WorkspaceUnavailable();
        const org = await organization.get(organizationId);
        return { org: org.data, project: proj.data };
    }
    return {
        organization,
        revisions,
        resolve,
        clearProject,
        rememberRevision,
        getRememberedRevision,
        clear() { organization.clear(); clearProject(); rememberedRevisions.clear(); },
    };
}

export const workspaceContextKey: InjectionKey<ReturnType<typeof createWorkspaceContext>> = Symbol('workspace');
export const useWorkspaceContext = () => inject(workspaceContextKey, createWorkspaceContext, true);
export function revisionQuery(query: Record<string, unknown>): string {
    const value = query.commit || query.commitSha;
    return typeof value === 'string' ? value.trim() : '';
}
export function branchQuery(query: Record<string, unknown>): string {
    const value = query.branch;
    return typeof value === 'string' ? value.trim() : '';
}
