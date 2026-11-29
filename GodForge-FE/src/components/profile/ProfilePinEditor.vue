<script setup lang="ts">
import { onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
    profileApi,
    type ProfilePinInput,
    type ProfilePinItem,
    type ProfileProjectCard,
    type ProfileRepositoryCard,
    type UserProfile,
} from '@/api/profile.api';
import { resolveUserFacingError, type UserFacingError } from '@/i18n/errors';
import GfErrorBanner from '@/components/ui/GfErrorBanner.vue';

const MAX_PINS = 6;

const props = defineProps<{
    initialPins: ProfilePinItem[];
}>();

const emit = defineEmits<{
    saved: [profile: UserProfile];
    cancel: [];
}>();

const { t } = useI18n();

interface SelectedEntry {
    kind: 'project' | 'repository';
    resourceId: string;
    label: string;
    subtitle: string;
}

const selected = ref<SelectedEntry[]>(
    props.initialPins
        .map((p): SelectedEntry | null => {
            if (p.kind === 'project' && p.project) {
                return { kind: 'project', resourceId: p.project.id, label: p.project.name, subtitle: p.project.organizationName };
            }
            if (p.kind === 'repository' && p.repository) {
                return { kind: 'repository', resourceId: p.repository.id, label: p.repository.name, subtitle: p.repository.projectName };
            }
            return null;
        })
        .filter((x): x is SelectedEntry => x !== null)
);

const search = ref('');
const sourceKind = ref<'project' | 'repository'>('project');
const projects = ref<ProfileProjectCard[]>([]);
const repositories = ref<ProfileRepositoryCard[]>([]);
const loading = ref(false);
const saving = ref(false);
const error = ref<UserFacingError | null>(null);

async function loadCatalog() {
    loading.value = true;
    error.value = null;
    try {
        if (sourceKind.value === 'project') {
            const res = (await profileApi.getMyProjects({ page: 1, pageSize: 30, q: search.value.trim() || undefined })).data;
            projects.value = res.items;
        } else {
            const res = (await profileApi.getMyRepositories({ page: 1, pageSize: 30, q: search.value.trim() || undefined })).data;
            repositories.value = res.items;
        }
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        loading.value = false;
    }
}

onMounted(() => void loadCatalog());
watch(sourceKind, () => void loadCatalog());

function isSelected(kind: 'project' | 'repository', resourceId: string): boolean {
    return selected.value.some(x => x.kind === kind && x.resourceId === resourceId);
}

function toggleItem(entry: SelectedEntry) {
    const idx = selected.value.findIndex(x => x.kind === entry.kind && x.resourceId === entry.resourceId);
    if (idx >= 0) {
        selected.value.splice(idx, 1);
    } else if (selected.value.length < MAX_PINS) {
        selected.value.push(entry);
    }
}

function moveUp(idx: number) {
    if (idx <= 0) return;
    const item = selected.value.splice(idx, 1)[0]!;
    selected.value.splice(idx - 1, 0, item);
}

function moveDown(idx: number) {
    if (idx >= selected.value.length - 1) return;
    const item = selected.value.splice(idx, 1)[0]!;
    selected.value.splice(idx + 1, 0, item);
}

async function save() {
    saving.value = true;
    error.value = null;
    try {
        const payload: ProfilePinInput[] = selected.value.map(x => ({ kind: x.kind, resourceId: x.resourceId }));
        const updated = (await profileApi.updatePins(payload)).data;
        emit('saved', updated);
    } catch (cause) {
        error.value = resolveUserFacingError(cause);
    } finally {
        saving.value = false;
    }
}
</script>

