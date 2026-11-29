import { describe, expect, it } from 'vitest';
import {
    isProjectRole,
    permissionsForRole,
    projectPermissions,
    roleHasPermission,
} from './permissions';

/**
 * The frontend permission table MUST mirror the backend
 * `RolePermissions.GetPermissionsForRole` map exactly. These tests lock the mapping so
 * a divergence is caught in CI instead of surfacing as a 403 in production.
 */
describe('frontend project permission table', () => {
    it('grants every common read permission to every role', () => {
        const common = [
            projectPermissions.projectsRead,
            projectPermissions.projectMembersRead,
            projectPermissions.repositoryRead,
            projectPermissions.revisionsRead,
            projectPermissions.analysisRead,
            projectPermissions.jobsRead,
            projectPermissions.activityRead,
            projectPermissions.assetsReadPublic,
        ] as const;
        for (const role of ['viewer', 'reviewer', 'developer', 'maintainer', 'projectOwner']) {
            for (const permission of common) {
                expect(roleHasPermission(role, permission)).toBe(true);
            }
        }
    });

    it('gives a viewer read-only access with no write permission', () => {
        expect(roleHasPermission('viewer', projectPermissions.analysisTrigger)).toBe(false);
        expect(roleHasPermission('viewer', projectPermissions.repositoryPush)).toBe(false);
        expect(roleHasPermission('viewer', projectPermissions.assetsUpload)).toBe(false);
        expect(roleHasPermission('viewer', projectPermissions.findingsResolve)).toBe(false);
        expect(roleHasPermission('viewer', projectPermissions.reportsExport)).toBe(false);
        expect(roleHasPermission('viewer', projectPermissions.projectMembersAdd)).toBe(false);
    });

    it('lets a reviewer comment, assign, resolve and export', () => {
        expect(roleHasPermission('reviewer', projectPermissions.findingsComment)).toBe(true);
        expect(roleHasPermission('reviewer', projectPermissions.findingsAssign)).toBe(true);
        expect(roleHasPermission('reviewer', projectPermissions.findingsResolve)).toBe(true);
        expect(roleHasPermission('reviewer', projectPermissions.reportsExport)).toBe(true);
        // A reviewer must NOT be able to push, upload assets, or manage the project.
        expect(roleHasPermission('reviewer', projectPermissions.repositoryPush)).toBe(false);
        expect(roleHasPermission('reviewer', projectPermissions.assetsUpload)).toBe(false);
        expect(roleHasPermission('reviewer', projectPermissions.projectsUpdate)).toBe(false);
        expect(roleHasPermission('reviewer', projectPermissions.findingsSuppress)).toBe(false);
    });

    it('lets a developer push, sync, trigger analysis, upload assets and export', () => {
        expect(roleHasPermission('developer', projectPermissions.repositoryPush)).toBe(true);
        expect(roleHasPermission('developer', projectPermissions.repositorySync)).toBe(true);
        expect(roleHasPermission('developer', projectPermissions.analysisTrigger)).toBe(true);
        expect(roleHasPermission('developer', projectPermissions.jobsCancel)).toBe(true);
        expect(roleHasPermission('developer', projectPermissions.assetsUpload)).toBe(true);
        expect(roleHasPermission('developer', projectPermissions.reportsExport)).toBe(true);
        // A developer must NOT be able to administer the repository or the project.
        expect(roleHasPermission('developer', projectPermissions.repositoryManage)).toBe(false);
        expect(roleHasPermission('developer', projectPermissions.assetsManagePolicy)).toBe(false);
        expect(roleHasPermission('developer', projectPermissions.projectsUpdate)).toBe(false);
        expect(roleHasPermission('developer', projectPermissions.projectMembersAdd)).toBe(false);
    });

    it('lets a maintainer manage the repository, policy, members and findings', () => {
        expect(roleHasPermission('maintainer', projectPermissions.repositoryManage)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.assetsManagePolicy)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.projectMembersAdd)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.projectMembersUpdateRole)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.projectMembersRemove)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.findingsSuppress)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.projectsUpdate)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.analysisManage)).toBe(true);
        expect(roleHasPermission('maintainer', projectPermissions.projectAuditRead)).toBe(true);
        // Only the project owner may delete the project or transfer ownership.
        expect(roleHasPermission('maintainer', projectPermissions.projectsDelete)).toBe(false);
        expect(roleHasPermission('maintainer', projectPermissions.projectMembersTransferOwnership)).toBe(false);
    });

    it('lets a project owner do everything a maintainer can, plus delete and transfer', () => {
        expect(roleHasPermission('projectOwner', projectPermissions.repositoryManage)).toBe(true);
        expect(roleHasPermission('projectOwner', projectPermissions.projectsDelete)).toBe(true);
        expect(roleHasPermission('projectOwner', projectPermissions.projectMembersTransferOwnership)).toBe(true);
        expect(roleHasPermission('projectOwner', projectPermissions.assetsManagePolicy)).toBe(true);
    });

    it('grants nothing to an unknown or absent role', () => {
        expect(roleHasPermission('', projectPermissions.projectsRead)).toBe(false);
        expect(roleHasPermission('administrator', projectPermissions.projectsRead)).toBe(false);
        expect(roleHasPermission(undefined, projectPermissions.projectsRead)).toBe(false);
        expect(roleHasPermission(null, projectPermissions.projectsRead)).toBe(false);
        expect(permissionsForRole('administrator').size).toBe(0);
        expect(permissionsForRole(undefined).size).toBe(0);
    });

    it('never grants a protected-asset read permission at the role level', () => {
        // `assets.readProtected` is a RESOURCE-scoped grant recorded per asset, not a
        // role-level capability. It must therefore never appear in a role's permission
        // set, otherwise the UI would imply blanket protected-asset access.
        for (const role of ['viewer', 'reviewer', 'developer', 'maintainer', 'projectOwner']) {
            expect(roleHasPermission(role, projectPermissions.assetsReadProtected)).toBe(false);
        }
    });

    it('recognises exactly the five project roles', () => {
        expect(isProjectRole('projectOwner')).toBe(true);
        expect(isProjectRole('maintainer')).toBe(true);
        expect(isProjectRole('developer')).toBe(true);
        expect(isProjectRole('reviewer')).toBe(true);
        expect(isProjectRole('viewer')).toBe(true);
        expect(isProjectRole('organizationOwner')).toBe(false);
        expect(isProjectRole('')).toBe(false);
    });
});
