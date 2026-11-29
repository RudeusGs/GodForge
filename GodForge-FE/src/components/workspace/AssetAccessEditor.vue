<script setup lang="ts">
import { computed, ref } from 'vue';
import { useAuthStore } from '@/stores/auth.store';
import { vaultApi, type VaultAssetDetail } from '@/api/vault.api';
import { workspaceError } from '@/features/workspace/workspaceState';
import { useProjectPermissions } from '@/features/workspace/useProjectPermissions';
import MemberPicker from './MemberPicker.vue';

const props = defineProps<{ detail: VaultAssetDetail; role: string }>();
const emit = defineEmits<{ saved: [] }>();
const auth = useAuthStore();
const visibility = ref(props.detail.asset.visibility);
const members = ref(props.detail.grants.filter(g => g.subjectType === 'user' && g.permission === 'download').map(g => g.subjectId));
const busy = ref(false);
const error = ref('');

// Access-policy editing requires `assets.managePolicy` (maintainer / project owner).
// The asset owner may always edit the policy of their own asset, matching the backend
// ownership rule. Centralizing the role check here removes the duplicated role list.
const permissions = useProjectPermissions({ role: () => props.role });
const isOwner = computed(() => auth.user?.id === props.detail.asset.ownerUserId);
const canEditPolicy = computed(() => permissions.canManageAssetPolicy.value || isOwner.value);
async function save() {
    if (busy.value) return;
    busy.value = true;
    error.value = '';
    try {
        const asset = props.detail.asset;
        await vaultApi.updatePermissions(asset.projectId, asset.id, {
            visibility: visibility.value, description: asset.description, licenseSpdx: asset.licenseSpdx,
            grantedUserIds: visibility.value === 'selected' ? members.value : [],
        });
        emit('saved');
    } catch (cause) {
        error.value = workspaceError(cause);
    } finally {
        busy.value = false;
    }
}
</script>
<template>
    <form v-if="canEditPolicy" class="space-y-2 text-xs" @submit.prevent="save">
        <select v-model="visibility" class="workspace-input" :aria-label="$t('ui.filterVisibility')">
            <option v-for="scope in ['project','organization','selected','owner','public']" :key="scope" :value="scope">
                {{ $t('intelligence.vault.scope' + scope.charAt(0).toUpperCase() + scope.slice(1)) }}
            </option>
        </select>
        <MemberPicker v-if="visibility === 'selected'" v-model="members" :project-id="detail.asset.projectId" />
        <p v-if="error" role="alert">{{ error }}</p>
        <button type="submit" class="workspace-button" :disabled="busy">{{ $t('common.actions.save') }}</button>
    </form>
</template>
