<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import MarkdownRenderer from '@/components/ui/MarkdownRenderer.vue';

defineProps<{
    username?: string | null;
    markdown?: string | null;
    isOwner: boolean;
}>();

const emit = defineEmits<{
    edit: [];
}>();

const { t } = useI18n();
</script>

<template>
    <section v-if="markdown || isOwner" class="gf-card-elevated space-y-3 p-5">
        <div class="flex items-center justify-between gap-2 border-b border-[var(--gf-border)] pb-2.5">
            <span class="flex items-center gap-1.5 font-mono text-xs font-semibold text-[var(--gf-text-muted)]">
                <i class="bi bi-file-earmark-richtext" aria-hidden="true" />
                <span>{{ username ? `${username} / README.md` : 'README.md' }}</span>
            </span>
            <button
                v-if="isOwner"
                type="button"
                class="workspace-button min-h-7 px-2.5 text-xs"
                @click="emit('edit')"
            >
                <i class="bi bi-pencil mr-1" aria-hidden="true" />
                {{ markdown ? t('common.actions.edit') : t('workspace.profile.readme.addBtn') }}
            </button>
        </div>

        <MarkdownRenderer :content="markdown" :empty-text="t('workspace.profile.readmeEmpty')" />
    </section>
</template>
