<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { intelligenceApi, type SceneDetail, type SceneNode, type SceneSummary, type ScriptSummary } from '@/api/intelligence.api';
import { repositoryApi } from '@/api/repository/repository.api';
import { useProjectIntelligenceContext } from '@/features/intelligence/useProjectContext';
import { formatSeverityLabel, formatStatusLabel } from '@/i18n/labels';
import { normalizeRepoPath } from '@/utils/codeTokenizer';
import ResourceState from '@/components/workspace/ResourceState.vue';
import SplitPane from '@/layouts/SplitPane.vue';
import StudioCodeViewer from '@/components/studio/StudioCodeViewer.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import GfEmptyState from '@/components/ui/GfEmptyState.vue';

const route = useRoute();
const { t } = useI18n();
const { org, project, revisions, selectedCommit, loading, error, loadContext, realtimeVersion } = useProjectIntelligenceContext();

const treeOpen = ref(true);
const inspectOpen = ref(false);
let listGeneration = 0;
let detailGeneration = 0;
const activeTab = ref<'scenes' | 'scripts'>('scenes');
const scenes = ref<SceneSummary[]>([]);
const scripts = ref<ScriptSummary[]>([]);
const selectedSceneId = ref('');
const sceneDetail = ref<SceneDetail | null>(null);
const selectedNode = ref<SceneNode | null>(null);
const search = ref('');
const nodeSearch = ref('');
const collapsedPaths = ref<Set<string>>(new Set());

// Embedded real read-only source preview for attached scripts / scripts list
const previewSourcePath = ref('');
const previewSourceContent = ref<string | null>(null);
const previewSourceSize = ref<number | undefined>(undefined);
const previewSourceLoading = ref(false);
const previewSourceError = ref<string | null>(null);
const previewFullscreen = ref(false);
let sourceGen = 0;

const filteredNodes = computed(() => {
    const all = sceneDetail.value?.nodes ?? [];
    const q = nodeSearch.value.trim().toLowerCase();
    if (q) {
        return all.filter(n => n.nodeName.toLowerCase().includes(q) || n.nodeType.toLowerCase().includes(q) || (n.scriptPath ?? '').toLowerCase().includes(q));
    }
    return all.filter(n => {
        for (const collapsed of collapsedPaths.value) {
            if (n.nodePath !== collapsed && n.nodePath.startsWith(`${collapsed}/`)) return false;
        }
        return true;
    });
});

function hasChildren(node: SceneNode): boolean {
    const all = sceneDetail.value?.nodes ?? [];
    return all.some(other => other.parentPath === node.nodePath && other.nodePath !== node.nodePath);
}

function toggleCollapse(nodePath: string) {
    const next = new Set(collapsedPaths.value);
    if (next.has(nodePath)) next.delete(nodePath);
    else next.add(nodePath);
    collapsedPaths.value = next;
}

function expandAllNodes() {
    collapsedPaths.value = new Set();
}

function collapseAllNodes() {
    const all = sceneDetail.value?.nodes ?? [];
    const parents = new Set<string>();
    for (const n of all) {
        if (n.depth > 0 && hasChildren(n)) parents.add(n.nodePath);
    }
    collapsedPaths.value = parents;
}

async function openScriptSource(rawPath: string) {
    if (!project.value || !selectedCommit.value || !rawPath) return;
    const normalized = normalizeRepoPath(rawPath);
    previewSourcePath.value = normalized;
    previewSourceContent.value = null;
    previewSourceError.value = null;
    previewSourceLoading.value = true;
    const gen = ++sourceGen;
    try {
        const res = (await repositoryApi.blob(project.value.id, selectedCommit.value, normalized)).data;
        if (gen !== sourceGen) return;
        previewSourceContent.value = res.content;
        previewSourceSize.value = res.size;
    } catch {
        if (gen !== sourceGen) return;
        previewSourceError.value = t('intelligence.codeViewer.errorLoad');
    } finally {
        if (gen === sourceGen) previewSourceLoading.value = false;
    }
}

function closeSourcePreview() {
    sourceGen++;
    previewSourcePath.value = '';
    previewSourceContent.value = null;
    previewSourceError.value = null;
    previewFullscreen.value = false;
}

