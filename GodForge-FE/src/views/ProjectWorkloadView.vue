<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import {
    deliveryApi,
    type ProjectDeliveryPolicy,
    type ProjectMemberDelegation,
    type TeamWorkload,
} from '@/api/delivery.api';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import { useWorkspaceContext } from '@/features/workspace/context';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import { workspaceError } from '@/features/workspace/workspaceState';
import { formatRoleLabel } from '@/i18n/labels';
import ResourceState from '@/components/workspace/ResourceState.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const route = useRoute();
const { t } = useI18n();
const context = useWorkspaceContext();

const orgId = computed(() => String(route.params.organizationId ?? ''));
const projectId = computed(() => String(route.params.projectId ?? ''));

const loading = ref(true);
const error = ref('');
const projectName = ref('');
const projectRole = ref('');
const projectActive = ref(true);

const perms = useProjectPermissions({
    role: () => projectRole.value,
    mutable: () => projectActive.value,
});

const workload = ref<TeamWorkload | null>(null);
const policy = ref<ProjectDeliveryPolicy | null>(null);
const delegations = ref<ProjectMemberDelegation[]>([]);
const members = ref<ProjectMember[]>([]);

const capacityDrafts = ref<Record<string, number>>({});
const skillsDrafts = ref<Record<string, string>>({});
const availabilityDrafts = ref<Record<string, string>>({});
const windowMode = ref<'default_week' | 'current_sprint' | 'next_sprint' | 'milestone'>('default_week');
const autoBranchesText = ref('');
const newDelegationUserId = ref('');
const newDelegationPermission = ref('workItems.accept');

const busy = ref(false);
const actionError = ref('');
const actionSuccess = ref('');

async function init() {
    loading.value = true;
    error.value = '';
    try {
        const resolved = await context.resolve(orgId.value, projectId.value);
        projectName.value = resolved.project.name;
        projectRole.value = resolved.project.currentUserRole;
        projectActive.value = resolved.project.status === 'active' && resolved.org.status === 'active';
        await reloadAll();
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        loading.value = false;
    }
}

async function reloadAll() {
    const [wlRes, polRes, delRes, memRes] = await Promise.all([
        perms.canReadWorkload.value ? deliveryApi.getWorkload(projectId.value, { windowMode: windowMode.value }).catch(() => ({ data: null })) : Promise.resolve({ data: null }),
        deliveryApi.getDeliveryPolicy(projectId.value).catch(() => ({ data: null })),
        deliveryApi.listDelegations(projectId.value).catch(() => ({ data: [] })),
        projectsApi.listMembers(projectId.value, { page: 1, pageSize: 100 }).catch(() => ({ data: [] })),
    ]);

    workload.value = wlRes.data;
    policy.value = polRes.data;
    delegations.value = delRes.data ?? [];
    members.value = memRes.data ?? [];

    if (workload.value) {
        const next: Record<string, number> = {};
        const nextSkills: Record<string, string> = {};
        const nextAvail: Record<string, string> = {};
        for (const m of workload.value.members) {
            next[m.userId] = m.weeklyCapacityEffort ?? 20;
            nextSkills[m.userId] = (m.skills ?? []).join(', ');
            nextAvail[m.userId] = m.availabilityStatus ?? 'available';
        }
        capacityDrafts.value = next;
        skillsDrafts.value = nextSkills;
        availabilityDrafts.value = nextAvail;
    }
    if (policy.value) {
        autoBranchesText.value = policy.value.autoAnalyzeBranches.join(', ');
    }
}

