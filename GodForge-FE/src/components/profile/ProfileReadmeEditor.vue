<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { profileApi, type UserProfile } from '@/api/profile.api';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';
import MarkdownRenderer from '@/components/ui/MarkdownRenderer.vue';

const MAX_BYTES = 65536;

const props = defineProps<{
    username?: string | null;
    initialMarkdown?: string | null;
    version: number;
}>();

const emit = defineEmits<{
    saved: [profile: UserProfile];
    cancel: [];
    reloadRequested: [];
}>();

const { t } = useI18n();

const draft = ref(props.initialMarkdown ?? '');
const mode = ref<'edit' | 'preview'>('edit');
const fullscreen = ref(false);
const saving = ref(false);
const confirmingDelete = ref(false);
const error = ref<UserFacingError | null>(null);
const isVersionConflict = ref(false);
const textareaRef = ref<HTMLTextAreaElement | null>(null);

const isDirty = computed(() => draft.value !== (props.initialMarkdown ?? ''));
const charCount = computed(() => draft.value.length);

watch(() => props.initialMarkdown, (next) => {
    if (!isDirty.value) {
        draft.value = next ?? '';
    }
});

function handleBeforeUnload(event: BeforeUnloadEvent) {
    if (isDirty.value) {
        event.preventDefault();
        event.returnValue = '';
    }
}

onMounted(() => window.addEventListener('beforeunload', handleBeforeUnload));
onBeforeUnmount(() => window.removeEventListener('beforeunload', handleBeforeUnload));

function insertSnippet(before: string, after = '', placeholder = '') {
    const el = textareaRef.value;
    if (!el) {
        draft.value += `${before}${placeholder}${after}`;
        return;
    }
    const start = el.selectionStart ?? draft.value.length;
    const end = el.selectionEnd ?? draft.value.length;
    const selected = draft.value.slice(start, end) || placeholder;
    draft.value = draft.value.slice(0, start) + before + selected + after + draft.value.slice(end);
    requestAnimationFrame(() => {
        el.focus();
        const cursor = start + before.length + selected.length;
        el.setSelectionRange(cursor, cursor);
    });
}

function insertTable() {
    insertSnippet('\n| Column 1 | Column 2 |\n| --- | --- |\n| Value A | Value B |\n');
}

async function save() {
    saving.value = true;
    error.value = null;
    isVersionConflict.value = false;
    try {
        const res = (await profileApi.updateReadme(draft.value.trim() || null, props.version)).data;
        emit('saved', res);
    } catch (cause) {
        const resolved = resolveUserFacingError(cause);
        error.value = resolved;
        isVersionConflict.value = resolved.code === 'PROFILE_README_VERSION_CONFLICT';
    } finally {
        saving.value = false;
    }
}

async function deleteReadme() {
    saving.value = true;
    error.value = null;
    isVersionConflict.value = false;
    try {
        const res = (await profileApi.deleteReadme(props.version)).data;
        confirmingDelete.value = false;
        emit('saved', res);
    } catch (cause) {
        const resolved = resolveUserFacingError(cause);
        error.value = resolved;
        isVersionConflict.value = resolved.code === 'PROFILE_README_VERSION_CONFLICT';
    } finally {
        saving.value = false;
    }
}

function handleCancel() {
    if (isDirty.value && !window.confirm(t('workspace.profile.readme.unsavedConfirm'))) {
        return;
    }
    emit('cancel');
}
</script>

