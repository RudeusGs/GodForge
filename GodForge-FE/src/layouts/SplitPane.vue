<script setup lang="ts">
import { computed, onScopeDispose, ref, watch } from 'vue';
import { getActivePinia } from 'pinia';
import { useAuthStore } from '@/stores/auth.store';
import { useI18n } from 'vue-i18n';

const props = withDefaults(defineProps<{
    label: string;
    preference: string;
    size?: number;
    min?: number;
    max?: number;
    primaryMin?: number;
    end?: boolean;
    vertical?: boolean;
    toolbar?: boolean;
    fullscreen?: boolean;
}>(), {
    size: 248,
    min: 180,
    max: 520,
    primaryMin: 390,
    toolbar: true,
});

const open = defineModel<boolean>('open', { default: true });
const { t } = useI18n();
const root = ref<HTMLElement>();
const handle = ref<HTMLElement>();
const extent = ref(0);
const requested = ref(props.size);

const overlay = computed(() => extent.value > 0 && extent.value < props.primaryMin + props.min + 8);
watch(overlay, compact => {
    if (compact && !props.end) open.value = false;
});

const maximum = computed(() =>
    Math.max(0, Math.min(props.max, extent.value ? extent.value - (overlay.value ? 0 : props.primaryMin + 6) : props.max))
);
const minimum = computed(() => Math.min(props.min, maximum.value));
const actualSize = computed(() => Math.round(Math.max(minimum.value, Math.min(maximum.value, requested.value))));

const user = getActivePinia() ? useAuthStore().user?.id : undefined;
const key = user ? `godforge:pane:${user}:${props.preference}` : '';
if (key) {
    try {
        const saved = Number(localStorage.getItem(key));
        if (Number.isFinite(saved) && saved >= props.min && saved <= props.max) {
            requested.value = saved;
        }
    } catch {
        /* storage optional */
    }
}

watch(root, (element, _, cleanup) => {
    if (!element) return;
    const measure = () => {
        extent.value = props.vertical ? element.clientHeight : element.clientWidth;
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    cleanup(() => observer.disconnect());
});

function save() {
    if (!key) return;
    try {
        localStorage.setItem(key, String(requested.value));
    } catch {
        /* storage optional */
    }
}

function resize(value: number) {
    requested.value = Math.min(maximum.value, Math.max(minimum.value, value));
}

let drag: { pointer: number; start: number; original: number } | undefined;
const coordinate = (e: PointerEvent) => (props.vertical ? e.clientY : e.clientX);

function start(e: PointerEvent) {
    if (e.button !== 0 || drag) return;
    handle.value?.setPointerCapture(e.pointerId);
    drag = { pointer: e.pointerId, start: coordinate(e), original: actualSize.value };
}

function move(e: PointerEvent) {
    if (drag?.pointer === e.pointerId) {
        resize(drag.original + (coordinate(e) - drag.start) * (props.end ? -1 : 1));
    }
}

function finish(cancelled: boolean) {
    if (!drag) return;
    const { pointer, original } = drag;
    drag = undefined;
    if (cancelled) requested.value = original;
    else save();
    if (handle.value?.hasPointerCapture(pointer)) {
        handle.value.releasePointerCapture(pointer);
    }
}

function keyboard(e: KeyboardEvent) {
    const index = (props.vertical ? ['ArrowUp', 'ArrowDown'] : ['ArrowLeft', 'ArrowRight']).indexOf(e.key);
    if (index >= 0) resize(actualSize.value + (index ? 24 : -24) * (props.end ? -1 : 1));
    else if (e.key === 'Home') resize(props.size);
    else if (e.key === 'End') resize(maximum.value);
    else return;
    e.preventDefault();
    save();
}

onScopeDispose(() => finish(true));
</script>

<template>
    <div class="split-frame">
        <div v-if="toolbar" class="split-toolbar">
            <button type="button" class="split-toggle-btn" :aria-expanded="open" @click="open = !open">
                <i class="bi" :class="end ? 'bi-layout-sidebar-inset-reverse' : 'bi-layout-sidebar-inset'" aria-hidden="true" />
                <span>{{ label }}</span>
            </button>
            <slot name="tools" />
        </div>
        <div
            ref="root"
            class="split-body"
            :class="{ reverse: end, vertical, overlay, fullscreen }"
            :style="{ '--pane-size': actualSize + 'px' }"
        >
            <div v-if="open" class="split-secondary">
                <button v-if="overlay && !end" type="button" class="split-dismiss" @click="open = false">
                    <i class="bi bi-x-lg" aria-hidden="true" />
                    <span>{{ t('common.actions.close') }}</span>
                </button>
                <slot name="side" />
            </div>
            <div
                v-if="open && !overlay && !fullscreen"
                ref="handle"
                role="separator"
                tabindex="0"
                :aria-label="label"
                :title="t('common.shell.resize')"
                :aria-orientation="vertical ? 'horizontal' : 'vertical'"
                :aria-valuemin="minimum"
                :aria-valuemax="maximum"
                :aria-valuenow="actualSize"
                class="split-handle"
                @pointerdown.prevent="start"
                @pointermove="move"
                @pointerup="finish(false)"
                @pointercancel="finish(true)"
                @lostpointercapture="finish(true)"
                @keydown="keyboard"
                @dblclick="resize(props.size); save()"
            />
            <div class="split-primary">
                <slot :overlay="overlay" :close="() => { open = false; }" />
            </div>
        </div>
    </div>
</template>

<style scoped>
.split-frame,
.split-body,
.split-primary,
.split-secondary {
    display: flex;
    position: relative;
    flex: 1;
    min-width: 0;
    min-height: 0;
    overflow: hidden;
}

.split-frame,
.split-primary,
.split-secondary {
    flex-direction: column;
}

.split-toolbar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    flex-wrap: wrap;
    gap: 8px;
    background: var(--gf-surface);
    border-bottom: 1px solid var(--gf-border);
    padding: 5px 12px;
    font-size: 0.78rem;
}

