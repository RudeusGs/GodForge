<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GraphNodeItem } from '@/api/intelligence.api';
import { isTextSourcePath } from '@/utils/codeTokenizer';

const props = defineProps<{
    open: boolean;
    x: number;
    y: number;
    node: GraphNodeItem | null;
}>();

const menuStyle = computed(() => {
    const win = typeof window !== 'undefined' ? window : null;
    const maxW = win ? win.innerWidth : 1200;
    const maxH = win ? win.innerHeight : 800;
    return {
        left: `${Math.min(props.x, Math.max(16, maxW - 240))}px`,
        top: `${Math.min(props.y, Math.max(16, maxH - 280))}px`,
    };
});

const emit = defineEmits<{
    (e: 'close'): void;
    (e: 'inspect', node: GraphNodeItem): void;
    (e: 'view-code', node: GraphNodeItem): void;
    (e: 'copy-path', node: GraphNodeItem): void;
    (e: 'focus', node: GraphNodeItem): void;
    (e: 'highlight-outbound', node: GraphNodeItem): void;
    (e: 'highlight-inbound', node: GraphNodeItem): void;
    (e: 'impact', node: GraphNodeItem): void;
    (e: 'open-repo', node: GraphNodeItem): void;
    (e: 'open-scene', node: GraphNodeItem): void;
}>();

const { t } = useI18n();
</script>

<template>
    <Teleport to="body">
        <div v-if="open && node" class="fixed inset-0 z-50" @click="emit('close')" @contextmenu.prevent="emit('close')">
            <div
                role="menu"
                :aria-label="t('intelligence.graph.contextMenuLabel')"
                class="fixed z-50 w-56 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-1.5 text-xs shadow-[var(--gf-shadow-float)]"
                :style="menuStyle"
                @click.stop
            >
                <p class="truncate border-b border-[var(--gf-border)] px-2.5 py-1.5 font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ node.label }}</p>
                <div class="mt-1 space-y-0.5">
                    <button type="button" role="menuitem" class="ctx-item" @click="emit('inspect', node); emit('close')">
                        <i class="bi bi-sliders" aria-hidden="true" /> {{ t('common.actions.inspect') }}
                    </button>
                    <button v-if="!node.isMissing && isTextSourcePath(node.filePath || node.nodeKey)" type="button" role="menuitem" class="ctx-item" @click="emit('view-code', node); emit('close')">
                        <i class="bi bi-file-earmark-code" aria-hidden="true" /> {{ t('intelligence.graph.tabCode') }}
                    </button>
                    <button type="button" role="menuitem" class="ctx-item" @click="emit('copy-path', node); emit('close')">
                        <i class="bi bi-clipboard" aria-hidden="true" /> {{ t('intelligence.graph.copyPath') }}
                    </button>
                    <button type="button" role="menuitem" class="ctx-item" @click="emit('focus', node); emit('close')">
                        <i class="bi bi-crosshair" aria-hidden="true" /> {{ t('intelligence.graph.focusNode') }}
                    </button>
                    <div class="my-1 border-t border-[var(--gf-border)]" />
                    <button type="button" role="menuitem" class="ctx-item" @click="emit('highlight-outbound', node); emit('close')">
                        <i class="bi bi-box-arrow-right" aria-hidden="true" /> {{ t('intelligence.graph.showDependencies') }}
                    </button>
                    <button type="button" role="menuitem" class="ctx-item" @click="emit('highlight-inbound', node); emit('close')">
                        <i class="bi bi-box-arrow-in-right" aria-hidden="true" /> {{ t('intelligence.graph.showDependents') }}
                    </button>
                    <button type="button" role="menuitem" class="ctx-item text-[var(--gf-brand)]" @click="emit('impact', node); emit('close')">
                        <i class="bi bi-bullseye" aria-hidden="true" /> {{ t('intelligence.graph.enterImpact') }}
                    </button>
                    <div class="my-1 border-t border-[var(--gf-border)]" />
                    <button v-if="!node.isMissing" type="button" role="menuitem" class="ctx-item" @click="emit('open-repo', node); emit('close')">
                        <i class="bi bi-git" aria-hidden="true" /> {{ t('intelligence.graph.openInRepo') }}
                    </button>
                    <button v-if="node.nodeType === 'scene' && !node.isMissing" type="button" role="menuitem" class="ctx-item" @click="emit('open-scene', node); emit('close')">
                        <i class="bi bi-boxes" aria-hidden="true" /> {{ t('intelligence.graph.openInSceneExplorer') }}
                    </button>
                </div>
            </div>
        </div>
    </Teleport>
</template>

<style scoped>
.ctx-item {
    display: flex;
    width: 100%;
    align-items: center;
    gap: 0.5rem;
    border-radius: 5px;
    padding: 0.4rem 0.6rem;
    text-align: left;
    color: var(--gf-text);
    transition: background-color 120ms ease;
}
.ctx-item:hover {
    background-color: var(--gf-surface-secondary);
}
</style>
