<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CodeReference, VariableUsage } from '@/api/codeIntelligence.api';
import { groupReferencesByFile } from '@/features/code-intelligence/useCodeIntelligence';
import GfBadge from '@/components/ui/GfBadge.vue';

/**
 * The Variable Usage panel.
 *
 * <para>
 * The panel separates reads, writes and compound read/write accesses, so a
 * developer can see exactly where a property is mutated and where it is only
 * observed. A declaration that shadows a member variable is a different
 * symbol identity and therefore never appears in the same list.
 * </para>
 */

const props = defineProps<{
    usage: VariableUsage | null;
    loading?: boolean;
}>();

const emit = defineEmits<{
    (e: 'open-reference', reference: CodeReference): void;
    (e: 'page', page: number): void;
}>();

const { t, locale } = useI18n();
const tr = (en: string, vi: string) => locale.value.startsWith('vi') ? vi : en;

const reads = computed(() => props.usage?.reads ?? []);
const writes = computed(() => props.usage?.writes ?? []);
const readWrites = computed(() => props.usage?.readWrites ?? []);

const grouped = computed(() => groupReferencesByFile([
    ...reads.value,
    ...writes.value,
    ...readWrites.value,
]));

function accessBadge(reference: CodeReference): { label: string; tone: 'accent' | 'warning' | 'brand' } {
    switch (reference.referenceKind) {
        case 'property_write':
            return { label: t('intelligence.codeIntelligence.variableUsage.write'), tone: 'warning' };
        case 'property_read_write':
            return { label: t('intelligence.codeIntelligence.variableUsage.readWrite'), tone: 'brand' };
        default:
            return { label: t('intelligence.codeIntelligence.variableUsage.read'), tone: 'accent' };
    }
}
</script>

<template>
    <div class="space-y-3">
        <div v-if="loading" class="space-y-2" role="status">
            <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
        </div>

        <div v-else-if="!usage" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
            {{ t('intelligence.codeIntelligence.variableUsage.empty') }}
        </div>

        <template v-else>
            <div class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3">
                <p class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ usage.qualifiedName }}</p>
                <p class="mt-0.5 truncate font-mono text-[10px] text-[var(--gf-text-muted)]">{{ usage.filePath }}</p>
                <div class="mt-2 flex flex-wrap gap-1.5">
                    <GfBadge tone="accent">{{ t('intelligence.codeIntelligence.variableUsage.reads', { count: usage.readCount }) }}</GfBadge>
                    <GfBadge tone="warning">{{ t('intelligence.codeIntelligence.variableUsage.writes', { count: usage.writeCount }) }}</GfBadge>
                    <GfBadge tone="brand">{{ t('intelligence.codeIntelligence.variableUsage.readWrites', { count: usage.readWriteCount }) }}</GfBadge>
                </div>
                <p v-if="usage.declaredType" class="mt-2 font-mono text-[10px] text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.variableUsage.declaredType') }}: {{ usage.declaredType }}
                </p>
            </div>

            <div class="flex flex-wrap items-center justify-between gap-2 text-xs"><span>{{ tr('Page', 'Trang') }} {{ usage.page }}/{{ Math.max(1, Math.ceil(usage.totalCount / usage.pageSize)) }} · {{ usage.totalCount }} {{ tr('accesses', 'lượt truy cập') }}</span><div class="flex gap-1"><button class="workspace-button" :disabled="usage.page <= 1" @click="emit('page', usage.page - 1)">{{ tr('Previous', 'Trước') }}</button><button class="workspace-button" :disabled="usage.page * usage.pageSize >= usage.totalCount" @click="emit('page', usage.page + 1)">{{ tr('Next', 'Sau') }}</button></div></div>
            <div v-if="usage.accessorFilePaths.length">
                <h3 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                    {{ tr('Other files on this page', 'File khác trong trang này') }} ({{ usage.accessorFilePaths.length }})
                </h3>
                <ul class="mt-1.5 space-y-0.5">
                    <li v-for="path in usage.accessorFilePaths" :key="path" class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">
                        {{ path }}
                    </li>
                </ul>
            </div>

            <div v-for="[filePath, fileReferences] in grouped" :key="filePath">
                <h3 class="truncate font-mono text-[10px] font-semibold text-[var(--gf-text-secondary)]" :title="filePath">{{ filePath }}</h3>
                <ul class="mt-1 space-y-1">
                    <li v-for="reference in fileReferences" :key="reference.referenceId">
                        <button
                            type="button"
                            class="flex w-full items-center justify-between gap-2 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)] px-2 py-1 text-left hover:border-[var(--gf-brand)]/60"
                            @click="emit('open-reference', reference)"
                        >
                            <span class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                                {{ reference.range.startLine }}:{{ reference.range.startColumn }}
                            </span>
                            <GfBadge :tone="accessBadge(reference).tone">{{ accessBadge(reference).label }}</GfBadge>
                        </button>
                    </li>
                </ul>
            </div>
        </template>
    </div>
</template>
