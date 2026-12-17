<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useWorkspaceInbox } from '@/features/workspace/useWorkspaceInbox';
import { formatLocaleDate } from '@/i18n';
import { formatRoleLabel } from '@/i18n/labels';
const { t } = useI18n();
const { invitations, invitationCount, invitationPage, pageSize, busy, invitationError, accept, changePage, refresh } = useWorkspaceInbox();
defineProps<{ compact?: boolean }>();
</script>
<template>
    <section v-if="invitationCount || invitationError" :class="compact ? 'p-3 border-b border-[var(--gf-border)]' : 'workspace-panel mb-5'" aria-live="polite">
        <div class="mb-2 flex items-center justify-between gap-2"><h2 class="font-semibold text-sm"><i class="bi bi-envelope-paper mr-2 text-[var(--gf-brand)]" aria-hidden="true" />{{ t('common.notifications.invitations') }} ({{ invitationCount }})</h2></div>
        <div v-if="invitationError" role="alert" class="mb-2 text-xs text-[var(--gf-danger)]">{{ invitationError }} <button type="button" class="underline" @click="refresh">{{ t('common.actions.retry') }}</button></div>
        <ul class="space-y-2">
            <li v-for="invite in invitations" :key="invite.id" class="flex flex-wrap items-center justify-between gap-3 rounded-md border border-[var(--gf-border)] p-3">
                <div class="min-w-0"><p class="break-words font-semibold text-sm">{{ invite.organizationName }}</p><p class="text-xs text-[var(--gf-text-secondary)]">{{ formatRoleLabel(invite.role) }} · {{ t('common.notifications.expires', { date: formatLocaleDate(invite.expiresAt) }) }}</p></div>
                <button type="button" class="gf-btn-primary text-xs" :disabled="!!busy" @click="accept(invite)">{{ t('common.notifications.acceptInvite') }}</button>
            </li>
        </ul>
        <div v-if="invitationCount > pageSize" class="mt-2 flex items-center justify-between text-xs"><button class="workspace-button" :disabled="invitationPage <= 1" @click="changePage(invitationPage - 1, true)">{{ t('ui.previous') }}</button><span>{{ invitationPage }} / {{ Math.ceil(invitationCount / pageSize) }}</span><button class="workspace-button" :disabled="invitationPage * pageSize >= invitationCount" @click="changePage(invitationPage + 1, true)">{{ t('ui.next') }}</button></div>
    </section>
</template>