<template>
    <section
        class="gf-card-elevated flex flex-col gap-3 p-5"
        :class="fullscreen ? 'fixed inset-4 z-50 overflow-y-auto shadow-2xl' : ''"
    >
        <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] pb-2.5">
            <div class="flex items-center gap-2">
                <span class="font-mono text-xs font-semibold text-[var(--gf-text)]">
                    {{ username ? `${username} / README.md` : 'README.md' }}
                </span>
                <span v-if="isDirty" class="rounded bg-amber-500/15 px-1.5 py-0.5 text-[10px] font-medium text-amber-700 dark:text-amber-300">
                    {{ t('workspace.profile.readme.unsavedBadge') }}
                </span>
            </div>

            <div class="flex flex-wrap items-center gap-1.5">
                <div class="flex rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-0.5 text-xs">
                    <button
                        type="button"
                        class="rounded px-2.5 py-1 font-medium transition"
                        :class="mode === 'edit' ? 'bg-[var(--gf-brand)] text-white' : 'text-[var(--gf-text-secondary)]'"
                        @click="mode = 'edit'"
                    >
                        {{ t('workspace.profile.readme.editTab') }}
                    </button>
                    <button
                        type="button"
                        class="rounded px-2.5 py-1 font-medium transition"
                        :class="mode === 'preview' ? 'bg-[var(--gf-brand)] text-white' : 'text-[var(--gf-text-secondary)]'"
                        @click="mode = 'preview'"
                    >
                        {{ t('workspace.profile.readme.previewTab') }}
                    </button>
                </div>

                <button
                    type="button"
                    class="workspace-button min-h-7 px-2 text-xs"
                    :title="fullscreen ? t('workspace.profile.readme.exitFullscreen') : t('workspace.profile.readme.fullscreen')"
                    @click="fullscreen = !fullscreen"
                >
                    <i class="bi" :class="fullscreen ? 'bi-fullscreen-exit' : 'bi-arrows-fullscreen'" aria-hidden="true" />
                </button>
            </div>
        </div>

        <GfErrorBanner
            v-if="error"
            :error="error"
            dismissible
            @retry="isVersionConflict ? emit('reloadRequested') : save()"
            @dismiss="error = null"
        />

        <!-- Markdown Toolbar -->
        <div v-if="mode === 'edit'" class="flex flex-wrap items-center gap-1 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-1.5 text-xs">
            <button type="button" class="rounded px-2 py-1 text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Heading" @click="insertSnippet('## ', '', 'Heading')">H</button>
            <button type="button" class="rounded px-2 py-1 font-bold text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Bold" @click="insertSnippet('**', '**', 'bold')">B</button>
            <button type="button" class="rounded px-2 py-1 italic text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Italic" @click="insertSnippet('*', '*', 'italic')">I</button>
            <button type="button" class="rounded px-2 py-1 line-through text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Strikethrough" @click="insertSnippet('~~', '~~', 'text')">S</button>
            <button type="button" class="rounded px-2 py-1 font-mono text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Code" @click="insertSnippet('`', '`', 'code')">&lt;/&gt;</button>
            <button type="button" class="rounded px-2 py-1 text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Link" @click="insertSnippet('[', '](https://)', 'label')"><i class="bi bi-link-45deg" aria-hidden="true" /></button>
            <button type="button" class="rounded px-2 py-1 text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="List" @click="insertSnippet('\n- ', '', 'Item')"><i class="bi bi-list-ul" aria-hidden="true" /></button>
            <button type="button" class="rounded px-2 py-1 text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Task list" @click="insertSnippet('\n- [ ] ', '', 'Task')"><i class="bi bi-check2-square" aria-hidden="true" /></button>
            <button type="button" class="rounded px-2 py-1 text-[var(--gf-text-secondary)] hover:bg-[var(--gf-surface-secondary)] hover:text-[var(--gf-text)]" title="Table" @click="insertTable"><i class="bi bi-table" aria-hidden="true" /></button>
            <span class="ml-auto font-mono text-[10px] text-[var(--gf-text-muted)]">{{ charCount.toLocaleString() }} / {{ MAX_BYTES.toLocaleString() }}</span>
        </div>

        <textarea
            v-if="mode === 'edit'"
            ref="textareaRef"
            v-model="draft"
            class="workspace-input w-full font-mono text-xs leading-relaxed"
            :rows="fullscreen ? 22 : 11"
            :maxlength="MAX_BYTES"
            :placeholder="t('workspace.profile.readmePlaceholder')"
        />

        <div v-else class="min-h-[220px] rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-4">
            <MarkdownRenderer :content="draft" :empty-text="t('workspace.profile.readmeEmpty')" />
        </div>

        <!-- Delete Confirmation -->
        <div
            v-if="confirmingDelete"
            class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-red-500/40 bg-red-500/10 px-3 py-2 text-xs text-[var(--gf-text)]"
        >
            <span>{{ t('workspace.profile.readme.deleteConfirmText') }}</span>
            <div class="flex gap-2">
                <button type="button" class="rounded-md bg-red-600 px-3 py-1 text-xs font-semibold text-white hover:bg-red-700" :disabled="saving" @click="deleteReadme">
                    {{ t('workspace.profile.readme.confirmDeleteBtn') }}
                </button>
                <button type="button" class="workspace-button min-h-7 px-2.5 text-xs" @click="confirmingDelete = false">
                    {{ t('common.actions.cancel') }}
                </button>
            </div>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-2 pt-1">
            <div class="flex gap-2">
                <button type="button" class="gf-btn-primary text-xs" :disabled="saving" @click="save">
                    {{ saving ? t('common.shell.loading') : t('common.actions.save') }}
                </button>
                <button type="button" class="workspace-button text-xs" :disabled="saving" @click="handleCancel">
                    {{ t('common.actions.cancel') }}
                </button>
            </div>

            <button
                v-if="initialMarkdown && !confirmingDelete"
                type="button"
                class="rounded-md px-2.5 py-1 text-xs font-medium text-red-600 hover:bg-red-500/10 dark:text-red-400"
                :disabled="saving"
                @click="confirmingDelete = true"
            >
                <i class="bi bi-trash mr-1" aria-hidden="true" />
                {{ t('workspace.profile.readme.deleteBtn') }}
            </button>
        </div>
    </section>
</template>