async function saveCapacity(userId: string) {
    if (!workload.value || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        const current = workload.value.members.find(m => m.userId === userId);
        const skills = (skillsDrafts.value[userId] ?? '').split(',').map(s => s.trim()).filter(Boolean);
        await deliveryApi.setMemberCapacity(projectId.value, userId, {
            weeklyCapacityEffort: Number(capacityDrafts.value[userId] ?? 0),
            unit: workload.value.estimationUnit,
            skills,
            availabilityStatus: availabilityDrafts.value[userId] || 'available',
            expectedVersion: current?.version,
        });
        actionSuccess.value = t('delivery.workload.capacitySaved');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function savePolicy() {
    if (!policy.value || busy.value) return;
    busy.value = true;
    actionError.value = '';
    actionSuccess.value = '';
    try {
        const branches = autoBranchesText.value.split(',').map(s => s.trim()).filter(Boolean);
        const res = await deliveryApi.updateDeliveryPolicy(projectId.value, {
            expectedVersion: policy.value.version,
            requiredApprovals: policy.value.requiredApprovals,
            requiredReviewerRoles: policy.value.requiredReviewerRoles,
            preventSelfApproval: policy.value.preventSelfApproval,
            requireResolvedDiscussions: policy.value.requireResolvedDiscussions,
            requireAnalysisChecks: policy.value.requireAnalysisChecks,
            blockOnCriticalFindings: policy.value.blockOnCriticalFindings,
            requireTargetBranchProtection: policy.value.requireTargetBranchProtection,
            invalidateApprovalsOnPush: policy.value.invalidateApprovalsOnPush,
            autoAnalyzeBranches: branches,
            autoAnalyzePullRequests: policy.value.autoAnalyzePullRequests,
            defaultCodeAcceptancePolicyJson: policy.value.defaultCodeAcceptancePolicyJson,
            defaultNonCodeAcceptancePolicyJson: policy.value.defaultNonCodeAcceptancePolicyJson,
            projectTimezone: policy.value.projectTimezone,
            estimationUnit: policy.value.estimationUnit,
            workItemKeyPrefix: policy.value.workItemKeyPrefix,
            allowSingleMemberSelfAcceptance: Boolean(policy.value.allowSingleMemberSelfAcceptance),
            dueSoonWindowDays: Number(policy.value.dueSoonWindowDays ?? 3),
        });
        policy.value = res.data;
        actionSuccess.value = t('delivery.workload.policySaved');
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function grantDelegation() {
    if (!newDelegationUserId.value || busy.value) return;
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.grantDelegation(projectId.value, {
            userId: newDelegationUserId.value,
            permissionKey: newDelegationPermission.value,
        });
        newDelegationUserId.value = '';
        actionSuccess.value = t('delivery.workload.delegationGranted');
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

async function revokeDelegation(id: string) {
    busy.value = true;
    actionError.value = '';
    try {
        await deliveryApi.revokeDelegation(projectId.value, id);
        await reloadAll();
    } catch (cause) { actionError.value = workspaceError(cause); } finally { busy.value = false; }
}

onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <div class="space-y-5">
            <div>
                <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">
                    {{ projectName }} · {{ t('delivery.workload.title') }}
                </h1>
                <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ t('delivery.workload.subtitle') }}</p>
            </div>

            <p v-if="actionError" role="alert" class="rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3.5 py-2 text-xs text-[var(--gf-danger)]">{{ actionError }}</p>
            <p v-if="actionSuccess" role="status" class="rounded-md border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-3.5 py-2 text-xs text-[var(--gf-success)]">{{ actionSuccess }}</p>

            <!-- Team Workload Table -->
            <section v-if="workload" class="workspace-panel space-y-3">
                <div class="flex flex-wrap items-center justify-between gap-2">
                    <div>
                        <h2 class="text-sm font-semibold">{{ t('delivery.workload.teamSection') }}</h2>
                        <p class="mt-0.5 text-[11px] text-[var(--gf-text-muted)]">{{ workload.capacityDisclosure }}</p>
                    </div>
                    <select v-model="windowMode" class="workspace-input !mt-0 w-44 text-xs" @change="reloadAll">
                        <option value="default_week">{{ t('delivery.workload.windowDefaultWeek') }}</option>
                        <option value="current_sprint">{{ t('delivery.workload.windowCurrentSprint') }}</option>
                        <option value="next_sprint">{{ t('delivery.workload.windowNextSprint') }}</option>
                        <option value="milestone">{{ t('delivery.workload.windowMilestone') }}</option>
                    </select>
                </div>
                <div class="overflow-x-auto">
                    <table class="w-full text-left text-xs">
                        <thead class="border-b border-[var(--gf-border)] text-[11px] uppercase text-[var(--gf-text-muted)]">
                            <tr>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.member') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.activeEffort') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.pendingReview') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.blocked') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.completed') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.reviews') }}</th>
                                <th class="pb-2 pr-3">{{ t('delivery.workload.capacityState') }}</th>
                                <th class="pb-2">{{ t('delivery.workload.weeklyCapacity') }}</th>
                            </tr>
                        </thead>
                        <tbody class="divide-y divide-[var(--gf-border)]">
                            <tr v-for="m in workload.members" :key="m.userId">
                                <td class="py-2.5 pr-3">
                                    <div class="font-medium text-[var(--gf-text)]">{{ m.displayName }}</div>
                                    <div class="text-[11px] text-[var(--gf-text-muted)]">{{ formatRoleLabel(m.role) }} · {{ m.activeItemCount }}</div>
                                </td>
                                <td class="py-2.5 pr-3 font-mono">{{ m.activeEffort }}</td>
                                <td class="py-2.5 pr-3 font-mono">{{ m.pendingReviewEffort }}</td>
                                <td class="py-2.5 pr-3 font-mono text-[var(--gf-danger)]">{{ m.blockedEffort }}</td>
                                <td class="py-2.5 pr-3 font-mono text-[var(--gf-success)]">{{ m.completedEffort }}</td>
                                <td class="py-2.5 pr-3 font-mono">{{ m.pendingReviewRequestCount }}</td>
                                <td class="py-2.5 pr-3">
                                    <GfBadge :tone="m.capacityState === 'overallocated' ? 'danger' : m.capacityState === 'fully_allocated' ? 'warning' : m.capacityState === 'available' ? 'success' : 'neutral'">
                                        {{ m.capacityState || 'unconfigured' }}
                                    </GfBadge>
                                    <div v-if="m.utilizationPercent != null" class="mt-0.5 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ m.utilizationPercent }}%</div>
                                </td>
                                <td class="py-2.5">
                                    <div v-if="perms.canManagePlans.value" class="flex flex-wrap items-center gap-1.5">
                                        <input v-model.number="capacityDrafts[m.userId]" type="number" min="0" step="1" class="workspace-input !mt-0 w-16 font-mono text-xs" />
                                        <select v-model="availabilityDrafts[m.userId]" class="workspace-input !mt-0 w-24 text-[11px]">
                                            <option value="available">available</option>
                                            <option value="limited">limited</option>
                                            <option value="away">away</option>
                                        </select>
                                        <input v-model="skillsDrafts[m.userId]" type="text" class="workspace-input !mt-0 w-28 text-[11px]" placeholder="skills" />
                                        <button type="button" class="workspace-button !py-0.5 text-[11px]" :disabled="busy" @click="saveCapacity(m.userId)">{{ t('common.actions.save') }}</button>
                                    </div>
                                    <span v-else class="font-mono">{{ m.capacityConfigured ? `${m.weeklyCapacityEffort} ${m.capacityUnit}` : '—' }}</span>
                                </td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </section>

            <!-- Delivery & Code Review Policy -->
            <section v-if="policy" class="workspace-panel space-y-4 text-xs">
                <h2 class="text-sm font-semibold">{{ t('delivery.workload.policySection') }}</h2>
                <div class="grid gap-3 md:grid-cols-3">
                    <label>{{ t('delivery.workload.requiredApprovals') }}<input v-model.number="policy.requiredApprovals" type="number" min="0" max="10" class="workspace-input mt-1 text-xs" :disabled="!perms.canUpdateProject.value" /></label>
                    <label>{{ t('delivery.workload.keyPrefix') }}<input v-model="policy.workItemKeyPrefix" type="text" maxlength="8" class="workspace-input mt-1 font-mono uppercase text-xs" :disabled="!perms.canUpdateProject.value" /></label>
                    <label>{{ t('delivery.workload.estimationUnit') }}
                        <select v-model="policy.estimationUnit" class="workspace-input mt-1 text-xs" :disabled="!perms.canUpdateProject.value">
                            <option value="points">points</option>
                            <option value="hours">hours</option>
                            <option value="days">days</option>
                            <option value="count">count</option>
                        </select>
                    </label>
                    <label>{{ t('delivery.planning.timezone') }}<input v-model="policy.projectTimezone" type="text" class="workspace-input mt-1 font-mono text-xs" :disabled="!perms.canUpdateProject.value" /></label>
                    <label class="md:col-span-2">{{ t('delivery.workload.autoAnalyzeBranches') }}<input v-model="autoBranchesText" type="text" class="workspace-input mt-1 font-mono text-xs" placeholder="main, develop, feature/*" :disabled="!perms.canUpdateProject.value" /></label>
                </div>

                <div class="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
                    <label class="inline-flex items-center gap-2"><input v-model="policy.preventSelfApproval" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.preventSelfApproval') }}</label>
                    <label class="inline-flex items-center gap-2"><input v-model="policy.requireResolvedDiscussions" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.requireResolvedDiscussions') }}</label>
                    <label class="inline-flex items-center gap-2"><input v-model="policy.requireAnalysisChecks" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.requireAnalysisChecks') }}</label>
                    <label class="inline-flex items-center gap-2"><input v-model="policy.blockOnCriticalFindings" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.blockOnCritical') }}</label>
                    <label class="inline-flex items-center gap-2"><input v-model="policy.invalidateApprovalsOnPush" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.invalidateOnPush') }}</label>
                    <label class="inline-flex items-center gap-2"><input v-model="policy.autoAnalyzePullRequests" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.autoAnalyzePrs') }}</label>
                    <label class="inline-flex items-center gap-2 sm:col-span-2 lg:col-span-3"><input v-model="policy.allowSingleMemberSelfAcceptance" type="checkbox" :disabled="!perms.canUpdateProject.value" /> {{ t('delivery.workload.allowSingleMemberSelfAcceptance') }}</label>
                </div>

                <div v-if="perms.canUpdateProject.value">
                    <button type="button" class="gf-btn-primary text-xs" :disabled="busy" @click="savePolicy">{{ t('common.actions.save') }}</button>
                </div>
            </section>

            <!-- Owner Delegations -->
            <section class="workspace-panel space-y-3 text-xs">
                <h2 class="text-sm font-semibold">{{ t('delivery.workload.delegationsSection') }}</h2>
                <div v-if="projectRole === 'projectOwner' && projectActive" class="flex flex-wrap gap-2">
                    <select v-model="newDelegationUserId" class="workspace-input !mt-0 w-48 text-xs">
                        <option value="">{{ t('delivery.workload.selectMember') }}</option>
                        <option v-for="m in members" :key="m.userId" :value="m.userId">{{ m.displayName }} ({{ formatRoleLabel(m.role) }})</option>
                    </select>
                    <select v-model="newDelegationPermission" class="workspace-input !mt-0 w-48 font-mono text-xs">
                        <option value="workItems.accept">workItems.accept</option>
                        <option value="workItems.selectReviewer">workItems.selectReviewer</option>
                        <option value="workItems.selectAcceptanceOwner">workItems.selectAcceptanceOwner</option>
                        <option value="workItems.manageEstimates">workItems.manageEstimates</option>
                        <option value="workItems.managePlanScope">workItems.managePlanScope</option>
                        <option value="workItems.manageGovernance">workItems.manageGovernance</option>
                        <option value="workItems.cancel">workItems.cancel</option>
                        <option value="plans.manage">plans.manage</option>
                        <option value="milestones.manage">milestones.manage</option>
                        <option value="pullRequests.merge">pullRequests.merge</option>
                        <option value="workload.read">workload.read</option>
                    </select>
                    <button type="button" class="gf-btn-primary text-xs" :disabled="!newDelegationUserId || busy" @click="grantDelegation">{{ t('delivery.workload.grantBtn') }}</button>
                </div>
                <ul class="space-y-1.5">
                    <li v-for="d in delegations" :key="d.id" class="flex items-center justify-between rounded bg-[var(--gf-canvas)] px-3 py-2">
                        <span><strong>{{ d.userDisplayName }}</strong> · <GfBadge tone="brand">{{ d.permissionKey }}</GfBadge></span>
                        <button v-if="projectRole === 'projectOwner' && projectActive" type="button" class="text-[var(--gf-danger)] hover:underline" @click="revokeDelegation(d.id)">{{ t('delivery.workload.revokeBtn') }}</button>
                    </li>
                    <li v-if="delegations.length === 0" class="text-[var(--gf-text-muted)]">{{ t('delivery.workload.noDelegations') }}</li>
                </ul>
            </section>
        </div>
    </ResourceState>
</template>