<template>
    <section class="gf-card-elevated space-y-4 p-4 text-xs">
        <div class="flex flex-wrap items-center justify-between gap-2">
            <div>
                <h3 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('workspace.profile.customizePinsBtn') }}</h3>
                <p class="text-[var(--gf-text-secondary)]">{{ t('workspace.profile.customizePinsHint') }} ({{ selected.length }} / {{ MAX_PINS }})</p>
            </div>
            <div class="flex gap-1.5">
                <button
                    type="button"
                    class="rounded-md px-2.5 py-1 font-medium"
                    :class="sourceKind === 'project' ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : 'border border-[var(--gf-border)] text-[var(--gf-text-secondary)]'"
                    @click="sourceKind = 'project'"
                >
                    {{ t('common.nav.projects') }}
                </button>
                <button
                    type="button"
                    class="rounded-md px-2.5 py-1 font-medium"
                    :class="sourceKind === 'repository' ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : 'border border-[var(--gf-border)] text-[var(--gf-text-secondary)]'"
                    @click="sourceKind = 'repository'"
                >
                    {{ t('workspace.profile.tabs.repositories') }}
                </button>
            </div>
        </div>

        <GfErrorBanner v-if="error" :error="error" dismissible @retry="loadCatalog" @dismiss="error = null" />

        <!-- Selected Order List with Accessible Reordering -->
        <div v-if="selected.length" class="space-y-1.5 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
            <div class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                {{ t('workspace.profile.pins.selectedOrder') }}
            </div>
            <ol class="space-y-1.5">
                <li
                    v-for="(item, idx) in selected"
                    :key="`${item.kind}:${item.resourceId}`"
                    class="flex items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2.5 py-1.5"
                >
                    <div class="min-w-0">
                        <span class="mr-1.5 font-mono text-[10px] text-[var(--gf-text-muted)]">#{{ idx + 1 }}</span>
                        <span class="font-medium text-[var(--gf-text)]">{{ item.label }}</span>
                        <span class="ml-1.5 text-[10px] text-[var(--gf-text-muted)]">({{ item.subtitle }})</span>
                    </div>
                    <div class="flex shrink-0 items-center gap-1">
                        <button
                            type="button"
                            class="rounded border border-[var(--gf-border)] px-1.5 py-0.5 text-[11px] hover:border-[var(--gf-brand)] disabled:opacity-40"
                            :disabled="idx === 0"
                            :aria-label="t('workspace.profile.pins.moveUp')"
                            @click="moveUp(idx)"
                        >↑</button>
                        <button
                            type="button"
                            class="rounded border border-[var(--gf-border)] px-1.5 py-0.5 text-[11px] hover:border-[var(--gf-brand)] disabled:opacity-40"
                            :disabled="idx === selected.length - 1"
                            :aria-label="t('workspace.profile.pins.moveDown')"
                            @click="moveDown(idx)"
                        >↓</button>
                        <button
                            type="button"
                            class="rounded border border-[var(--gf-border)] px-1.5 py-0.5 text-[11px] text-red-500 hover:border-red-500"
                            :aria-label="t('common.actions.remove')"
                            @click="selected.splice(idx, 1)"
                        >×</button>
                    </div>
                </li>
            </ol>
        </div>

        <!-- Searchable Catalog -->
        <form class="flex gap-2" @submit.prevent="loadCatalog">
            <input
                v-model="search"
                type="search"
                class="workspace-input flex-1 text-xs"
                :placeholder="t('workspace.dashboard.searchProjects')"
            />
            <button type="submit" class="workspace-button text-xs">{{ t('common.actions.search') }}</button>
        </form>

        <p v-if="loading" class="text-[var(--gf-text-muted)]">{{ t('common.shell.loading') }}</p>

        <div v-else-if="sourceKind === 'project'" class="grid max-h-56 gap-2 overflow-y-auto sm:grid-cols-2">
            <label
                v-for="proj in projects"
                :key="proj.id"
                class="flex cursor-pointer items-center gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2"
            >
                <input
                    type="checkbox"
                    :checked="isSelected('project', proj.id)"
                    :disabled="!isSelected('project', proj.id) && selected.length >= MAX_PINS"
                    @change="toggleItem({ kind: 'project', resourceId: proj.id, label: proj.name, subtitle: proj.organizationName })"
                />
                <span class="min-w-0 truncate">
                    <span class="block truncate font-medium text-[var(--gf-text)]">{{ proj.name }}</span>
                    <span class="text-[10px] text-[var(--gf-text-muted)]">{{ proj.organizationName }}</span>
                </span>
            </label>
        </div>

        <div v-else class="grid max-h-56 gap-2 overflow-y-auto sm:grid-cols-2">
            <label
                v-for="repo in repositories"
                :key="repo.id"
                class="flex cursor-pointer items-center gap-2 rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2"
            >
                <input
                    type="checkbox"
                    :checked="isSelected('repository', repo.id)"
                    :disabled="!isSelected('repository', repo.id) && selected.length >= MAX_PINS"
                    @change="toggleItem({ kind: 'repository', resourceId: repo.id, label: repo.name, subtitle: repo.projectName })"
                />
                <span class="min-w-0 truncate">
                    <span class="block truncate font-medium text-[var(--gf-text)]">{{ repo.name }}</span>
                    <span class="text-[10px] text-[var(--gf-text-muted)]">{{ repo.projectName }}</span>
                </span>
            </label>
        </div>

        <div class="flex gap-2 pt-1">
            <button type="button" class="gf-btn-primary text-xs" :disabled="saving" @click="save">
                {{ saving ? t('common.shell.loading') : t('common.actions.save') }}
            </button>
            <button type="button" class="workspace-button text-xs" :disabled="saving" @click="emit('cancel')">
                {{ t('common.actions.cancel') }}
            </button>
        </div>
    </section>
</template>
