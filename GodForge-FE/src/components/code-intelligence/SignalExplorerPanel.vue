<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { CodeReference, SignalRelationship } from '@/api/codeIntelligence.api';
import GfBadge from '@/components/ui/GfBadge.vue';

/**
 * The Signal Explorer.
 *
 * <para>
 * The explorer shows the emitter → signal → receiver structure of the
 * revision. Emissions, connections and callbacks are listed separately, so a
 * signal that is emitted but never connected is visible as an observation
 * rather than being presented as a broken signal.
 * </para>
 */

const props = defineProps<{
    signals: SignalRelationship[];
    loading?: boolean;
    filter?: string;
}>();

const emit = defineEmits<{
    (e: 'open-reference', reference: CodeReference): void;
    (e: 'open-source', path: string, line: number | null): void;
    (e: 'open-symbol', symbolId: string): void;
}>();

const { t, locale } = useI18n();
const tr = (en: string, vi: string) => locale.value.startsWith('vi') ? vi : en;

const filtered = computed<SignalRelationship[]>(() => {
    const term = (props.filter ?? '').trim().toLowerCase();
    if (!term) return props.signals;
    return props.signals.filter(s =>
        s.signalName.toLowerCase().includes(term) ||
        (s.declaringFilePath ?? '').toLowerCase().includes(term));
});
</script>

<template>
    <div class="space-y-3">
        <div v-if="loading" class="space-y-2" role="status">
            <div class="h-3.5 w-3/4 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
            <div class="h-3.5 w-1/2 animate-pulse rounded bg-[var(--gf-surface-secondary)]" />
        </div>

        <div v-else-if="!filtered.length" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-3 text-xs text-[var(--gf-text-muted)]">
            {{ t('intelligence.codeIntelligence.signals.empty') }}
        </div>

        <div v-for="signal in filtered" :key="`${signal.declaringSymbolId ?? signal.signalName}`" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-surface)]">
            <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] px-2.5 py-1.5">
                <span class="font-mono text-[11px] font-semibold text-[var(--gf-text)]">{{ signal.signalName }}</span>
                <div class="flex flex-wrap gap-1.5">
                    <GfBadge tone="success">{{ t('intelligence.codeIntelligence.signals.emissions', { count: signal.emissionCount }) }}</GfBadge>
                    <GfBadge tone="brand">{{ t('intelligence.codeIntelligence.signals.connections', { count: signal.connectionCount }) }}</GfBadge>
                    <GfBadge tone="neutral">{{ tr('Shown callbacks', 'Callback đang hiện') }}: {{ signal.callbacks.length }}</GfBadge>
                </div>
            </div>

            <div class="space-y-2 p-2.5">
                <p v-if="signal.isTruncated" class="text-xs text-[var(--gf-text-muted)]">{{ tr('Showing up to 100 evidence items of each kind. Open the symbol for all indexed references.', 'Hiển thị tối đa 100 bằng chứng mỗi loại. Mở symbol để xem toàn bộ tham chiếu đã lập chỉ mục.') }}</p>
                <button v-if="signal.declaringSymbolId" type="button" class="workspace-button text-xs" @click="emit('open-symbol', signal.declaringSymbolId)">{{ tr('All references', 'Tất cả tham chiếu') }}</button>
                <button
                    v-if="signal.declaringFilePath"
                    type="button"
                    class="flex w-full items-center gap-1.5 rounded px-1.5 py-1 text-left hover:bg-[var(--gf-surface-secondary)]"
                    @click="emit('open-source', signal.declaringFilePath!, null)"
                >
                    <i class="bi bi-file-earmark-code text-[var(--gf-text-muted)]" aria-hidden="true" />
                    <span class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ signal.declaringFilePath }}</span>
                </button>

                <div v-if="signal.declaredParameters" class="font-mono text-[10px] text-[var(--gf-text-muted)]">
                    {{ signal.declaredParameters }}
                </div>

                <div v-if="signal.emissions.length">
                    <h4 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.signals.emissionSites') }}
                    </h4>
                    <ul class="mt-1 space-y-0.5">
                        <li v-for="reference in signal.emissions" :key="reference.referenceId">
                            <button
                                type="button"
                                class="flex w-full items-center justify-between gap-2 rounded px-1.5 py-0.5 text-left hover:bg-[var(--gf-surface-secondary)]"
                                @click="emit('open-reference', reference)"
                            >
                                <span class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ reference.sourceFilePath }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ reference.range.startLine }}</span>
                            </button>
                        </li>
                    </ul>
                </div>

                <div v-if="signal.connections.length">
                    <h4 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.signals.connectionSites') }}
                    </h4>
                    <ul class="mt-1 space-y-0.5">
                        <li v-for="reference in signal.connections" :key="reference.referenceId">
                            <button
                                type="button"
                                class="flex w-full items-center justify-between gap-2 rounded px-1.5 py-0.5 text-left hover:bg-[var(--gf-surface-secondary)]"
                                @click="emit('open-reference', reference)"
                            >
                                <span class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">{{ reference.sourceFilePath }}</span>
                                <span class="shrink-0 font-mono text-[10px] text-[var(--gf-text-muted)]">{{ reference.range.startLine }}</span>
                            </button>
                        </li>
                    </ul>
                </div>

                <div v-if="signal.receiverFilePaths.length">
                    <h4 class="text-[10px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">
                        {{ t('intelligence.codeIntelligence.signals.receivers') }}
                    </h4>
                    <ul class="mt-1 space-y-0.5">
                        <li v-for="path in signal.receiverFilePaths" :key="path" class="truncate font-mono text-[10px] text-[var(--gf-text-secondary)]">
                            {{ path }}
                        </li>
                    </ul>
                </div>

                <p v-if="!signal.connectionCount && signal.emissionCount" class="rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-2 py-1.5 text-[10px] text-[var(--gf-text-muted)]">
                    {{ t('intelligence.codeIntelligence.signals.noConnectionObservation') }}
                </p>
            </div>
        </div>
    </div>
</template>
