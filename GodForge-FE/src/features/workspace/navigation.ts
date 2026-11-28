import type { Organization, Project } from '@/api/workspace/workspace.models';
import { hasProjectRole, managesProject } from './projectWorkspace';

export type Layout = 'dashboard' | 'management' | 'editor' | 'canvas' | 'settings';
type Scope = 'global' | 'organization' | 'project' | 'account';
type Access = 'orgAdmin' | 'projectRole' | 'projectManager';
function item(name: string, label: string, icon: string, scope: Scope, group: string, layout: Layout, access?: Access, revision = false) {
    return { name, label: 'common.nav.' + label, icon: 'bi-' + icon, scope, group, layout, access, revision };
}
export const destinations = [
    item('dashboard','home','house','global','workspace','dashboard'),
    item('myProjects','myProjects','folder2-open','global','workspace','management'),
    item('organizations','organizations','buildings','global','workspace','management'),
    item('organizationOverview','overview','building','organization','workspace','dashboard'),
    item('organizationProjects','projects','folder2','organization','workspace','management'),
    item('organizationMembers','members','people','organization','workspace','management'),
    item('organizationInvitations','invitations','envelope','organization','workspace','management','orgAdmin'),
    item('organizationSettings','settings','gear','organization','workspace','settings','orgAdmin'),
    item('projectDetail','overview','speedometer2','project','project','dashboard'),
    item('projectRepository','repository','git','project','explore','editor','projectRole',true),
    item('projectDependencyGraph','dependencyCanvas','diagram-3','project','explore','canvas','projectRole',true),
    item('projectScenes','sceneExplorer','boxes','project','explore','editor','projectRole',true),
    item('projectAssets','assetExplorer','images','project','explore','management','projectRole',true),
    item('projectHealth','health','heart-pulse','project','analyze','management','projectRole',true),
    item('projectFindings','findings','bug','project','analyze','management','projectRole',true),
    item('projectRevisions','revisions','clock-history','project','analyze','management','projectRole',true),
    item('projectAiAdvisory','aiAdvisory','stars','project','analyze','management','projectRole',true),
    item('projectAssetVault','assetVault','shield-lock','project','manage','management','projectRole'),
    item('projectJobs','jobsActivity','cpu','project','manage','management','projectRole'),
    item('projectReports','reports','file-earmark-bar-graph','project','manage','management','projectRole'),
    item('projectMembers','members','people','project','manage','management','projectRole'),
    item('projectSettings','settings','gear','project','manage','settings','projectManager'),
    item('accountSessions','securitySessions','shield-check','account','account','settings'),
    item('accountPreferences','preferences','sliders','account','account','settings'),
];
export type Destination = typeof destinations[number];
export function permitted(item: Destination, org?: Organization, project?: Project) {
    if (item.scope === 'organization' && !org || item.scope === 'project' && (!org || project?.organizationId !== org.id)) return false;
    if (item.access === 'orgAdmin') return !!org && ['organizationOwner', 'organizationAdmin'].includes(org.currentUserRole);
    if (item.access === 'projectManager') return managesProject(project?.currentUserRole ?? '');
    if (item.access === 'projectRole') return hasProjectRole(project?.currentUserRole ?? '');
    return true;
}
