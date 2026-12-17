import feedbackEn from './locales/en/feedback';
import feedbackVi from './locales/vi/feedback';
import uiEn from './locales/en/ui';
import uiVi from './locales/vi/ui';
import { createI18n } from 'vue-i18n';
import { commonEn } from './locales/en/common';
import { publicEn } from './locales/en/public';
import { workspaceEn } from './locales/en/workspace';
import { intelligenceEn } from './locales/en/intelligence';
import { deliveryEn } from './locales/en/delivery';
import { notificationsEn, actionRequiredEn, myWorkReasonEn } from './locales/en/notifications';
import { commonVi } from './locales/vi/common';
import { publicVi } from './locales/vi/public';
import { workspaceVi } from './locales/vi/workspace';
import { intelligenceVi } from './locales/vi/intelligence';
import { deliveryVi } from './locales/vi/delivery';
import { notificationsVi, actionRequiredVi, myWorkReasonVi } from './locales/vi/notifications';

export type AppLocale = 'vi-VN' | 'en-US';

const LOCALE_STORAGE_KEY = 'godforge-locale';

export const messages = {
    'en-US': {
        common: commonEn, ui: uiEn, feedback: feedbackEn,
        public: publicEn,
        workspace: workspaceEn,
        intelligence: intelligenceEn,
        delivery: deliveryEn,
        notifications: notificationsEn,
        actionRequired: actionRequiredEn,
        myWork: myWorkReasonEn,
    },
    'vi-VN': {
        common: commonVi, ui: uiVi, feedback: feedbackVi,
        public: publicVi,
        workspace: workspaceVi,
        intelligence: intelligenceVi,
        delivery: deliveryVi,
        notifications: notificationsVi,
        actionRequired: actionRequiredVi,
        myWork: myWorkReasonVi,
    },
} as const;

export function resolveInitialLocale(): AppLocale {
    try {
        const stored = window.localStorage.getItem(LOCALE_STORAGE_KEY);
        if (stored === 'vi-VN' || stored === 'en-US') return stored;
    } catch { /* ignore storage errors */ }

    if (typeof navigator !== 'undefined' && navigator.language?.toLowerCase().startsWith('vi')) {
        return 'vi-VN';
    }
    return 'en-US';
}

export const i18n = createI18n({
    legacy: false,
    locale: resolveInitialLocale(),
    fallbackLocale: 'en-US',
    messages,
});

export function applyLocaleDocumentMetadata(locale: AppLocale) {
    if (typeof document !== 'undefined') {
        document.documentElement.lang = locale === 'vi-VN' ? 'vi' : 'en';
        document.title = locale === 'vi-VN'
            ? 'GodForge Studio — Không gian thiết kế kiến trúc số cho Godot'
            : 'GodForge Studio — Digital Blueprint Workspace for Godot';
    }
}

export function setAppLocale(locale: AppLocale) {
    i18n.global.locale.value = locale;
    applyLocaleDocumentMetadata(locale);
    try {
        window.localStorage.setItem(LOCALE_STORAGE_KEY, locale);
    } catch { /* ignore storage restrictions */ }
}

export function getAppLocale(): AppLocale {
    return i18n.global.locale.value as AppLocale;
}

export function formatLocaleDate(input: string | Date, includeTime = false): string {
    const date = input instanceof Date ? input : new Date(input);
    if (Number.isNaN(date.getTime())) return '';
    return new Intl.DateTimeFormat(getAppLocale(), includeTime
        ? { dateStyle: 'medium', timeStyle: 'short' }
        : { dateStyle: 'medium' }).format(date);
}

export function formatLocaleNumber(value: number, maximumFractionDigits = 0): string {
    return new Intl.NumberFormat(getAppLocale(), { maximumFractionDigits }).format(value);
}

export function formatLocaleBytes(bytes: number): string {
    if (bytes < 1024) return `${formatLocaleNumber(bytes)} B`;
    if (bytes < 1024 * 1024) return `${formatLocaleNumber(bytes / 1024, 1)} KiB`;
    return `${formatLocaleNumber(bytes / (1024 * 1024), 2)} MiB`;
}

import { registerErrorLocaleProvider, resolveErrorCode } from './errors';

registerErrorLocaleProvider(() => i18n.global.locale.value as AppLocale);

export function translateBackendError(code?: string | null): string {
    return resolveErrorCode(code, code ? 400 : 500).description;
}

applyLocaleDocumentMetadata(i18n.global.locale.value as AppLocale);
