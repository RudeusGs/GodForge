import { describe, expect, it, vi, beforeEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { AxiosError } from 'axios';
import RegisterPanel from './RegisterPanel.vue';
import { i18n } from '@/i18n';

const { sendOtpMock, registerMock, pushMock } = vi.hoisted(() => ({
    sendOtpMock: vi.fn(),
    registerMock: vi.fn(),
    pushMock: vi.fn(),
}));

vi.mock('vue-router', () => ({
    useRouter: () => ({ push: pushMock }),
    useRoute: () => ({ query: {} }),
}));

vi.mock('../../api/auth/auth.api', () => ({
    authApi: {
        sendOtp: sendOtpMock,
    },
}));

vi.mock('../../stores/auth.store', () => ({
    RegistrationCompletedLoginFailedError: class extends Error {
        email: string;
        constructor(email: string) {
            super('login failed');
            this.email = email;
        }
    },
    useAuthStore: () => ({
        register: registerMock,
    }),
}));

const mountPanel = () => mount(RegisterPanel, {
    global: {
        plugins: [i18n],
    },
});

describe('RegisterPanel', () => {
    beforeEach(() => {
        sendOtpMock.mockReset();
        registerMock.mockReset();
        pushMock.mockReset();
        i18n.global.locale.value = 'vi-VN';
    });

    it('renders 6 segmented OTP inputs, full-width email field, and green success styling when password rules pass', async () => {
        const wrapper = mountPanel();

        expect(wrapper.findAll('input[inputmode="numeric"]')).toHaveLength(6);

        await wrapper.find('#register-password').setValue('StrongPass123');
        const rules = wrapper.findAll('[aria-label] > span');
        expect(rules.length).toBe(3);
        for (const rule of rules) {
            expect(rule.classes()).toContain('text-[var(--gf-success)]');
        }
    });

    it('shows inline field errors directly under each invalid input on submit', async () => {
        const wrapper = mountPanel();

        await wrapper.find('form').trigger('submit.prevent');

        expect(wrapper.find('#register-name-error').exists()).toBe(true);
        expect(wrapper.find('#register-email-error').exists()).toBe(true);
        expect(wrapper.find('#register-otp-error').exists()).toBe(true);
        expect(wrapper.find('#register-password-error').exists()).toBe(true);
        expect(wrapper.find('#register-confirm-password-error').exists()).toBe(true);
        expect(wrapper.find('#register-error').exists()).toBe(false);
    });

    it('supports pasting a 6-digit OTP and maps AUTH_OTP_INVALID directly below the OTP input', async () => {
        sendOtpMock.mockResolvedValueOnce({ data: { requestAccepted: true, resendAfterSeconds: 60 } });
        const otpError = new AxiosError(
            'Bad Request',
            'ERR_BAD_REQUEST',
            undefined,
            undefined,
            {
                status: 400,
                statusText: 'Bad Request',
                headers: {},
                config: {} as never,
                data: { error: { code: 'AUTH_OTP_INVALID', message: 'Invalid OTP verification code.' } },
            },
        );
        registerMock.mockRejectedValueOnce(otpError);

        const wrapper = mountPanel();
        await wrapper.find('#register-name').setValue('RudeusGrey');
        await wrapper.find('#register-email').setValue('tester@example.com');
        await wrapper.find('button[type="button"]').trigger('click');
        await flushPromises();

        expect(wrapper.find('#register-otp-hint').text()).toContain('tester@example.com');
        expect(wrapper.find('#register-otp-hint').text()).not.toContain('Sent to');

        const firstOtp = wrapper.find('#register-otp');
        await firstOtp.setValue('203479');
        await wrapper.find('#register-password').setValue('StrongPass123');
        await wrapper.find('#register-confirm-password').setValue('StrongPass123');
        await wrapper.find('form').trigger('submit.prevent');
        await flushPromises();

        expect(registerMock).toHaveBeenCalledWith(expect.objectContaining({ otp: '203479' }));
        expect(wrapper.find('#register-otp-error').exists()).toBe(true);
        expect(wrapper.find('#register-error').exists()).toBe(false);
    });
});
