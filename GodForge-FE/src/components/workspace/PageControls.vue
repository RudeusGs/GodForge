<script setup lang="ts">
defineProps<{ page: number; total: number; pageSize?: number }>();
defineEmits<{ change: [page: number] }>();
</script>
<template>
    <nav v-if="total > (pageSize ?? 20) || page > 1" :aria-label="$t('ui.pagination')" class="mt-5 flex items-center gap-4">
        <button class="workspace-button" :disabled="page <= 1" @click="$emit('change', page - 1)">{{ $t('ui.previous') }}</button>
        <span>{{ $t('ui.page') }} {{ page }}</span>
        <button class="workspace-button" :disabled="page * (pageSize ?? 20) >= total" @click="$emit('change', page + 1)">{{ $t('ui.next') }}</button>
    </nav>
</template>
