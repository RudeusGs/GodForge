import type { Organization, Project } from '@/api/workspace/workspace.models';
import { hasProjectRole, managesProject } from './projectWorkspace';

export type Layout = 'dashboard' | 'management' | 'editor' | 'canvas' | 'settings';
type Scope = 'global' | 'organization' | 'project' | 'account';
type Access = 'orgAdmin' | 'projectRole' | 'projectManager';

/**
 * Sidebar information architecture.
 *
 * The rail is organised by *user intent* rather than by backend module:
 *
 *   workspace  – where am I and what do I own
 *   explore    – the code and the resources (Repository, Canvas, Scenes, Assets)
 *   quality    – what is wrong and what changed
 *   manage     – who can do what, and what is running
 *
 * `hidden` destinations stay routable (deep links, notifications, command palette)
 * but are no longer given a permanent rail slot, because a permanent slot implies
 * a top-level task. AI Advisory is the clear example: it is an analysis *action*,
 * not a place, so it lives in the floating assistant and in the Health/Findings
 * contextual links. Protected Assets is a facet of the Repository, not a separate
 * cloud-storage product, so it is reached through the Repository.
 */
function item(name: string, label: string, icon: string, scope: Scope, group: string, layout: Layout, access?: Access, revision = false, hidden = false) {
    return { name, label: 'common.nav.' + label, icon: 'bi-' + icon, scope, group, layout, access, revision, hidden };
}

export const destinations = [
    // ── Workspace ─────────────────────────────────────────────────────────────
    item('dashboard', 'home', 'house', 'global', 'workspace', 'dashboard'),
    item('myWork', 'myWork', 'check2-square', 'global', 'workspace', 'management'),
    item('notifications', 'notifications', 'bell', 'global', 'workspace', 'management'),
    item('myProjects', 'myProjects', 'folder2-open', 'global', 'workspace', 'management'),
    item('organizations', 'organizations', 'buildings', 'global', 'workspace', 'management'),

    // ── Organization ──────────────────────────────────────────────────────────
    item('organizationOverview', 'overview', 'building', 'organization', 'workspace', 'dashboard'),
    item('organizationProjects', 'projects', 'folder2', 'organization', 'workspace', 'management'),
    item('organizationMembers', 'members', 'people', 'organization', 'manage', 'management'),
    item('organizationInvitations', 'invitations', 'envelope', 'organization', 'manage', 'management', 'orgAdmin'),
    item('organizationSettings', 'settings', 'gear', 'organization', 'manage', 'settings', 'orgAdmin'),

    // ── Project ───────────────────────────────────────────────────────────────
    item('projectDetail', 'overview', 'speedometer2', 'project', 'project', 'dashboard'),

    // Delivery — plans, work items, code review & workload
    item('projectWorkItems', 'workItems', 'kanban', 'project', 'delivery', 'management', 'projectRole'),
    item('projectPullRequests', 'pullRequests', 'git', 'project', 'delivery', 'management', 'projectRole'),
    item('projectPlanning', 'planningRoadmap', 'calendar3-range', 'project', 'delivery', 'management', 'projectRole'),
    item('projectWorkload', 'workloadPolicy', 'sliders2', 'project', 'delivery', 'management', 'projectRole'),

    // Explore — code & resources
    item('projectRepository', 'repository', 'git', 'project', 'explore', 'editor', 'projectRole', true),
    item('projectDependencyGraph', 'dependencyCanvas', 'diagram-3', 'project', 'explore', 'canvas', 'projectRole', true, true),
    item('projectScenes', 'sceneExplorer', 'boxes', 'project', 'explore', 'editor', 'projectRole', true),
    item('projectCodeIntelligence', 'codeIntelligence', 'braces-asterisk', 'project', 'explore', 'editor', 'projectRole', true),
    item('projectAssets', 'assetExplorer', 'images', 'project', 'explore', 'management', 'projectRole', true),

    // Quality — what is wrong & what changed
    item('projectHealth', 'health', 'heart-pulse', 'project', 'quality', 'management', 'projectRole', true),
    item('projectFindings', 'findings', 'bug', 'project', 'quality', 'management', 'projectRole', true),
    item('projectRevisions', 'revisions', 'clock-history', 'project', 'quality', 'management', 'projectRole', true),

    // Manage — access, operations & reporting
    item('projectMembers', 'members', 'people', 'project', 'manage', 'management', 'projectRole'),
    item('projectJobs', 'jobsActivity', 'cpu', 'project', 'manage', 'management', 'projectRole'),
    item('projectReports', 'reports', 'file-earmark-bar-graph', 'project', 'manage', 'management', 'projectRole'),
    item('projectSettings', 'settings', 'gear', 'project', 'manage', 'settings', 'projectManager'),

    // Reachable but not given a permanent rail slot.
    item('projectAssetVault', 'assetVault', 'shield-lock', 'project', 'explore', 'management', 'projectRole', false, true),
    item('projectAiAdvisory', 'aiAdvisory', 'stars', 'project', 'quality', 'management', 'projectRole', true, true),

    // ── Account ───────────────────────────────────────────────────────────────
    item('accountProfile', 'profile', 'person-circle', 'account', 'account', 'management'),
    item('accountSessions', 'securitySessions', 'shield-check', 'account', 'account', 'settings'),
    item('accountPreferences', 'preferences', 'sliders', 'account', 'account', 'settings'),
];

export type Destination = typeof destinations[number];

/** Destinations that receive a permanent navigation slot. */
export const railedDestinations = destinations.filter(d => !d.hidden);

export function permitted(item: Destination, org?: Organization, project?: Project) {
    if (item.scope === 'organization' && !org || item.scope === 'project' && (!org || project?.organizationId !== org.id)) return false;
    if (item.access === 'orgAdmin') return !!org && ['organizationOwner', 'organizationAdmin'].includes(org.currentUserRole);
    if (item.access === 'projectManager') return managesProject(project?.currentUserRole ?? '');
    if (item.access === 'projectRole') return hasProjectRole(project?.currentUserRole ?? '');
    return true;
}

/**
 * The set of destinations a given actor may reach. Used by the command palette and
 * by the shell to decide whether a destination should be offered at all.
 */
export function permittedDestinations(org?: Organization, project?: Project) {
    return destinations.filter(d => permitted(d, org, project));
}
