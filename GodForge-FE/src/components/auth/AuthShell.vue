<script setup lang="ts">
import { computed } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import GodForgeMark from './GodForgeMark.vue';
import StudioLanguageSwitcher from '@/components/studio/StudioLanguageSwitcher.vue';
import GfThemeToggle from '@/components/ui/GfThemeToggle.vue';

const route = useRoute();
const { t } = useI18n();

const isRegister = computed(() => route.name === 'register');
const isRecovery = computed(() => route.name === 'forgotPassword' || route.name === 'resetPassword');
</script>

<template>
    <main class="flex min-h-[100svh] flex-col bg-[var(--gf-bg)] text-[var(--gf-text)]">
        <!-- Studio Auth Top Bar -->
        <header class="border-b border-[var(--gf-border)] bg-[var(--gf-surface)]">
            <div class="mx-auto flex h-14 max-w-7xl items-center justify-between gap-3 px-4 sm:px-6">
                <router-link to="/" :aria-label="$t('ui.godforgeHome')">
                    <GodForgeMark studio />
                </router-link>
                <div class="flex items-center gap-2">
                    <StudioLanguageSwitcher compact />
                    <GfThemeToggle />
                    <span class="hidden text-xs text-[var(--gf-text-muted)] sm:inline">
                        {{ isRecovery ? t('public.auth.rememberedPassword') : isRegister ? t('public.auth.alreadyMember') : t('public.auth.newToGodForge') }}
                    </span>
                    <router-link
                        class="workspace-button min-h-8 px-3 text-xs"
                        :to="{ path: isRecovery || isRegister ? '/login' : '/register', query: route.query.returnTo ? { returnTo: route.query.returnTo } : undefined }"
                    >
                        {{ isRecovery || isRegister ? t('public.auth.signIn') : t('public.auth.createAccount') }}
                    </router-link>
                </div>
            </div>
        </header>

        <!-- Split-Screen Digital Blueprint Auth Composition -->
        <div class="mx-auto grid w-full max-w-7xl flex-1 items-center gap-8 px-4 py-8 sm:px-6 lg:grid-cols-12 lg:py-12">
            <!-- Left: Blueprint Architecture Illustration & Signals (hidden on very small mobile to prioritize form) -->
            <section
                :aria-label="$t('ui.aboutGodforge')"
                class="hidden flex-col justify-between rounded-xl border border-[var(--gf-border)] p-8 gf-blueprint-grid lg:col-span-6 lg:flex"
                :class="isRegister ? 'lg:col-span-5' : 'lg:col-span-6'"
            >
                <div>
                    <p class="font-mono text-[11px] font-semibold uppercase tracking-widest text-[var(--gf-brand)]">
                        {{ isRecovery ? t('public.auth.indexRecovery') : t('public.auth.indexWorkspace') }}
                    </p>
                    <h2 class="mt-4 text-4xl font-bold leading-[1.05] tracking-tight text-[var(--gf-text)]">
                        {{ isRecovery ? t('public.auth.recoveryTitle') : t('public.auth.heroTitle') }}<br />
                        <span class="text-[var(--gf-brand)]">{{ isRecovery ? t('public.auth.recoveryAccent') : t('public.auth.heroAccent') }}</span>
                    </h2>
                    <p class="mt-4 max-w-md text-sm leading-relaxed text-[var(--gf-text-secondary)]">
                        {{ isRecovery ? t('public.auth.recoveryDescription') : t('public.auth.heroDescription') }}
                    </p>
                </div>

                <!-- Architectural Blueprint Diagram (Godot Nodes + Mini Read-Only Inspector) -->
                <div class="my-8 rounded-lg border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-4 shadow-[var(--gf-shadow-sm)]" aria-hidden="true">
                    <div class="flex items-center justify-between border-b border-[var(--gf-border)] pb-2.5 font-mono text-[10px] text-[var(--gf-text-muted)]">
                        <span>BLUEPRINT · res://scenes/world/overworld.tscn</span>
                        <span class="rounded bg-[var(--gf-brand-soft)] px-1.5 py-0.5 text-[var(--gf-brand)]">commit a681dca9</span>
                    </div>
                    <div class="mt-3.5 grid grid-cols-3 gap-2.5 font-mono text-[11px]">
                        <div class="rounded-md border border-[var(--gf-node-scene)]/40 bg-[var(--gf-canvas)] p-2.5">
                            <span class="block text-[9px] uppercase text-[var(--gf-node-scene)]">Scene</span>
                            <strong class="mt-0.5 block truncate text-[var(--gf-text)]">overworld.tscn</strong>
                            <span class="text-[10px] text-[var(--gf-text-muted)]">{{ $t('ui.5Nodes2Sig') }}</span>
                        </div>
                        <div class="rounded-md border border-[var(--gf-node-script)]/40 bg-[var(--gf-canvas)] p-2.5">
                            <span class="block text-[9px] uppercase text-[var(--gf-node-script)]">Script</span>
                            <strong class="mt-0.5 block truncate text-[var(--gf-text)]">player.gd</strong>
                            <span class="text-[10px] text-[var(--gf-text-muted)]">CharacterBody2D</span>
                        </div>
                        <div class="rounded-md border border-[var(--gf-node-resource)]/40 bg-[var(--gf-canvas)] p-2.5">
                            <span class="block text-[9px] uppercase text-[var(--gf-node-resource)]">{{ $t('ui.resource') }}</span>
                            <strong class="mt-0.5 block truncate text-[var(--gf-text)]">stats.tres</strong>
                            <span class="text-[10px] text-[var(--gf-text-muted)]">{{ $t('ui.0Cycles98100') }}</span>
                        </div>
                    </div>
                </div>

                <div class="grid grid-cols-3 gap-3 border-t border-[var(--gf-border)] pt-4 text-xs">
                    <div>
                        <strong class="block text-[var(--gf-text)]">{{ t('public.auth.signal1Title') }}</strong>
                        <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('public.auth.signal1Body') }}</span>
                    </div>
                    <div>
                        <strong class="block text-[var(--gf-text)]">{{ t('public.auth.signal2Title') }}</strong>
                        <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('public.auth.signal2Body') }}</span>
                    </div>
                    <div>
                        <strong class="block text-[var(--gf-text)]">{{ t('public.auth.signal3Title') }}</strong>
                        <span class="text-[11px] text-[var(--gf-text-muted)]">{{ t('public.auth.signal3Body') }}</span>
                    </div>
                </div>
            </section>

            <!-- Right: Focused Authentication Form Card -->
            <section
                :aria-label="$t('ui.accountForm')"
                class="mx-auto w-full rounded-xl border border-[var(--gf-border-strong)] bg-[var(--gf-surface)] p-6 shadow-[var(--gf-shadow-md)] sm:p-8 auth-form-column"
            >
                <slot />
            </section>
        </div>

        <footer class="border-t border-[var(--gf-border)] bg-[var(--gf-surface)]">
            <div class="mx-auto flex max-w-7xl items-center justify-between px-4 py-3 text-[11px] text-[var(--gf-text-muted)] sm:px-6">
                <span>{{ t('public.auth.footerLeft') }}</span>
                <span class="hidden sm:inline">{{ t('public.auth.footerRight') }}</span>
            </div>
        </footer>
    </main>
</template>

<style scoped>
.auth-form-column{max-width:430px;width:100%;margin-inline:auto}@media(min-width:1024px){.auth-form-column{grid-column:span 6}}
</style>
