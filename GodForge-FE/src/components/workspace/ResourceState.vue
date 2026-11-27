<script setup lang="ts">
import { useI18n } from 'vue-i18n';
const { t } = useI18n();
defineProps<{ loading: boolean; error: string }>();
defineEmits<{ retry: [] }>();
</script>
<template>
    <div v-if="loading" role="status" class="workspace-panel motion-safe:animate-pulse">{{ t('common.shell.loading') }}</div>
    <div v-else-if="error" role="alert" class="workspace-panel text-[var(--gf-danger)]">
        <p>{{ error }}</p><button class="workspace-button mt-4" @click="$emit('retry')">{{ t('common.actions.retry') }}</button>
    </div>
    <slot v-else />
</template>
