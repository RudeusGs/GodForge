<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import GodForgeMark from '@/components/auth/GodForgeMark.vue';
import StudioLanguageSwitcher from '@/components/studio/StudioLanguageSwitcher.vue';
import GfThemeToggle from '@/components/ui/GfThemeToggle.vue';
import GfBadge from '@/components/ui/GfBadge.vue';
import { useAuthStore } from '@/stores/auth.store';
import { tokenizeCodeLine } from '@/utils/codeTokenizer';

const authStore = useAuthStore();
const { t } = useI18n();
const isAuthenticated = computed(() => authStore.isAuthenticated);

interface SampleNode {
    id: string;
    label: string;
    path: string;
    kind: 'scene' | 'script' | 'resource' | 'shader';
    x: number;
    y: number;
    inCount: number;
    outCount: number;
    deps: string[];
    code: string;
}

const sampleNodes: SampleNode[] = [
    {
        id: 'overworld',
        label: 'overworld.tscn',
        path: 'scenes/world/overworld.tscn',
        kind: 'scene',
        x: 34,
        y: 66,
        inCount: 1,
        outCount: 3,
        deps: ['scripts/world/overworld.gd', 'scenes/entities/player.tscn', 'resources/player_stats.tres'],
        code: `[gd_scene load_steps=4 format=3 uid="uid://overworld"]\n[ext_resource type="Script" path="res://scripts/world/overworld.gd" id="1"]\n[ext_resource type="PackedScene" path="res://scenes/entities/player.tscn" id="2"]\n[node name="Overworld" type="Node2D"]\nscript = ExtResource("1")\n[connection signal="health_changed" from="Player" to="HUD" method="_on_health"]`,
    },
    {
        id: 'player',
        label: 'player.gd',
        path: 'scripts/entities/player.gd',
        kind: 'script',
        x: 274,
        y: 34,
        inCount: 2,
        outCount: 1,
        deps: ['resources/player_stats.tres'],
        code: `extends CharacterBody2D\nclass_name EmberPlayer\n\nsignal health_changed(current: int, maximum: int)\n@export var stats: PlayerStats\n\nfunc apply_damage(amount: int) -> void:\n    stats.hp = max(0, stats.hp - amount)\n    health_changed.emit(stats.hp, stats.max_hp)`,
    },
    {
        id: 'stats',
        label: 'player_stats.tres',
        path: 'resources/player_stats.tres',
        kind: 'resource',
        x: 274,
        y: 148,
        inCount: 2,
        outCount: 0,
        deps: [],
        code: `[gd_resource type="Resource" script_class="PlayerStats" load_steps=2 format=3]\n[ext_resource type="Script" path="res://scripts/data/player_stats.gd" id="1"]\n[resource]\nscript = ExtResource("1")\nmax_hp = 120\nmove_speed = 260.0`,
    },
    {
        id: 'shader',
        label: 'ember_glow.gdshader',
        path: 'shaders/ember_glow.gdshader',
        kind: 'shader',
        x: 500,
        y: 92,
        inCount: 1,
        outCount: 0,
        deps: [],
        code: `shader_type canvas_item;\nuniform vec4 glow_color : source_color = vec4(0.20, 0.35, 0.90, 1.0);\nuniform float pulse_speed = 2.4;\n\nvoid fragment() {\n    vec4 tex = texture(TEXTURE, UV);\n    COLOR = mix(tex, glow_color, 0.25);\n}`,
    },
];

const selectedSampleId = ref<string>('player');
const selectedSample = computed(() => sampleNodes.find(n => n.id === selectedSampleId.value) ?? sampleNodes[0]!);
const previewLines = computed(() =>
    selectedSample.value.code.split('\n').map((line, i) => ({
        number: i + 1,
        tokens: tokenizeCodeLine(line, selectedSample.value.path),
    }))
);

