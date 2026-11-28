<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { projectsApi } from '@/api/workspace/projects.api';
import { useResource } from '@/features/workspace/workspaceState';
import { formatRoleLabel, formatStatusLabel } from '@/i18n/labels';
import ResourceState from './ResourceState.vue';
import PageControls from './PageControls.vue';
import GfBadge from '@/components/ui/GfBadge.vue';

const { t } = useI18n();
const page = ref(1);
const filter = ref('');
const { data, loading, error, load } = useResource(() => projectsApi.mine(page.value));
const rows = computed(() =>
    data.value?.data.filter(p => p.name.toLowerCase().includes(filter.value.trim().toLowerCase())) ?? []
);
watch(page, load, { immediate: true });
</script>

<template>
    <div>
        <div class="mb-3">
            <input
                v-model="filter"
                type="search"
                class="workspace-input mt-0 max-w-sm text-xs"
                :placeholder="t('workspace.dashboard.searchProjects')"
                :aria-label="t('workspace.dashboard.searchProjects')"
            />
        </div>
        <ResourceState :loading="loading" :error="error" @retry="load">
            <ul v-if="rows.length" class="record-list">
                <li v-for="p in rows" :key="p.id">
                    <router-link :to="{ name: 'projectDetail', params: { organizationId: p.organizationId, projectId: p.id } }">
                        <span class="flex min-w-0 items-center gap-2.5">
                            <i class="bi bi-folder2 text-[var(--gf-brand)]" aria-hidden="true" />
                            <span class="truncate font-semibold">{{ p.name }}</span>
                        </span>
                        <span class="flex shrink-0 items-center gap-1.5">
                            <GfBadge tone="neutral">{{ formatRoleLabel(p.currentUserRole) }}</GfBadge>
                            <GfBadge v-if="p.status !== 'active'" tone="warning">{{ formatStatusLabel(p.status) }}</GfBadge>
                        </span>
                    </router-link>
                </li>
            </ul>
            <p v-else class="workspace-panel my-3 text-center text-sm text-[var(--gf-text-muted)]">{{ t('common.shell.noProjects') }}</p>
            <PageControls v-if="data" :page="page" :total="data.meta.totalCount" @change="page = $event" />
        </ResourceState>
    </div>
</template>
