/**
 * Canonical frontend authorization model.
 *
 * This module is the SINGLE source of truth for what a project role may do in the
 * browser. It mirrors the backend `RolePermissions.GetPermissionsForRole` table
 * exactly, so the UI never offers an affordance the API would reject, and never hides
 * an affordance the API would allow.
 *
 * IMPORTANT: this is a UX affordance layer, NOT a security boundary. The backend
 * remains the sole authority. The goal is to eliminate the drift where individual
 * views hand-rolled their own role checks (e.g. `['projectOwner','maintainer',
 * 'developer'].includes(role)`) and silently disagreed with the server.
 */

/** Permission identifiers. Must match `GodForge.Application.Common.Security.Permissions`. */
export const projectPermissions = {
    projectsRead: 'projects.read',
    projectsCreate: 'projects.create',
    projectsUpdate: 'projects.update',
    projectsArchive: 'projects.archive',
    projectsRestore: 'projects.restore',
    projectsDelete: 'projects.delete',
    projectMembersRead: 'projectMembers.read',
    projectMembersAdd: 'projectMembers.add',
    projectMembersUpdateRole: 'projectMembers.updateRole',
    projectMembersRemove: 'projectMembers.remove',
    projectMembersTransferOwnership: 'projectMembers.transferOwnership',
    repositoryRead: 'repositories.read',
    repositoryManage: 'repositories.manage',
    repositoryPush: 'repositories.push',
    repositorySync: 'repositories.sync',
    revisionsRead: 'revisions.read',
    analysisTrigger: 'analysis.trigger',
    analysisRead: 'analysis.read',
    analysisManage: 'analysis.manage',
    jobsRead: 'jobs.read',
    jobsCancel: 'jobs.cancel',
    activityRead: 'activity.read',
    notificationsRead: 'notifications.read',
    settingsUpdate: 'settings.update',
    findingsComment: 'findings.comment',
    findingsAssign: 'findings.assign',
    findingsResolve: 'findings.resolve',
    findingsSuppress: 'findings.suppress',
    assetsReadPublic: 'assets.readPublic',
    assetsReadProtected: 'assets.readProtected',
    assetsUpload: 'assets.upload',
    assetsManagePolicy: 'assets.managePolicy',
    reportsExport: 'reports.export',
    projectAuditRead: 'projectAudit.read',
} as const;

export type ProjectPermission = (typeof projectPermissions)[keyof typeof projectPermissions];

export const projectRoles = ['projectOwner', 'maintainer', 'developer', 'reviewer', 'viewer'] as const;
export type ProjectRole = (typeof projectRoles)[number];

const commonRead: readonly ProjectPermission[] = [
    projectPermissions.projectsRead,
    projectPermissions.projectMembersRead,
    projectPermissions.repositoryRead,
    projectPermissions.revisionsRead,
    projectPermissions.analysisRead,
    projectPermissions.jobsRead,
    projectPermissions.activityRead,
    projectPermissions.assetsReadPublic,
];

/**
 * Role → permission map. MUST stay byte-for-byte equivalent to the backend
 * `RolePermissions.GetPermissionsForRole` table.
 */
const rolePermissionMap: Readonly<Record<ProjectRole, ReadonlySet<ProjectPermission>>> = {
    viewer: new Set(commonRead),
    reviewer: new Set([
        ...commonRead,
        projectPermissions.findingsComment,
        projectPermissions.findingsAssign,
        projectPermissions.findingsResolve,
        projectPermissions.reportsExport,
    ]),
    developer: new Set([
        ...commonRead,
        projectPermissions.repositoryPush,
        projectPermissions.repositorySync,
        projectPermissions.analysisTrigger,
        projectPermissions.jobsCancel,
        projectPermissions.findingsComment,
        projectPermissions.findingsAssign,
        projectPermissions.findingsResolve,
        projectPermissions.assetsUpload,
        projectPermissions.reportsExport,
    ]),
    maintainer: new Set([
        ...commonRead,
        projectPermissions.projectsUpdate,
        projectPermissions.projectsArchive,
        projectPermissions.projectsRestore,
        projectPermissions.projectMembersAdd,
        projectPermissions.projectMembersUpdateRole,
        projectPermissions.projectMembersRemove,
        projectPermissions.repositoryManage,
        projectPermissions.repositoryPush,
        projectPermissions.repositorySync,
        projectPermissions.analysisTrigger,
        projectPermissions.analysisManage,
        projectPermissions.jobsCancel,
        projectPermissions.settingsUpdate,
        projectPermissions.findingsComment,
        projectPermissions.findingsAssign,
        projectPermissions.findingsResolve,
        projectPermissions.findingsSuppress,
        projectPermissions.assetsUpload,
        projectPermissions.assetsManagePolicy,
        projectPermissions.reportsExport,
        projectPermissions.projectAuditRead,
    ]),
    projectOwner: new Set([
        ...commonRead,
        projectPermissions.projectsUpdate,
        projectPermissions.projectsArchive,
        projectPermissions.projectsRestore,
        projectPermissions.projectsDelete,
        projectPermissions.projectMembersAdd,
        projectPermissions.projectMembersUpdateRole,
        projectPermissions.projectMembersRemove,
        projectPermissions.projectMembersTransferOwnership,
        projectPermissions.repositoryManage,
        projectPermissions.repositoryPush,
        projectPermissions.repositorySync,
        projectPermissions.analysisTrigger,
        projectPermissions.analysisManage,
        projectPermissions.jobsCancel,
        projectPermissions.settingsUpdate,
        projectPermissions.findingsComment,
        projectPermissions.findingsAssign,
        projectPermissions.findingsResolve,
        projectPermissions.findingsSuppress,
        projectPermissions.assetsUpload,
        projectPermissions.assetsManagePolicy,
        projectPermissions.reportsExport,
        projectPermissions.projectAuditRead,
    ]),
};

export function isProjectRole(role: string | undefined | null): role is ProjectRole {
    return !!role && (projectRoles as readonly string[]).includes(role);
}

/** True when the role grants the permission. Unknown roles grant nothing. */
export function roleHasPermission(role: string | undefined | null, permission: ProjectPermission): boolean {
    if (!isProjectRole(role)) return false;
    return rolePermissionMap[role].has(permission);
}

/** The effective permission set for a role. Unknown roles get an empty set. */
export function permissionsForRole(role: string | undefined | null): ReadonlySet<ProjectPermission> {
    if (!isProjectRole(role)) return new Set<ProjectPermission>();
    return rolePermissionMap[role];
}