function kindAccent(kind: SampleNode['kind']): string {
    if (kind === 'scene') return 'var(--gf-node-scene)';
    if (kind === 'script') return 'var(--gf-node-script)';
    if (kind === 'resource') return 'var(--gf-node-resource)';
    return 'var(--gf-node-shader)';
}
function kindIcon(kind: SampleNode['kind']): string {
    if (kind === 'scene') return 'bi-boxes';
    if (kind === 'script') return 'bi-file-earmark-code';
    if (kind === 'resource') return 'bi-box-seam';
    return 'bi-stars';
}
function tokenClass(kind: string): string {
    switch (kind) {
        case 'keyword': return 'text-[var(--gf-syn-keyword)] font-medium';
        case 'type': return 'text-[var(--gf-syn-type)]';
        case 'string': return 'text-[var(--gf-syn-string)]';
        case 'comment': return 'text-[var(--gf-syn-comment)] italic';
        case 'number': return 'text-[var(--gf-syn-number)]';
        case 'section': return 'text-[var(--gf-syn-section)] font-semibold';
        default: return 'text-[var(--gf-text)]';
    }
}
</script>

<template>
    <div class="min-h-screen bg-[var(--gf-bg)] text-[var(--gf-text)]">
        <!-- Minimal Editorial Studio Header -->
        <header class="sticky top-0 z-30 border-b border-[var(--gf-border)] bg-[var(--gf-surface)]/95 backdrop-blur-md">
            <div class="mx-auto flex min-h-15 max-w-7xl flex-wrap items-center justify-between gap-x-4 gap-y-2 px-4 py-2 sm:px-6 lg:px-8">
                <router-link to="/" :aria-label="$t('ui.godforgeHome')" class="min-w-0 shrink-0">
                    <GodForgeMark studio />
                </router-link>

                <nav class="hidden items-center gap-7 text-xs font-medium text-[var(--gf-text-secondary)] md:flex" :aria-label="$t('ui.primaryNavigation')">
                    <a href="#preview" class="transition hover:text-[var(--gf-brand)]">{{ t('public.landing.navProduct') }}</a>
                    <a href="#capabilities" class="transition hover:text-[var(--gf-brand)]">{{ t('public.landing.navFeatures') }}</a>
                    <a href="#workflow" class="transition hover:text-[var(--gf-brand)]">{{ t('public.landing.navWorkflow') }}</a>
                    <a href="#principles" class="transition hover:text-[var(--gf-brand)]">{{ t('public.landing.navPrinciples') }}</a>
                </nav>

                <div class="flex shrink-0 items-center gap-2">
                    <StudioLanguageSwitcher compact />
                    <GfThemeToggle />
                    <router-link v-if="!isAuthenticated" to="/login" class="workspace-button min-h-8 px-3 text-xs">
                        {{ t('common.actions.signIn') }}
                    </router-link>
                    <router-link :to="isAuthenticated ? '/dashboard' : '/register'" class="gf-btn-primary min-h-8 px-3.5 text-xs">
                        <span class="truncate">{{ isAuthenticated ? t('common.actions.openDashboard') : t('common.actions.getStarted') }}</span>
                        <span aria-hidden="true">→</span>
                    </router-link>
                </div>
            </div>
        </header>

        <main>
            <!-- Hero Section -->
            <section class="relative overflow-hidden border-b border-[var(--gf-border)] gf-blueprint-grid">
                <div class="landing-intro mx-auto max-w-[1510px] px-4 py-10 sm:px-6 lg:px-8">
                    <div class="min-w-0">
                        <div class="inline-flex items-center gap-2 rounded-md border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] px-3 py-1 font-mono text-[11px] font-medium text-[var(--gf-brand)] shadow-[var(--gf-shadow-xs)]">
                            <span class="h-1.5 w-1.5 rounded-full bg-[var(--gf-brand)]" aria-hidden="true" />
                            <span>{{ t('public.landing.eyebrow') }}</span>
                        </div>

                        <h1 class="mt-6 text-4xl font-bold tracking-tight text-[var(--gf-text)] sm:text-6xl lg:text-[4rem] lg:leading-[1.06]">
                            {{ t('public.landing.heroTitleLine1') }}<br />
                            <span class="text-[var(--gf-brand)]">{{ t('public.landing.heroTitleAccent') }}</span>
                        </h1>

                        <p class="mt-5 max-w-2xl text-base leading-relaxed text-[var(--gf-text-secondary)]">
                            {{ t('public.landing.heroDescription') }}
                        </p>

                        <div class="mt-8 flex flex-wrap items-center gap-3">
                            <router-link :to="isAuthenticated ? '/dashboard' : '/register'" class="gf-btn-primary min-h-10 px-5 text-sm">
                                {{ isAuthenticated ? t('common.actions.openDashboard') : t('public.landing.heroPrimaryCta') }}
                                <span aria-hidden="true">→</span>
                            </router-link>
                            <a href="#preview" class="workspace-button min-h-10 px-5 text-sm">
                                {{ t('public.landing.heroSecondaryCta') }}
                                <span aria-hidden="true">↓</span>
                            </a>
                        </div>

                        <ul class="mt-8 flex flex-wrap items-center justify-center gap-x-6 gap-y-2 text-xs text-[var(--gf-text-muted)]">
                            <li class="inline-flex items-center gap-1.5"><i class="bi bi-check2 text-[var(--gf-brand)]" aria-hidden="true" /> {{ t('public.landing.highlights.gitTruth') }}</li>
                            <li class="inline-flex items-center gap-1.5"><i class="bi bi-check2 text-[var(--gf-brand)]" aria-hidden="true" /> {{ t('public.landing.highlights.commitBound') }}</li>
                            <li class="inline-flex items-center gap-1.5"><i class="bi bi-check2 text-[var(--gf-brand)]" aria-hidden="true" /> {{ t('public.landing.highlights.noExec') }}</li>
                            <li class="inline-flex items-center gap-1.5"><i class="bi bi-check2 text-[var(--gf-brand)]" aria-hidden="true" /> {{ t('public.landing.highlights.aiBoundary') }}</li>
                        </ul>
                    </div>

                    <!-- Interactive Illustrative Digital Blueprint Preview -->
                    <section id="preview" aria-labelledby="preview-heading" class="min-w-0 overflow-hidden rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] shadow-[var(--gf-shadow-float)]">
                        <div class="flex flex-wrap items-center justify-between gap-2 border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-4 py-2.5">
                            <div class="flex items-center gap-2.5">
                                <span class="flex gap-1.5" aria-hidden="true">
                                    <span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-border-strong)]" />
                                    <span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-border-strong)]" />
                                    <span class="h-2.5 w-2.5 rounded-full bg-[var(--gf-border-strong)]" />
                                </span>
                                <h2 id="preview-heading" class="font-mono text-xs font-semibold text-[var(--gf-text)]">
                                    {{ t('public.landing.preview.title') }}
                                </h2>
                            </div>
                            <div class="flex flex-wrap items-center gap-2">
                                <GfBadge tone="brand">{{ t('public.landing.preview.badge') }}</GfBadge>
                                <GfBadge tone="neutral">{{ t('public.landing.preview.readOnly') }}</GfBadge>
                            </div>
                        </div>

                        <div class="grid min-w-0 grid-cols-1 xl:grid-cols-12">
                            <!-- Interactive Sample Blueprint Canvas -->
                            <div class="relative min-h-[300px] min-w-0 border-b border-[var(--gf-border)] p-4 gf-dot-grid xl:col-span-7 xl:border-b-0 xl:border-r">
                                <p class="mb-3 text-xs text-[var(--gf-text-muted)]">{{ t('public.landing.preview.subtitle') }}</p>

                                <!-- Illustrative SVG Connector Wires -->
                                <div class="relative h-[230px] w-full overflow-x-auto">
                                    <div class="relative h-full min-w-[680px]">
                                        <svg class="pointer-events-none absolute inset-0 h-full w-full" aria-hidden="true">
                                            <path d="M 222 98 C 248 98, 248 64, 274 64" fill="none" stroke="var(--gf-brand)" stroke-width="1.6" />
                                            <path d="M 222 104 C 248 104, 248 176, 274 176" fill="none" stroke="var(--gf-border-strong)" stroke-width="1.5" />
                                            <path d="M 462 64 C 482 64, 482 122, 500 122" fill="none" stroke="var(--gf-accent)" stroke-width="1.5" />
                                        </svg>

                                        <button
                                            v-for="node in sampleNodes"
                                            :key="node.id"
                                            type="button"
                                            class="absolute flex w-[188px] overflow-hidden rounded-lg border bg-[var(--gf-surface)] text-left transition"
                                            :class="selectedSampleId === node.id
                                                ? 'border-[var(--gf-brand)] shadow-[0_0_0_2px_var(--gf-brand-soft),var(--gf-shadow-md)]'
                                                : 'border-[var(--gf-border-strong)] hover:border-[var(--gf-brand)]/70 shadow-[var(--gf-shadow-xs)]'"
                                            :style="{ left: `${node.x}px`, top: `${node.y}px` }"
                                            :aria-pressed="selectedSampleId === node.id"
                                            @click="selectedSampleId = node.id"
                                        >
                                            <span class="w-1 shrink-0" :style="{ backgroundColor: kindAccent(node.kind) }" aria-hidden="true" />
                                            <span class="min-w-0 flex-1 px-2.5 py-2">
                                                <span class="flex items-center gap-1.5">
                                                    <i class="bi text-xs" :class="kindIcon(node.kind)" :style="{ color: kindAccent(node.kind) }" aria-hidden="true" />
                                                    <span class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ node.label }}</span>
                                                </span>
                                                <span class="mt-0.5 block font-mono text-[10px] text-[var(--gf-text-muted)]">
                                                    {{ node.kind }} {{ $t('ui.in') }} {{ node.inCount }} {{ $t('ui.out') }} {{ node.outCount }}
                                                </span>
                                            </span>
                                        </button>
                                    </div>
                                </div>

                                <div class="mt-2 flex flex-wrap items-center gap-2 text-[11px]">
                                    <GfBadge tone="success">{{ t('public.landing.preview.healthLabel') }}: 98/100</GfBadge>
                                    <GfBadge tone="neutral">{{ t('public.landing.preview.nodesLabel') }}: 4</GfBadge>
                                    <GfBadge tone="neutral">{{ t('public.landing.preview.cyclesLabel') }}: 0</GfBadge>
                                </div>
                            </div>

                            <!-- Sample Read-Only Source Inspector -->
                            <div class="flex min-w-0 flex-col bg-[var(--gf-surface)] xl:col-span-5">
                                <div class="flex items-center justify-between border-b border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2">
                                    <div class="min-w-0">
                                        <p class="truncate font-mono text-xs font-semibold text-[var(--gf-text)]">{{ selectedSample.path }}</p>
                                        <p class="font-mono text-[10px] text-[var(--gf-text-muted)]">{{ t('public.landing.preview.inspectorTabCode') }} · {{ selectedSample.kind }}</p>
                                    </div>
                                    <GfBadge tone="brand">{{ t('common.status.readOnly') }}</GfBadge>
                                </div>
                                <pre class="m-0 flex-1 overflow-x-auto p-3 font-mono text-[11px] leading-relaxed"><code><span v-for="line in previewLines" :key="line.number" class="flex"><span class="mr-3 inline-block w-5 select-none text-right text-[var(--gf-text-muted)]">{{ line.number }}</span><span><span v-for="(tok, idx) in line.tokens" :key="idx" :class="tokenClass(tok.kind)">{{ tok.text }}</span></span></span></code></pre>
                                <div v-if="selectedSample.deps.length" class="border-t border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3.5 py-2 text-[11px]">
                                    <span class="font-semibold text-[var(--gf-text-muted)]">{{ t('public.landing.preview.inspectorTabDeps') }}:</span>
                                    <span class="ml-1.5 font-mono text-[var(--gf-brand)]">{{ selectedSample.deps.join(' · ') }}</span>
                                </div>
                            </div>
                        </div>
                    </section>
                </div>
            </section>

            <!-- Capabilities Section -->
            <section id="capabilities" class="mx-auto max-w-7xl px-4 py-10 sm:px-6 lg:px-8">
                <p class="font-mono text-xs font-semibold uppercase tracking-wider text-[var(--gf-brand)]">{{ t('public.landing.pillarsEyebrow') }}</p>
                <h2 class="mt-2 max-w-2xl text-2xl font-bold tracking-tight sm:text-3xl">{{ t('public.landing.pillarsTitle') }}</h2>

                <div class="mt-8 grid gap-4 md:grid-cols-2">
                    <article class="gf-card p-6">
                        <span class="flex h-9 w-9 items-center justify-center rounded-md bg-[var(--gf-node-scene-soft)] text-[var(--gf-node-scene)]" aria-hidden="true">
                            <i class="bi bi-diagram-3 text-base" />
                        </span>
                        <h3 class="mt-4 text-base font-semibold text-[var(--gf-text)]">{{ t('public.landing.pillars.architectureTitle') }}</h3>
                        <p class="mt-2 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.pillars.architectureBody') }}</p>
                    </article>

                    <article class="gf-card p-6">
                        <span class="flex h-9 w-9 items-center justify-center rounded-md bg-[var(--gf-node-script-soft)] text-[var(--gf-node-script)]" aria-hidden="true">
                            <i class="bi bi-boxes text-base" />
                        </span>
                        <h3 class="mt-4 text-base font-semibold text-[var(--gf-text)]">{{ t('public.landing.pillars.scenesTitle') }}</h3>
                        <p class="mt-2 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.pillars.scenesBody') }}</p>
                    </article>

                    <article class="gf-card p-6">
                        <span class="flex h-9 w-9 items-center justify-center rounded-md bg-[var(--gf-node-shader-soft)] text-[var(--gf-node-shader)]" aria-hidden="true">
                            <i class="bi bi-shield-lock text-base" />
                        </span>
                        <h3 class="mt-4 text-base font-semibold text-[var(--gf-text)]">{{ t('public.landing.pillars.vaultTitle') }}</h3>
                        <p class="mt-2 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.pillars.vaultBody') }}</p>
                    </article>

                    <article class="gf-card p-6">
                        <span class="flex h-9 w-9 items-center justify-center rounded-md bg-[var(--gf-node-resource-soft)] text-[var(--gf-node-resource)]" aria-hidden="true">
                            <i class="bi bi-file-earmark-bar-graph text-base" />
                        </span>
                        <h3 class="mt-4 text-base font-semibold text-[var(--gf-text)]">{{ t('public.landing.pillars.findingsTitle') }}</h3>
                        <p class="mt-2 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.pillars.findingsBody') }}</p>
                    </article>
                </div>
            </section>

            <!-- Workflow Section -->
            <section id="workflow" class="border-y border-[var(--gf-border)] bg-[var(--gf-surface)]">
                <div class="mx-auto max-w-7xl px-4 py-10 sm:px-6 lg:px-8">
                    <p class="font-mono text-xs font-semibold uppercase tracking-wider text-[var(--gf-brand)]">{{ t('public.landing.workflowEyebrow') }}</p>
                    <h2 class="mt-2 text-2xl font-bold tracking-tight sm:text-3xl">{{ t('public.landing.workflowTitle') }}</h2>

                    <ol class="mt-8 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
                        <li v-for="(step, idx) in [
                            { title: t('public.landing.workflowSteps.s1Title'), body: t('public.landing.workflowSteps.s1Body') },
                            { title: t('public.landing.workflowSteps.s2Title'), body: t('public.landing.workflowSteps.s2Body') },
                            { title: t('public.landing.workflowSteps.s3Title'), body: t('public.landing.workflowSteps.s3Body') },
                            { title: t('public.landing.workflowSteps.s4Title'), body: t('public.landing.workflowSteps.s4Body') },
                        ]" :key="idx" class="rounded-lg border border-[var(--gf-border)] bg-[var(--gf-canvas)] p-5">
                            <span class="font-mono text-xs font-bold text-[var(--gf-brand)]">0{{ idx + 1 }}</span>
                            <h3 class="mt-2 text-sm font-semibold text-[var(--gf-text)]">{{ step.title }}</h3>
                            <p class="mt-1.5 text-xs leading-relaxed text-[var(--gf-text-secondary)]">{{ step.body }}</p>
                        </li>
                    </ol>
                </div>
            </section>

            <!-- Engineering Principles & Final CTA -->
            <section id="principles" class="mx-auto max-w-7xl px-4 py-10 sm:px-6 lg:px-8">
                <div class="grid gap-6 lg:grid-cols-12">
                    <div class="gf-card p-6 lg:col-span-7">
                        <p class="font-mono text-xs font-semibold uppercase tracking-wider text-[var(--gf-brand)]">{{ t('public.landing.principlesEyebrow') }}</p>
                        <h2 class="mt-2 text-2xl font-bold tracking-tight">{{ t('public.landing.principlesTitle') }}</h2>
                        <p class="mt-3 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.principlesBody') }}</p>
                        <div class="mt-6 grid gap-2.5 sm:grid-cols-2">
                            <div v-for="(rule, idx) in [
                                t('public.landing.rules.r1'),
                                t('public.landing.rules.r2'),
                                t('public.landing.rules.r3'),
                                t('public.landing.rules.r4'),
                            ]" :key="idx" class="flex items-center gap-2.5 rounded-md border border-[var(--gf-border)] bg-[var(--gf-canvas)] px-3 py-2.5 text-xs font-medium text-[var(--gf-text)]">
                                <span class="font-mono text-[11px] font-bold text-[var(--gf-brand)]">0{{ idx + 1 }}</span>
                                <span>{{ rule }}</span>
                            </div>
                        </div>
                    </div>

                    <div class="gf-card flex flex-col justify-between p-6 gf-dot-grid lg:col-span-5">
                        <div>
                            <h2 class="text-2xl font-bold tracking-tight">{{ t('public.landing.ctaTitle') }}</h2>
                            <p class="mt-3 text-sm leading-relaxed text-[var(--gf-text-secondary)]">{{ t('public.landing.ctaBody') }}</p>
                        </div>
                        <div class="mt-6 flex flex-wrap gap-3">
                            <router-link :to="isAuthenticated ? '/dashboard' : '/register'" class="gf-btn-primary min-h-10 px-5 text-sm">
                                {{ isAuthenticated ? t('common.actions.openDashboard') : t('public.landing.heroPrimaryCta') }} →
                            </router-link>
                            <router-link v-if="!isAuthenticated" to="/login" class="workspace-button min-h-10 px-4 text-sm">
                                {{ t('common.actions.signIn') }}
                            </router-link>
                        </div>
                    </div>
                </div>
            </section>
        </main>

        <footer class="border-t border-[var(--gf-border)] bg-[var(--gf-surface)]">
            <div class="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-4 py-8 text-xs text-[var(--gf-text-muted)] sm:px-6 lg:px-8">
                <div class="space-y-1">
                    <GodForgeMark studio />
                    <p>{{ t('public.landing.footerCopy') }}</p>
                </div>
                <div class="flex flex-wrap items-center gap-5">
                    <span>{{ t('public.landing.footerMeta') }}</span>
                    <router-link v-if="!isAuthenticated" to="/login" class="font-medium text-[var(--gf-text-secondary)] hover:text-[var(--gf-brand)]">{{ t('common.actions.signIn') }}</router-link>
                    <router-link :to="isAuthenticated ? '/dashboard' : '/register'" class="font-medium text-[var(--gf-brand)] hover:underline">
                        {{ isAuthenticated ? t('common.actions.openDashboard') : t('common.actions.getStarted') }}
                    </router-link>
                </div>
            </div>
        </footer>
    </div>
</template>

<style scoped>
.landing-intro{display:grid;gap:24px;align-items:center}@media(min-width:1024px){.landing-intro{grid-template-columns:minmax(280px,.72fr) minmax(0,1.45fr);min-height:65svh}.landing-intro h1{font-size:clamp(2.5rem,3.6vw,4.1rem)}}
@media (prefers-reduced-motion: reduce) {
    *, *::before, *::after { animation-duration: 0.01ms !important; animation-iteration-count: 1 !important; transition-duration: 0.01ms !important; scroll-behavior: auto !important; }
}
</style>
