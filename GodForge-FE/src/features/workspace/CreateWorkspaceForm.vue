<script setup lang="ts">
import { i18n as messageCatalog } from '@/i18n';
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    extractErrorCode,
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
const { t } = useI18n();

const name = ref('');
const slug = ref('');
const slugEdited = ref(false);
const description = ref('');
const visibility = ref<ProjectInput['visibility']>('private');
const pending = ref(false);
const error = ref('');
const fieldError = ref<'' | 'name' | 'slug'>('');

/** Slug normalisation mirrors the server contract: lowercase, digits and single hyphens. */
function toSlug(value: string): string {
    return value
        .normalize('NFD')
        .replace(/[\u0300-\u036f]/g, '')
        .replace(/đ/gi, 'd')
        .toLowerCase()
        .replace(/[^a-z0-9]+/g, '-')
        .replace(/^-+|-+$/g, '')
        .slice(0, WORKSPACE_MAX_SLUG_LENGTH)
        .replace(/-+$/g, '');
}

watch(name, value => {
    if (!slugEdited.value) slug.value = toSlug(value);
});

const isOrganization = computed(() => props.kind === 'organization');
const title = computed(() => (isOrganization.value ? t('workspace.creation.organizationTitle') : t('workspace.creation.projectTitle')));
const subtitle = computed(() => (isOrganization.value ? t('workspace.creation.organizationSubtitle') : t('workspace.creation.projectSubtitle')));
const nameLabel = computed(() => (isOrganization.value ? t('workspace.creation.nameLabel') : t('workspace.creation.projectNameLabel')));
const namePlaceholder = computed(() => (isOrganization.value ? t('workspace.creation.namePlaceholder') : t('workspace.creation.projectNamePlaceholder')));
const maxNameLength = computed(() => (isOrganization.value ? ORGANIZATION_MAX_NAME_LENGTH : PROJECT_MAX_NAME_LENGTH));
const submitLabel = computed(() => (isOrganization.value ? t('workspace.creation.createOrganization') : t('workspace.creation.createProject')));

/** The slug mirrors the workspace identifier used across the product. */
const slugPreview = computed(() => t('workspace.creation.slugPreview', { slug: slug.value || '—' }));
const slugValid = computed(() => isValidWorkspaceSlug(slug.value.trim()));

// Preserve the key for identical retries after an uncertain network outcome.
let previousPayload = '';
let key = '';

async function save() {
    if (pending.value) return;
    const input: ProjectInput = {
        name: name.value.trim(),
        slug: slug.value.trim(),
        description: description.value.trim() || null,
        visibility: visibility.value,
    };
    const validName = isOrganization.value ? isValidOrganizationName(input.name) : isValidProjectName(input.name);
    if (!validName) {
        fieldError.value = 'name';
        error.value = messageCatalog.global.t('feedback.enterANameAndALowercaseSlug');
        return;
    }
    if (!isValidWorkspaceSlug(input.slug)) {
        fieldError.value = 'slug';
        error.value = messageCatalog.global.t('feedback.enterANameAndALowercaseSlug');
        return;
    }
    fieldError.value = '';
    const payload = JSON.stringify(input);
    if (payload !== previousPayload) { key = crypto.randomUUID(); previousPayload = payload; }
    pending.value = true;
    error.value = '';
    try {
        await props.submit(input, key);
        emit('created');
    } catch (cause) {
        // The server reports duplicate name/slug as a conflict; surface it as field-level
        // guidance instead of a generic banner so the user knows exactly what to change.
        const code = extractErrorCode(cause);
        if (code === 'ORGANIZATION_SLUG_EXISTS' || code === 'PROJECT_SLUG_EXISTS') {
            fieldError.value = 'slug';
            error.value = t('workspace.creation.slugTaken');
        } else if (code === 'PROJECT_NAME_EXISTS') {
            fieldError.value = 'name';
            error.value = t('workspace.creation.nameTaken');
        } else {
            error.value = workspaceError(cause);
        }
    } finally {
        pending.value = false;
    }
}

function regenerateSlug() {
    slugEdited.value = false;
    slug.value = toSlug(name.value);
    fieldError.value = fieldError.value === 'slug' ? '' : fieldError.value;
}
</script>