.split-toggle-btn {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    min-height: 28px;
    padding: 3px 9px;
    border-radius: var(--gf-radius-sm);
    border: 1px solid var(--gf-border);
    background: var(--gf-canvas);
    color: var(--gf-text-secondary);
    font-weight: 500;
    transition: border-color 0.14s ease, color 0.14s ease, background-color 0.14s ease;
}

.split-toggle-btn:hover,
.split-toggle-btn[aria-expanded='true'] {
    border-color: var(--gf-brand);
    color: var(--gf-brand);
    background: var(--gf-brand-soft);
}

.split-dismiss {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    align-self: flex-end;
    margin: 6px 8px 2px;
    padding: 4px 9px;
    border-radius: var(--gf-radius-sm);
    border: 1px solid var(--gf-border);
    background: var(--gf-canvas);
    color: var(--gf-text-secondary);
    font-size: 0.75rem;
    font-weight: 500;
}

.split-dismiss:hover {
    border-color: var(--gf-brand);
    color: var(--gf-brand);
}

.split-body.reverse {
    flex-direction: row-reverse;
}

.split-body.vertical {
    flex-direction: column;
}

.split-body.vertical.reverse {
    flex-direction: column-reverse;
}

.split-secondary {
    flex: 0 0 var(--pane-size);
    overflow: auto;
    overscroll-behavior: contain;
    background: var(--gf-surface);
}

.split-primary {
    overscroll-behavior: contain;
}

.split-handle {
    position: relative;
    flex: none;
    width: 6px;
    touch-action: none;
    cursor: col-resize;
    background: var(--gf-border);
    transition: background-color 0.15s ease;
}

.split-handle::after {
    content: '';
    position: absolute;
    left: 50%;
    top: 50%;
    transform: translate(-50%, -50%);
    width: 2px;
    height: 28px;
    border-radius: 2px;
    background: var(--gf-border-strong);
    transition: background-color 0.15s ease;
}

.vertical > .split-handle {
    height: 6px;
    width: 100%;
    cursor: row-resize;
}

.vertical > .split-handle::after {
    width: 28px;
    height: 2px;
}

.split-handle:hover,
.split-handle:focus-visible {
    background: color-mix(in srgb, var(--gf-brand) 32%, var(--gf-border));
    outline: none;
}

.split-handle:hover::after,
.split-handle:focus-visible::after {
    background: var(--gf-brand);
}

.overlay > .split-secondary {
    position: absolute;
    z-index: 8;
    inset: 0 auto 0 0;
    width: min(100%, max(276px, var(--pane-size)));
    border-right: 1px solid var(--gf-border-strong);
    box-shadow: var(--gf-shadow-float);
}

.overlay.reverse > .split-secondary {
    inset: 0 0 0 auto;
    border-right: 0;
    border-left: 1px solid var(--gf-border-strong);
}

.fullscreen > .split-secondary {
    position: absolute;
    inset: 0;
    z-index: 12;
    width: 100%;
}
</style>
