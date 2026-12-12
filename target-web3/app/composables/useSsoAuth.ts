import { normalizeResponseEntity, type RawResponseEntity } from '~/types/api';
import type { SsoUserInfo } from '~/types/etreasury';
import { normalizeUserPayload, useAuthStore } from '~/stores/auth';

export function useSsoAuth() {
    const authStore = useAuthStore();
    const config = useRuntimeConfig();

    function getCookieTokenValue(): string | null {
        const defaultCookie = useCookie<string | null>('sso_token');
        if (defaultCookie.value && defaultCookie.value.trim().length > 0) {
            return defaultCookie.value.trim();
        }
        const hostPrefixCookie = useCookie<string | null>('__Host-sso_token');
        if (hostPrefixCookie.value && hostPrefixCookie.value.trim().length > 0) {
            return hostPrefixCookie.value.trim();
        }
        return null;
    }

    async function hasSsoTokenCookie(): Promise<{ hasToken: boolean; tokenValue: string | null }> {
        const directToken = getCookieTokenValue();
        if (directToken) {
            return { hasToken: true, tokenValue: directToken };
        }

        if (import.meta.client) {
            try {
                const sessionCheck = await $fetch<{ hasSsoToken: boolean }>('/api/session/check', {
                    credentials: 'include'
                });
                return { hasToken: Boolean(sessionCheck?.hasSsoToken), tokenValue: null };
            }
            catch {
                return { hasToken: false, tokenValue: null };
            }
        }

        return { hasToken: false, tokenValue: null };
    }

    async function fetchCurrentUser(tokenValue?: string | null): Promise<SsoUserInfo | null> {
        authStore.setLoading(true);
        authStore.setError(null);

        try {
            const authMePath = config.public.ssoAuthMePath || '/api/auth/me';
            let rawResponse: RawResponseEntity<unknown>;

            if (import.meta.server) {
                const requestHeaders = useRequestHeaders(['cookie', 'authorization']);
                const baseUrl = config.ssoProxyBaseUrl
                    ? config.ssoProxyBaseUrl.replace(/\/+$/, '')
                    : useRequestURL().origin;

                const headers: Record<string, string> = {};
                if (requestHeaders.cookie) {
                    headers.cookie = requestHeaders.cookie;
                }
                if (requestHeaders.authorization) {
                    headers.authorization = requestHeaders.authorization;
                }
                else if (!requestHeaders.cookie && tokenValue) {
                    headers.authorization = `Bearer ${tokenValue}`;
                }

                rawResponse = await $fetch<RawResponseEntity<unknown>>(`${baseUrl}${authMePath}`, {
                    method: 'GET',
                    headers
                });
            }
            else {
                const headers: Record<string, string> = {};
                if (tokenValue) {
                    headers.authorization = `Bearer ${tokenValue}`;
                }

                rawResponse = await $fetch<RawResponseEntity<unknown>>(authMePath, {
                    baseURL: '/',
                    method: 'GET',
                    credentials: 'include',
                    headers
                });
            }

            const normalizedRes = normalizeResponseEntity<unknown>(rawResponse);
            if (normalizedRes.header.code !== '00-000' || !normalizedRes.body) {
                authStore.clearUser();
                authStore.setError(normalizedRes.header.message || '無法取得使用者資訊');
                return null;
            }

            const userInfo = normalizeUserPayload(normalizedRes.body);
            if (!userInfo) {
                authStore.clearUser();
                authStore.setError('使用者資料格式不正確');
                return null;
            }

            authStore.setUser(userInfo);
            return userInfo;
        }
        catch {
            authStore.clearUser();
            authStore.setError('驗證失敗或連線逾時');
            return null;
        }
        finally {
            authStore.setLoading(false);
        }
    }

    function buildSsoLoginRedirectUrl(fullTargetPath: string): string {
        const baseURL = (config.app.baseURL || '/etreasury').replace(/\/+$/, '');
        const normalizedPath = fullTargetPath === '/' ? '/index' : fullTargetPath;
        const fullReturnUrl = normalizedPath.startsWith(baseURL)
            ? normalizedPath
            : `${baseURL}${normalizedPath.startsWith('/') ? normalizedPath : `/${normalizedPath}`}`;
        const loginPath = config.public.ssoLoginPath || '/Home/SsoLogin';
        return `${loginPath}?returnUrl=${encodeURIComponent(fullReturnUrl)}`;
    }

    async function logout(): Promise<void> {
        try {
            await $fetch('/api/Auth/logout', {
                baseURL: '/',
                method: 'POST',
                credentials: 'include'
            });
        }
        catch {
            // 忽略登出 API 錯誤並強制導回登入頁
        }
        finally {
            authStore.clearUser();
            const loginUrl = buildSsoLoginRedirectUrl('/index');
            await navigateTo(loginUrl, { external: true });
        }
    }

    return {
        hasSsoTokenCookie,
        fetchCurrentUser,
        buildSsoLoginRedirectUrl,
        logout
    };
}