<template>
    <form
        class="workspace-panel mx-auto w-full max-w-xl space-y-4"
        :aria-label="title"
        :aria-busy="pending"
        novalidate
        @submit.prevent="save"
    >
        <header class="flex items-start gap-3 border-b border-[var(--gf-border)] pb-4">
            <span class="flex h-9 w-9 shrink-0 items-center justify-center rounded-md bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]">
                <i class="bi" :class="isOrganization ? 'bi-buildings' : 'bi-folder-plus'" aria-hidden="true" />
            </span>
            <div class="min-w-0">
                <h2 class="text-base font-semibold text-[var(--gf-text)]">{{ title }}</h2>
                <p class="mt-0.5 text-xs text-[var(--gf-text-secondary)]">{{ subtitle }}</p>
            </div>
        </header>

        <p
            v-if="error"
            role="alert"
            class="rounded-md border border-[var(--gf-danger)]/40 bg-[var(--gf-danger-soft)] px-3 py-2 text-xs text-[var(--gf-danger)]"
        >{{ error }}</p>

        <fieldset :disabled="pending" class="space-y-4 disabled:opacity-60">
            <div>
                <label for="workspace-name" class="block text-xs font-medium text-[var(--gf-text-secondary)]">
                    {{ nameLabel }} <span class="text-[var(--gf-danger)]" aria-hidden="true">*</span>
                </label>
                <input
                    id="workspace-name"
                    v-model="name"
                    type="text"
                    class="workspace-input"
                    :class="fieldError === 'name' ? 'border-[var(--gf-danger)]' : ''"
                    :placeholder="namePlaceholder"
                    :maxlength="maxNameLength"
                    :aria-invalid="fieldError === 'name'"
                    :aria-describedby="fieldError === 'name' ? 'workspace-name-error' : undefined"
                    autocomplete="off"
                    required
                />
                <p v-if="fieldError === 'name'" id="workspace-name-error" class="mt-1 text-[11px] text-[var(--gf-danger)]">
                    {{ error }}
                </p>
            </div>

            <div>
                <label for="workspace-slug" class="block text-xs font-medium text-[var(--gf-text-secondary)]">
                    {{ $t('workspace.creation.slugLabel') }} <span class="text-[var(--gf-danger)]" aria-hidden="true">*</span>
                </label>
                <div class="flex items-stretch gap-2">
                    <input
                        id="workspace-slug"
                        v-model="slug"
                        type="text"
                        class="workspace-input font-mono"
                        :class="fieldError === 'slug' ? 'border-[var(--gf-danger)]' : ''"
                        :maxlength="WORKSPACE_MAX_SLUG_LENGTH"
                        :aria-invalid="fieldError === 'slug'"
                        :aria-describedby="fieldError === 'slug' ? 'workspace-slug-error' : 'workspace-slug-help'"
                        pattern="[a-z0-9]+(-[a-z0-9]+)*"
                        autocapitalize="none"
                        spellcheck="false"
                        required
                        @input="slugEdited = true; fieldError = fieldError === 'slug' ? '' : fieldError"
                    />
                    <button
                        type="button"
                        class="workspace-button shrink-0"
                        :disabled="!name.trim()"
                        :title="$t('workspace.creation.slugRegenerate')"
                        @click="regenerateSlug"
                    >
                        <i class="bi bi-arrow-counterclockwise" aria-hidden="true" />
                        <span class="sr-only">{{ $t('workspace.creation.slugRegenerate') }}</span>
                    </button>
                </div>
                <p id="workspace-slug-help" class="mt-1 text-[11px] text-[var(--gf-text-muted)]">
                    {{ $t('workspace.creation.slugHelp') }}
                </p>
                <p v-if="fieldError === 'slug'" id="workspace-slug-error" class="mt-1 text-[11px] text-[var(--gf-danger)]">
                    {{ error }}
                </p>
                <p class="mt-2 flex items-center gap-1.5 text-[11px] text-[var(--gf-text-muted)]">
                    <i class="bi bi-link-45deg" aria-hidden="true" />
                    <span>{{ $t('workspace.creation.slugPreviewLabel') }}</span>
                    <span class="font-mono text-[var(--gf-text-secondary)]">{{ slugPreview }}</span>
                    <span v-if="slug && !slugValid" class="text-[var(--gf-danger)]">
                        <i class="bi bi-exclamation-triangle" aria-hidden="true" />
                        <span class="sr-only">{{ $t('workspace.creation.slugHelp') }}</span>
                    </span>
                </p>
            </div>

            <template v-if="!isOrganization">
                <div>
                    <label for="workspace-description" class="block text-xs font-medium text-[var(--gf-text-secondary)]">
                        {{ $t('workspace.creation.descriptionLabel') }}
                    </label>
                    <textarea
                        id="workspace-description"
                        v-model="description"
                        class="workspace-input"
                        :placeholder="$t('workspace.creation.descriptionPlaceholder')"
                        maxlength="2000"
                        rows="3"
                    />
                </div>

                <div>
                    <label for="workspace-visibility" class="block text-xs font-medium text-[var(--gf-text-secondary)]">
                        {{ $t('workspace.creation.visibilityLabel') }}
                    </label>
                    <select id="workspace-visibility" v-model="visibility" class="workspace-input">
                        <option value="private">{{ $t('ui.privateLabel') }}</option>
                        <option value="internal">{{ $t('ui.internalLabel') }}</option>
                    </select>
                    <p class="mt-1 text-[11px] text-[var(--gf-text-muted)]">{{ $t('workspace.creation.visibilityHelp') }}</p>
                </div>
            </template>

            <div class="flex flex-wrap items-center justify-between gap-3 border-t border-[var(--gf-border)] pt-4">
                <p class="text-[11px] text-[var(--gf-text-muted)]">{{ $t('workspace.creation.editableLater') }}</p>
                <button type="submit" class="gf-btn-primary" :disabled="pending">
                    <i class="bi bi-plus-lg" aria-hidden="true" />
                    {{ pending ? $t('workspace.creation.creating') : submitLabel }}
                </button>
            </div>
        </fieldset>
    </form>
</template>
