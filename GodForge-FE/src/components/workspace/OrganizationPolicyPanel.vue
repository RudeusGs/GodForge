<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { onScopeDispose, ref, watch } from 'vue';
import { settingsApi, type OrganizationPolicy } from '@/api/settings.api';
import { extractErrorCode, extractStatus, workspaceError } from '@/features/workspace/workspaceState';
const props = defineProps<{ organizationId: string; mutable: boolean }>();
const policy = ref<OrganizationPolicy>();
const allowed = ref(false);
const loading = ref(false);
const busy = ref(false);
const error = ref('');
const success = ref('');
const needsReconciliation = ref(false);
const forbidden = ref(false);
let generation = 0;
let disposed = false;
onScopeDispose(() => { disposed = true; generation++; });
const current = (request: number) => !disposed && request === generation;
async function reconcile(id: string, request: number, message: string, submittedVersion?: number) {
    needsReconciliation.value = true;
    error.value = message;
    try {
        const result = (await settingsApi.getPolicy(id)).data;
        if (!current(request)) return;
        policy.value = result;
        needsReconciliation.value = false;
        forbidden.value = false; // This read also requires current organization administration permission.
        if (submittedVersion !== undefined && result.version > submittedVersion && result.aiAdvisoryAllowed === allowed.value) {
            error.value = '';
            success.value = messageCatalog.global.t('feedback.theCurrentPolicyMatchesYourRequestedValues');
        } else {
            error.value = `${message} Latest policy version ${result.version} loaded; your edits are retained. Review and save deliberately to resubmit.`;
        }
    } catch {
        if (current(request)) error.value = `${message} Current policy could not be loaded. Load current capability policy before retrying; your edits are retained.`;
    }
}
async function load() {
    if (busy.value || loading.value) return;
    const request = ++generation;
    const id = props.organizationId;
    loading.value = true; error.value = ''; success.value = '';
    try {
        if (needsReconciliation.value) {
            await reconcile(id, request, messageCatalog.global.t('feedback.thePreviousSaveOutcomeIsUnknown'));
        } else {
            const result = (await settingsApi.getPolicy(id)).data;
            if (current(request)) { policy.value = result; allowed.value = result.aiAdvisoryAllowed; forbidden.value = false; }
        }
    } catch (cause) { if (current(request)) error.value = workspaceError(cause); }
    finally { if (current(request)) loading.value = false; }
}
async function save() {
    if (!policy.value || busy.value || loading.value || !props.mutable || needsReconciliation.value || forbidden.value || allowed.value === policy.value.aiAdvisoryAllowed) return;
    const request = ++generation;
    const id = props.organizationId;
    const input = { aiAdvisoryAllowed: allowed.value, version: policy.value.version };
    busy.value = true; error.value = ''; success.value = '';
    try {
        const result = (await settingsApi.updatePolicy(id, input)).data;
        if (current(request)) { policy.value = result; allowed.value = result.aiAdvisoryAllowed; success.value = messageCatalog.global.t('feedback.organizationPolicySaved'); }
    } catch (cause) {
        if (!current(request)) return;
        const code = extractErrorCode(cause);
        const status = extractStatus(cause);
        if (code === 'CONCURRENCY_CONFLICT') {
            await reconcile(id, request, messageCatalog.global.t('feedback.thePolicyChangedByAnotherAdministrator'));
        } else if (code === 'SECURITY_FORBIDDEN' || status === 403 || status === 401 || status === 404) {
            forbidden.value = true;
            error.value = workspaceError(cause);
        } else if (status !== undefined && status >= 400 && status < 500 && status !== 408) {
            error.value = workspaceError(cause);
        } else {
            await reconcile(id, request, messageCatalog.global.t('feedback.theSaveOutcomeIsUnknownBecauseThe'), input.version);
        }
    } finally { if (current(request)) busy.value = false; }
}
watch(() => props.organizationId, () => {
    generation++; policy.value = undefined; allowed.value = false;
    busy.value = false; loading.value = false; needsReconciliation.value = false; forbidden.value = false;
    void load();
}, { immediate: true });
</script>
<template>
    <section class="workspace-panel my-5" :aria-label="$t('ui.capabilityPolicy')">
        <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ $t('ui.capabilityPolicy') }}</h2>
        <p class="my-2.5 text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.restrictionsApplyToEveryProjectAndNever') }}</p>
        <p v-if="loading" role="status" class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.loadingCapabilityPolicy') }}</p>
        <p v-if="error" role="alert" class="my-2 rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3 py-2 text-xs text-[var(--gf-danger)]">{{ error }}</p>
        <p v-if="success" role="status" class="my-2 rounded-lg border border-[var(--gf-success)]/40 bg-[var(--gf-success-soft)] px-3 py-2 text-xs text-[var(--gf-success)]">{{ success }}</p>
        <form v-if="policy" class="space-y-4" @submit.prevent="save"><fieldset :disabled="busy || loading || !mutable" class="space-y-3.5 text-sm">
            <label class="flex items-center gap-3"><input v-model="allowed" type="checkbox" /> {{ $t('ui.allowProjectAiAdvisoryPreference') }}</label>
            <p class="text-xs text-[var(--gf-text-secondary)]">{{ $t('ui.platformAiCapability') }} <strong class="font-mono text-[var(--gf-text)]">{{ policy.platformAiAdvisoryAllowed ? 'available' : 'disabled' }}</strong> {{ $t('ui.policyVersion') }} {{ policy.version }}</p>
            <p v-if="!policy.platformAiAdvisoryAllowed" class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.platformRestrictionAlwaysWinsIncludingWhenOrganization') }}</p>
            <button class="gf-btn-primary text-xs" :disabled="needsReconciliation || forbidden || allowed === policy.aiAdvisoryAllowed">{{ $t('ui.saveCapabilityPolicy') }}</button>
        </fieldset></form>
        <button class="workspace-button mt-3 text-xs" :disabled="busy || loading" @click="load">{{ $t('ui.loadCurrentCapabilityPolicy') }}</button>
    </section>
</template>
