<script setup lang="ts">
import { computed, ref, watch, nextTick } from 'vue';
import { VueFlow, useVueFlow, MarkerType, type Node, type Edge } from '@vue-flow/core';
import dagre from '@dagrejs/dagre';
import type { GraphNodeItem, GraphEdgeItem } from '@/api/intelligence.api';
import { useI18n } from 'vue-i18n';

type Relationship = { edge: GraphEdgeItem; source: GraphNodeItem; target: GraphNodeItem };
const props = defineProps<{ files: GraphNodeItem[]; relationships: Relationship[]; focusKey?: string | null; totalRelationships?: number }>();
const emit = defineEmits<{ (e: 'select-focus', key: string): void; (e: 'open-source', path: string): void; (e: 'open-relationship', source: string, target: string): void }>();
const { locale } = useI18n();
const tr = (en: string, vi: string) => locale.value.startsWith('vi') ? vi : en;
const focus = computed({ get: () => props.focusKey ?? '', set: key => emit('select-focus', key) });
const { fitView } = useVueFlow({ id: 'godforge-feature-map' });
const nodes = ref<Node[]>([]);
const edges = ref<Edge[]>([]);
const focusFile = computed(() => props.files.find(f => f.nodeKey === focus.value));
const neighbours = computed(() => props.relationships.filter(r => r.source.nodeKey === focus.value || r.target.nodeKey === focus.value));
const displayed = computed(() => neighbours.value.slice(0, 20));
watch([focusFile, displayed], async () => {
    const selected = focusFile.value;
    if (!selected) { nodes.value = []; edges.value = []; return; }
    const lookup = new Map([[selected.nodeKey, selected]]);
    for (const r of displayed.value) { lookup.set(r.source.nodeKey, r.source); lookup.set(r.target.nodeKey, r.target); }
    const layout = new dagre.graphlib.Graph();
    layout.setDefaultEdgeLabel(() => ({}));
    layout.setGraph({ rankdir: 'LR', ranksep: 80, nodesep: 22 });
    for (const key of lookup.keys()) layout.setNode(key, { width: 180, height: 54 });
    for (const r of displayed.value) if (r.source.nodeKey !== r.target.nodeKey) layout.setEdge(r.source.nodeKey, r.target.nodeKey);
    dagre.layout(layout);
    nodes.value = [...lookup].map(([id, file]) => {
        const pos = layout.node(id);
        return { id, position: { x: pos.x - 90, y: pos.y - 27 }, label: file.filePath.split('/').at(-1) ?? file.label,
            draggable: false, data: { path: file.filePath }, style: { width: '180px', minHeight: '54px', borderColor: id === focus.value ? 'var(--gf-brand)' : 'var(--gf-border-strong)', background: 'var(--gf-surface)', color: 'var(--gf-text)', fontSize: '12px', overflowWrap: 'anywhere' } };
    });
    edges.value = displayed.value.map((r, i) => ({ id: String(i), source: r.source.nodeKey, target: r.target.nodeKey, label: r.edge.relation, markerEnd: MarkerType.ArrowClosed, style: { stroke: 'var(--gf-text-muted)' }, data: { source: r.source.filePath, target: r.target.filePath } }));
    await nextTick();
    await fitView({ padding: 0.16, maxZoom: 1 });
}, { immediate: true });
</script>
<template>
    <section v-if="files.length" class="mb-4 min-w-0 rounded-md border border-[var(--gf-border)] bg-[var(--gf-surface)]">
        <div class="flex flex-wrap items-center gap-2 border-b border-[var(--gf-border)] p-2">
            <h3 class="text-sm font-semibold">{{ tr('File focus','Phụ thuộc của từng file') }}</h3>
            <select v-model="focus" class="workspace-input mt-0 min-h-8 max-w-full flex-1 text-xs" :aria-label="tr('Focus file','Chọn file')"><option v-for="file in files" :key="file.nodeKey" :value="file.nodeKey">{{ file.filePath }}</option></select>
            <button type="button" class="workspace-button min-h-8" @click="fitView({ padding: 0.16, maxZoom: 1 })">{{ tr('Fit','Vừa khung') }}</button>
        </div>
        <p class="px-3 py-2 text-xs text-[var(--gf-text-muted)]">{{ tr('Direct relationships only. Click a line to inspect its evidence.','Chỉ hiện quan hệ trực tiếp. Bấm vào đường nối để xem bằng chứng.') }} {{ displayed.length }}/{{ totalRelationships ?? neighbours.length }} · {{ tr('All relationships are available in the paged list below.', 'Xem đầy đủ quan hệ trong danh sách phân trang bên dưới.') }}</p>
        <div class="h-[360px] min-w-0 overflow-hidden">
            <VueFlow id="godforge-feature-map" v-model:nodes="nodes" v-model:edges="edges" :min-zoom="0.35" :max-zoom="1.8" :nodes-connectable="false" :delete-key-code="null" class="h-full w-full" @node-click="({node}) => emit('open-source', node.data.path)" @edge-click="({edge}) => emit('open-relationship', edge.data.source, edge.data.target)" />
        </div>
    </section>
</template>
