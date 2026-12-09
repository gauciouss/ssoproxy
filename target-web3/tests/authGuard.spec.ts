import { describe, expect, it, vi } from 'vitest';
import { evaluateAuthGuard } from '~/utils/authGuard';
import type { SsoUserInfo } from '~/types/etreasury';

const MOCK_USER: SsoUserInfo = {
    id: 'Y789000130',
    name: '何立偉',
    maskedId: 'Y78900****',
    accounts: {
        stk: [{ acno: '7000307', bhno: '9228', name: 'STK帳號' }],
        osb: [{ acno: '20009103003', bhno: '9228', name: 'OSB帳號' }]
    },
    raw: []
};

describe('evaluateAuthGuard', () => {
    it('evaluateAuthGuard_WhenPiniaContainsUserInfo_AllowsTargetPathWithoutCallingApi', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>();
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: true,
            hasSsoTokenCookie: false,
            targetPath: '/transfer/withdraw',
            targetFullPath: '/transfer/withdraw',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(decision).toEqual({ action: 'allow' });
        expect(fetchAndStoreUser).not.toHaveBeenCalled();
        expect(clearUser).not.toHaveBeenCalled();
    });

    it('evaluateAuthGuard_WhenPiniaContainsUserInfoAndPathIsRoot_RedirectsToIndex', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>();
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: true,
            hasSsoTokenCookie: true,
            targetPath: '/',
            targetFullPath: '/',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(decision).toEqual({ action: 'redirect_internal', path: '/index' });
        expect(fetchAndStoreUser).not.toHaveBeenCalled();
    });

    it('evaluateAuthGuard_WhenPiniaContainsUserInfoAndHasRedirectQuery_RedirectsToTargetPath', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>();
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: true,
            hasSsoTokenCookie: true,
            targetPath: '/index',
            targetFullPath: '/index?redirect=%2Faccounts',
            redirectQuery: '/accounts',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(decision).toEqual({ action: 'redirect_internal', path: '/accounts' });
    });

    it('evaluateAuthGuard_WhenPiniaEmptyAndCookieHasSsoToken_CallsAuthMeAndUpdatesPinia', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>().mockResolvedValue(MOCK_USER);
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: false,
            hasSsoTokenCookie: true,
            targetPath: '/index',
            targetFullPath: '/index',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(fetchAndStoreUser).toHaveBeenCalledTimes(1);
        expect(decision).toEqual({ action: 'allow' });
        expect(clearUser).not.toHaveBeenCalled();
    });

    it('evaluateAuthGuard_WhenPiniaEmptyAndCookieHasSsoTokenButApiFails_RedirectsToSsoLogin', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>().mockResolvedValue(null);
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: false,
            hasSsoTokenCookie: true,
            targetPath: '/inquiry/status',
            targetFullPath: '/inquiry/status',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(fetchAndStoreUser).toHaveBeenCalledTimes(1);
        expect(clearUser).toHaveBeenCalledTimes(1);
        expect(decision).toEqual({
            action: 'redirect_external',
            url: '/Home/SsoLogin?returnUrl=%2Fetreasury%2Finquiry%2Fstatus'
        });
    });

    it('evaluateAuthGuard_WhenPiniaEmptyAndCookieMissingSsoToken_RedirectsToSsoLogin', async () => {
        // Arrange
        const fetchAndStoreUser = vi.fn<() => Promise<SsoUserInfo | null>>();
        const clearUser = vi.fn();

        // Act
        const decision = await evaluateAuthGuard({
            hasPiniaUser: false,
            hasSsoTokenCookie: false,
            targetPath: '/index',
            targetFullPath: '/index',
            fetchAndStoreUser,
            clearUser,
            buildLoginUrl: (p) => `/Home/SsoLogin?returnUrl=${encodeURIComponent(`/etreasury${p}`)}`
        });

        // Assert
        expect(fetchAndStoreUser).not.toHaveBeenCalled();
        expect(decision).toEqual({
            action: 'redirect_external',
            url: '/Home/SsoLogin?returnUrl=%2Fetreasury%2Findex'
        });
    });
});