async function loadScenesAndScripts() {
    if (!project.value || !selectedCommit.value) return;
    const gen = ++listGeneration;
    detailGeneration++;
    scenes.value = []; scripts.value = []; sceneDetail.value = null; selectedNode.value = null;
    closeSourcePreview();
    collapsedPaths.value = new Set();
    try {
        const [scRes, srRes] = await Promise.all([
            intelligenceApi.listScenes(project.value.id, selectedCommit.value, { search: search.value.trim() || undefined, page: 1, pageSize: 50 }),
            intelligenceApi.listScripts(project.value.id, selectedCommit.value, { search: search.value.trim() || undefined }),
        ]);
        if (gen !== listGeneration) return;
        scenes.value = scRes.data ?? [];
        scripts.value = srRes.data ?? [];
        if (scenes.value.length > 0) {
            const targetPath = typeof route.query.path === 'string' ? route.query.path : '';
            const matched = targetPath
                ? scenes.value.find(s => s.filePath === targetPath || s.filePath.endsWith(`/${targetPath}`))
                : undefined;
            selectedSceneId.value = (matched ?? scenes.value[0]!).id;
            await loadSceneDetail(selectedSceneId.value);
        } else {
            sceneDetail.value = null;
        }
    } catch {
        if (gen === listGeneration) {
            scenes.value = [];
            scripts.value = [];
            sceneDetail.value = null;
        }
    }
}

async function loadSceneDetail(sceneId: string) {
    if (!project.value || !selectedCommit.value || !sceneId) return;
    const gen = ++detailGeneration;
    closeSourcePreview(); selectedNode.value = null; sceneDetail.value = null;
    selectedSceneId.value = sceneId;
    collapsedPaths.value = new Set();
    try {
        const detail = (await intelligenceApi.getSceneDetail(project.value.id, selectedCommit.value, sceneId)).data;
        if (gen !== detailGeneration) return;
        sceneDetail.value = detail;
        selectedNode.value = detail.nodes[0] ?? null;
    } catch {
        if (gen === detailGeneration) sceneDetail.value = null;
    }
}

async function init() {
    await loadContext();
}

watch([selectedCommit, realtimeVersion], () => { void loadScenesAndScripts(); });
onMounted(() => { void init(); });
</script>

