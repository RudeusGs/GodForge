<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { ref } from 'vue';
import {
    isValidOrganizationName,
    isValidProjectName,
    isValidWorkspaceSlug,
    ORGANIZATION_MAX_NAME_LENGTH,
    PROJECT_MAX_NAME_LENGTH,
    workspaceError,
    WORKSPACE_MAX_SLUG_LENGTH,
} from './workspaceState';
import type { ProjectInput } from '@/api/workspace/workspace.models';

const props = defineProps<{ kind: 'organization' | 'project'; submit: (input: ProjectInput, key: string) => Promise<void> }>();
const emit = defineEmits<{ created: [] }>();
const name = ref('');
const slug = ref('');
const description = ref('');
const visibility = ref<ProjectInput['visibility']>('private');
const pending = ref(false);
const error = ref('');
// Preserve the key for identical retries after an uncertain network outcome.
let previousPayload = '';
let key = '';
async function save() {
    if (pending.value) return;
    const input: ProjectInput = { name: name.value.trim(), slug: slug.value.trim(), description: description.value.trim() || null, visibility: visibility.value };
    const validName = props.kind === 'project' ? isValidProjectName(input.name) : isValidOrganizationName(input.name);
    if (!validName || !isValidWorkspaceSlug(input.slug)) {
        error.value = messageCatalog.global.t('feedback.enterANameAndALowercaseSlug');
        return;
    }
    const payload = JSON.stringify(input);
    if (payload !== previousPayload) { key = crypto.randomUUID(); previousPayload = payload; }
    pending.value = true;
    error.value = '';
    try { await props.submit(input, key); emit('created'); }
    catch (cause) { error.value = workspaceError(cause); }
    finally { pending.value = false; }
}
</script>
<template>
    <form class="workspace-panel space-y-4" :aria-label="`Create ${kind}`" :aria-busy="pending" @submit.prevent="save">
        <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ $t('ui.create') }} {{ kind }}</h2>
        <p v-if="error" role="alert" class="rounded-lg border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3 py-2 text-xs text-[var(--gf-danger)]">{{ error }}</p>
        <fieldset :disabled="pending" class="space-y-4 disabled:opacity-60">
            <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.name') }}<input v-model="name" class="workspace-input" required :maxlength="kind === 'project' ? PROJECT_MAX_NAME_LENGTH : ORGANIZATION_MAX_NAME_LENGTH" autocomplete="off" /></label>
            <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.slug') }}<input v-model="slug" class="workspace-input font-mono" required :maxlength="WORKSPACE_MAX_SLUG_LENGTH" pattern="[a-z0-9]+(-[a-z0-9]+)*" autocapitalize="none" spellcheck="false" aria-describedby="slug-help" /></label>
            <p id="slug-help" class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.useLowercaseLettersNumbersAndSingleHyphens') }}</p>
            <template v-if="kind === 'project'">
                <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.description') }}<textarea v-model="description" class="workspace-input" maxlength="2000" rows="3" /></label>
                <label class="block text-xs font-medium text-[var(--gf-text-secondary)]">{{ $t('ui.visibility') }}<select v-model="visibility" class="workspace-input"><option value="private">{{ $t('ui.privateLabel') }}</option><option value="internal">{{ $t('ui.internalLabel') }}</option><option value="public">{{ $t('ui.public') }}</option></select></label>
                <p class="text-xs text-[var(--gf-text-muted)]">{{ $t('ui.visibilityIsSubjectToServerPolicyCreating') }}</p>
            </template>
            <button type="submit" class="gf-btn-primary">{{ pending ? 'Creating…' : `Create ${kind}` }}</button>
        </fieldset>
    </form>
</template>
