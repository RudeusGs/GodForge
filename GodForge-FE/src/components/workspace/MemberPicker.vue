<script setup lang="ts">
import { onScopeDispose, ref, watch } from 'vue';
import { projectsApi } from '@/api/workspace/projects.api';
import type { ProjectMember } from '@/api/workspace/workspace.models';
import { workspaceError } from '@/features/workspace/workspaceState';

const props = defineProps<{ projectId: string }>();
const selected = defineModel<string[]>({ required: true });
const search = ref('');
const page = ref(1);
const members = ref<ProjectMember[]>([]);
const total = ref(0);
const error = ref('');
let generation = 0;
watch(search, () => { page.value = 1; });
watch([() => props.projectId, page, search], async () => {
    const gen = ++generation;
    members.value = [];
    error.value = '';
    try {
        const result = await projectsApi.listMembers(props.projectId, { status: 'active', search: search.value.trim(), page: page.value, pageSize: 20 });
        if (gen !== generation) return;
        members.value = result.data;
        total.value = result.meta.totalCount;
    } catch (cause) {
        if (gen === generation) error.value = workspaceError(cause);
    }
}, { immediate: true });
onScopeDispose(() => { generation++; });
</script>
<template>
    <fieldset class="space-y-2">
        <legend>{{ $t('intelligence.vault.scopeSelected') }} ({{ selected.length }})</legend>
        <input v-model="search" type="search" :aria-label="$t('ui.searchMembers')" :placeholder="$t('ui.searchMembers')" class="workspace-input" />
        <p v-if="error" role="alert">{{ error }}</p>
        <label v-for="member in members" :key="member.userId" class="flex gap-2">
            <input v-model="selected" type="checkbox" :value="member.userId" />
            {{ member.displayName }} · {{ member.email }}
        </label>
        <div class="flex gap-2">
            <button type="button" class="workspace-button" :disabled="page <= 1" @click="page--">{{ $t('common.actions.previous') }}</button>
            <button type="button" class="workspace-button" :disabled="page * 20 >= total" @click="page++">{{ $t('common.actions.next') }}</button>
        </div>
    </fieldset>
</template>
