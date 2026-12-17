<script setup lang="ts">
import { ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { organizationsApi } from '@/api/workspace/organizations.api';
import { useResource, workspaceRevision } from './workspaceState';
import PageControls from '@/components/workspace/PageControls.vue';
defineProps<{ selected: string }>();
const router = useRouter();
const search = ref('');
const { t } = useI18n();
const page = ref(1);
const { data, loading, error, load } = useResource(() => organizationsApi.list(page.value));
watch([page, workspaceRevision], load, { immediate: true });
function select(event: Event) {
    const id = (event.target as HTMLSelectElement).value;
    if (!id) return;
    void router.push({ name: 'organizationProjects', params: { organizationId: id } });
}
</script>
<template>
    <div>
        <label for="organization-switcher" class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('common.nav.organizations') }}</label>
        <p v-if="loading" role="status" class="mt-2 text-xs text-[var(--gf-text-muted)]">{{ t('common.shell.loadingOrgs') }}</p>
        <div v-else-if="error" role="alert" class="mt-2 text-xs text-[var(--gf-danger)]"><p>{{ error }}</p><button class="workspace-button mt-2 text-xs" @click="load">{{ t('common.actions.retry') }}</button></div>
        <template v-else-if="data">
            <input v-model="search" type="search" class="workspace-input mb-2" :placeholder="t('common.shell.filterOrgs')" :aria-label="t('common.shell.filterOrgs')" />
            <select id="organization-switcher" :value="selected" class="workspace-input mt-1.5 h-8 py-1 text-xs" @change="select">
                <option value="">{{ t('common.shell.chooseOrg') }}</option>
                <option v-if="selected && !data.data.some(org => org.id === selected)" :value="selected" disabled>{{ t('common.shell.chooseOrg') }}</option>
                <option v-for="org in data.data.filter(item => item.name.toLowerCase().includes(search.toLowerCase()))" :key="org.id" :value="org.id">{{ org.name }}</option>
            </select>
            <p v-if="!data.data.length" class="mt-2 text-xs text-[var(--gf-text-muted)]">{{ t('common.shell.firstOrg') }}</p>
            <PageControls :page="page" :total="data.meta.totalCount" @change="page = $event" />
        </template>
    </div>
</template>