<template>
    <ResourceState :loading="loading" :error="error" @retry="init">
        <template v-if="project && org">
            <div class="editor-toolbar">
                <div>
                    <h1 class="text-2xl font-bold tracking-tight text-[var(--gf-text)]">{{ t('intelligence.scenes.title') }}</h1>
                </div>
                <div class="flex flex-wrap items-center gap-2">
                    <select v-if="revisions.length" v-model="selectedCommit" :aria-label="$t('ui.revision')" class="workspace-input mt-0 h-9 w-44 font-mono text-xs">
                        <option v-for="r in revisions" :key="r.commitSha" :value="r.commitSha">{{ r.shortSha }}{{ r.branch ? ` (${r.branch})` : '' }}</option>
                    </select>
                    <button type="button" class="workspace-button min-h-9 text-xs" :class="activeTab === 'scenes' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''" :aria-current="activeTab === 'scenes' ? 'page' : undefined" @click="activeTab = 'scenes'">
                        {{ t('intelligence.scenes.tabScenes', { count: scenes.length }) }}
                    </button>
                    <button type="button" class="workspace-button min-h-9 text-xs" :class="activeTab === 'scripts' ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''" :aria-current="activeTab === 'scripts' ? 'page' : undefined" @click="activeTab = 'scripts'">
                        {{ t('intelligence.scenes.tabScripts', { count: scripts.length }) }}
                    </button>
                </div>
            </div>

            <GfEmptyState v-if="revisions.length === 0" :title="t('intelligence.scenes.emptyTitle')" :description="t('intelligence.scenes.emptyDesc')" icon="bi-boxes" />

            <!-- 3-Pane Scene Explorer -->
            <div v-else-if="activeTab === 'scenes'" class="editor-content">
                <SplitPane v-model:open="treeOpen" :label="t('common.nav.scenesShort')" preference="scene-list"><template #side>
                    <!-- Pane 1: Scene List -->
                    <aside class="pane-scroll p-3">
                        <input v-model="search" type="search" :placeholder="t('intelligence.scenes.filterScenes')" class="workspace-input mt-0 mb-3 h-8 text-xs" @keyup.enter="loadScenesAndScripts" />
                        <ul class="space-y-1">
                            <li v-for="sc in scenes" :key="sc.id">
                                <button
                                    type="button"
                                    class="w-full rounded-md px-2.5 py-2 text-left text-xs transition hover:bg-[var(--gf-surface-secondary)]"
                                    :class="selectedSceneId === sc.id ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                                    @click="loadSceneDetail(sc.id)"
                                >
                                    <p class="truncate font-semibold">{{ sc.sceneName }}.tscn</p>
                                    <p class="mt-0.5 truncate font-mono text-[11px] text-[var(--gf-text-muted)]">{{ sc.filePath }}</p>
                                    <div class="mt-1 flex items-center gap-2 text-[10px] text-[var(--gf-text-secondary)]">
                                        <span>{{ sc.nodeCount }} {{ $t('ui.nodes') }}</span>
                                        <span>· {{ sc.connectionCount }} {{ $t('ui.signals') }}</span>
                                    </div>
                                </button>
                            </li>
                        </ul>
                    </aside>

                    </template><SplitPane v-model:open="inspectOpen" end :label="t('common.shell.details')" :size="330" :min="250" preference="scene-details">
                    <!-- Pane 2: Node Hierarchy Tree -->
                    <section class="pane-scroll flex-1 p-4">
                        <template v-if="sceneDetail">
                            <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] pb-3">
                                <div class="min-w-0">
                                    <h2 class="truncate font-mono text-sm font-semibold text-[var(--gf-text)]">{{ sceneDetail.scene.filePath }}</h2>
                                    <p class="text-xs text-[var(--gf-text-muted)]">{{ sceneDetail.nodes.length }} {{ $t('ui.nodesLabel') }} {{ sceneDetail.connections.length }} {{ $t('ui.signals') }}</p>
                                </div>
                                <button type="button" class="workspace-button min-h-7 px-2 py-1 text-[11px]" @click="openScriptSource(sceneDetail.scene.filePath)">
                                    <i class="bi bi-file-earmark-code" aria-hidden="true" />
                                    .tscn
                                </button>
                            </div>
                            <div class="mt-2.5 flex items-center gap-2">
                                <input v-model="nodeSearch" type="search" :placeholder="t('intelligence.scenes.filterNodes')" class="workspace-input mt-0 h-8 flex-1 text-xs" />
                                <button type="button" class="workspace-button min-h-8 px-2 text-[11px]" @click="expandAllNodes">{{ t('intelligence.scenes.expandAll') }}</button>
                                <button type="button" class="workspace-button min-h-8 px-2 text-[11px]" @click="collapseAllNodes">{{ t('intelligence.scenes.collapseAll') }}</button>
                            </div>
                            <ul class="mt-3 space-y-0.5 font-mono text-xs">
                                <li v-for="node in filteredNodes" :key="node.id">
                                    <div
                                        class="flex items-center gap-1 rounded-md py-1 pr-2 transition hover:bg-[var(--gf-surface-secondary)]"
                                        :class="selectedNode?.id === node.id ? 'bg-[var(--gf-brand-soft)] text-[var(--gf-brand)]' : ''"
                                        :style="{ paddingLeft: `${node.depth * 16 + 6}px` }"
                                    >
                                        <button
                                            v-if="hasChildren(node)"
                                            type="button"
                                            class="flex h-5 w-5 shrink-0 items-center justify-center rounded text-[var(--gf-text-muted)] hover:bg-[var(--gf-surface)]"
                                            @click.stop="toggleCollapse(node.nodePath)"
                                        >
                                            <i class="bi text-[10px]" :class="collapsedPaths.has(node.nodePath) ? 'bi-chevron-right' : 'bi-chevron-down'" aria-hidden="true" />
                                        </button>
                                        <span v-else class="w-5 shrink-0" />
                                        <button type="button" class="flex min-w-0 flex-1 items-center gap-1.5 truncate text-left" @click="selectedNode = node; inspectOpen = true">
                                            <i class="bi bi-box text-[var(--gf-node-scene)]" aria-hidden="true" />
                                            <span class="truncate font-medium">{{ node.nodeName }}</span>
                                            <span class="text-[10px] text-[var(--gf-text-muted)]">{{ node.nodeType }}</span>
                                        </button>
                                        <button
                                            v-if="node.scriptPath"
                                            type="button"
                                            class="shrink-0 rounded bg-[var(--gf-node-script-soft)] px-1.5 py-0.5 text-[10px] text-[var(--gf-node-script)] hover:underline"
                                            :title="t('intelligence.scenes.viewScriptCode')"
                                            @click.stop="selectedNode = node; openScriptSource(node.scriptPath!)"
                                        >
                                            <i class="bi bi-file-earmark-code" aria-hidden="true" />
                                        </button>
                                    </div>
                                </li>
                            </ul>

                            <div v-if="sceneDetail.connections.length" class="mt-5 border-t border-[var(--gf-border)] pt-3">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.signalConnections') }}</h3>
                                <ul class="mt-2 space-y-1.5 font-mono text-xs">
                                    <li v-for="c in sceneDetail.connections" :key="c.id" class="gf-card-elevated px-2.5 py-2">
                                        <span class="text-[var(--gf-brand)]">{{ c.fromNodePath }}</span>.<span class="text-[var(--gf-accent)]">{{ c.signalName }}</span> → {{ c.toNodePath }}.{{ c.methodName }}()
                                    </li>
                                </ul>
                            </div>
                        </template>
                        <p v-else class="py-10 text-center text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.selectScenePrompt') }}</p>
                    </section>

                    <template #side>
                    <!-- Pane 3: Node Inspector -->
                    <aside class="pane-scroll p-4">
                        <h2 class="text-sm font-semibold text-[var(--gf-text)]">{{ t('intelligence.scenes.nodeInspector') }}</h2>
                        <template v-if="selectedNode">
                            <p class="mt-2 font-mono text-sm font-semibold text-[var(--gf-brand)]">{{ selectedNode.nodeName }}</p>
                            <p class="font-mono text-xs text-[var(--gf-text-muted)]">{{ selectedNode.nodeType }} · {{ selectedNode.nodePath }}</p>

                            <div v-if="selectedNode.scriptPath" class="gf-card-elevated mt-3 p-2.5 text-xs">
                                <span class="text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.attachedScript') }}</span>
                                <p class="mt-0.5 break-all font-mono text-[var(--gf-node-script)]">{{ selectedNode.scriptPath }}</p>
                                <button type="button" class="gf-btn-primary mt-2 min-h-7 px-2.5 py-1 text-[11px]" @click="openScriptSource(selectedNode.scriptPath!)">
                                    <i class="bi bi-file-earmark-code" aria-hidden="true" />
                                    {{ t('intelligence.scenes.viewScriptCode') }}
                                </button>
                            </div>

                            <div v-if="selectedNode.groups.length" class="mt-3 flex flex-wrap gap-1.5">
                                <GfBadge v-for="g in selectedNode.groups" :key="g" tone="accent">{{ g }}</GfBadge>
                            </div>

                            <div v-if="Object.keys(selectedNode.properties).length" class="mt-4">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.properties') }}</h3>
                                <dl class="mt-2 space-y-1.5 font-mono text-xs">
                                    <div v-for="(val, key) in selectedNode.properties" :key="key" class="flex justify-between gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                        <dt class="text-[var(--gf-text-secondary)]">{{ key }}</dt>
                                        <dd class="truncate text-[var(--gf-text)]">{{ val }}</dd>
                                    </div>
                                </dl>
                            </div>

                            <div v-if="selectedNode.references.length" class="mt-4">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.externalRefs') }}</h3>
                                <ul class="mt-2 space-y-1.5 font-mono text-xs">
                                    <li v-for="(r, idx) in selectedNode.references" :key="idx" class="flex items-center justify-between gap-2 rounded bg-[var(--gf-canvas)] px-2.5 py-1.5">
                                        <span class="truncate">{{ r.targetPath }}</span>
                                        <GfBadge :tone="r.targetExists ? 'success' : 'danger'">{{ formatStatusLabel(r.targetExists ? 'ok' : 'missing') }}</GfBadge>
                                    </li>
                                </ul>
                            </div>

                            <div v-if="sceneDetail && sceneDetail.relatedFindings?.length" class="mt-4 border-t border-[var(--gf-border)] pt-4">
                                <h3 class="text-[11px] font-semibold uppercase tracking-wider text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.relatedFindings', { count: sceneDetail.relatedFindings.length }) }}</h3>
                                <ul class="mt-2 space-y-1.5 text-xs">
                                    <li v-for="f in sceneDetail.relatedFindings" :key="f.id" class="rounded bg-[var(--gf-canvas)] p-2">
                                        <div class="flex items-center justify-between gap-2">
                                            <span class="font-mono text-[11px] font-semibold">{{ f.ruleCode }}</span>
                                            <GfBadge :tone="f.severity === 'critical' ? 'danger' : f.severity === 'warning' ? 'warning' : 'brand'">{{ formatSeverityLabel(f.severity) }}</GfBadge>
                                        </div>
                                        <p class="mt-1 text-[11px] text-[var(--gf-text-secondary)]">{{ f.message }}</p>
                                    </li>
                                </ul>
                            </div>

                            <div class="mt-4 flex flex-wrap gap-2 border-t border-[var(--gf-border)] pt-3">
                                <router-link :to="{ name: 'projectDependencyGraph', params: { organizationId: org.id, projectId: project.id }, query: selectedCommit ? { commit: selectedCommit } : undefined }" class="workspace-button text-xs">{{ t('common.nav.dependencyCanvas') }}</router-link>
                                <router-link :to="{ name: 'projectHealth', params: { organizationId: org.id, projectId: project.id }, query: selectedCommit ? { commit: selectedCommit } : undefined }" class="workspace-button text-xs">{{ t('common.nav.health') }}</router-link>
                            </div>
                        </template>
                        <p v-else class="mt-3 text-xs text-[var(--gf-text-muted)]">{{ t('intelligence.scenes.selectScenePrompt') }}</p>
                    </aside></template></SplitPane></SplitPane>

                <!-- Inline Revision-Bound Read-Only Source Panel -->
                <section v-if="previewSourcePath" class="absolute inset-0 z-10 flex flex-col bg-[var(--gf-surface)]">
                    <div class="flex items-center justify-between border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2">
                        <span class="font-mono text-xs font-semibold text-[var(--gf-brand)]">{{ previewSourcePath }}</span>
                        <button type="button" class="gf-icon-btn h-7 w-7" :aria-label="t('common.actions.close')" @click="closeSourcePreview">
                            <i class="bi bi-x-lg text-xs" aria-hidden="true" />
                        </button>
                    </div>
                    <div class="min-h-0 flex-1">
                        <StudioCodeViewer
                            :file-path="previewSourcePath"
                            :content="previewSourceContent"
                            :commit-sha="selectedCommit"
                            :size-bytes="previewSourceSize"
                            :loading="previewSourceLoading"
                            :error="previewSourceError"
                            :expanded="previewFullscreen"
                            @toggle-expand="previewFullscreen = !previewFullscreen"
                        />
                    </div>
                </section>
            </div>

            <!-- Scripts Directory Tab -->
            <SplitPane v-else v-model:open="treeOpen" :label="t('intelligence.scenes.tabScripts',{count:scripts.length})" preference="script-list"><template #side>
                <section class="pane-scroll space-y-1 p-2">
                    <button
                        v-for="s in scripts"
                        :key="s.id"
                        type="button"
                        class="gf-card-elevated block w-full p-3.5 text-left transition hover:border-[var(--gf-brand)]"
                        :class="previewSourcePath === normalizeRepoPath(s.filePath) ? 'border-[var(--gf-brand)] bg-[var(--gf-brand-soft)]/30' : ''"
                        @click="openScriptSource(s.filePath)"
                    >
                        <p class="truncate font-mono text-xs font-semibold text-[var(--gf-node-script)]">{{ s.filePath }}</p>
                        <p class="mt-1 text-xs text-[var(--gf-text-secondary)]">
                            <span v-if="s.className">class_name {{ s.className }} · </span>
                            <span v-if="s.extendsType">extends {{ s.extendsType }} · </span>
                            {{ t('intelligence.codeViewer.linesCount', { count: s.lineCount }) }}
                        </p>
                        <div class="mt-2 flex flex-wrap gap-1.5">
                            <GfBadge tone="brand">{{ s.publicMethodCount }} {{ $t('ui.funcs') }}</GfBadge>
                            <GfBadge tone="accent">{{ s.signalCount }} {{ $t('ui.signals') }}</GfBadge>
                            <GfBadge tone="neutral">{{ s.exportedPropertyCount }} {{ $t('ui.exports') }}</GfBadge>
                        </div>
                    </button>
                    <p v-if="scripts.length === 0" class="py-8 text-center text-sm text-[var(--gf-text-muted)]">{{ $t('ui.noScriptsParsedInThisRevision') }}</p>
                </section></template>
                <section class="flex-1 min-h-0 overflow-hidden">
                    <StudioCodeViewer
                        v-if="previewSourcePath"
                        :file-path="previewSourcePath"
                        :content="previewSourceContent"
                        :commit-sha="selectedCommit"
                        :size-bytes="previewSourceSize"
                        :loading="previewSourceLoading"
                        :error="previewSourceError"
                        :expanded="previewFullscreen"
                        @toggle-expand="previewFullscreen = !previewFullscreen"
                    />
                    <div v-else class="flex h-full flex-col items-center justify-center p-8 text-center">
                        <i class="bi bi-file-earmark-code text-2xl text-[var(--gf-node-script)]" aria-hidden="true" />
                        <p class="mt-2 text-xs text-[var(--gf-text-secondary)]">{{ t('workspace.repository.emptyFilePrompt') }}</p>
                    </div>
                </section>
            </SplitPane>
        </template>
    </ResourceState>
</template>
