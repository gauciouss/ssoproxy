import type { SsoUserInfo } from '~/types/etreasury';

export interface AuthGuardContext {
    hasPiniaUser: boolean;
    hasSsoTokenCookie: boolean;
    targetPath: string;
    targetFullPath: string;
    redirectQuery?: string;
    fetchAndStoreUser: () => Promise<SsoUserInfo | null>;
    clearUser: () => void;
    buildLoginUrl: (fullTargetPath: string) => string;
}

export type AuthGuardDecision =
    | { action: 'allow' }
    | { action: 'redirect_internal'; path: string }
    | { action: 'redirect_external'; url: string };

export function normalizeInternalTarget(rawTarget: string | undefined): string | null {
    if (!rawTarget || typeof rawTarget !== 'string') {
        return null;
    }
    const candidate = rawTarget.trim();
    if (!candidate.startsWith('/') || candidate.startsWith('//')) {
        return null;
    }
    return candidate === '/' ? '/index' : candidate;
}

export async function evaluateAuthGuard(context: AuthGuardContext): Promise<AuthGuardDecision> {
    if (context.hasPiniaUser) {
        const redirectTarget = normalizeInternalTarget(context.redirectQuery);
        if (redirectTarget && redirectTarget !== context.targetFullPath) {
            return { action: 'redirect_internal', path: redirectTarget };
        }
        if (context.targetPath === '/') {
            return { action: 'redirect_internal', path: '/index' };
        }
        return { action: 'allow' };
    }

    if (context.hasSsoTokenCookie) {
        const userInfo = await context.fetchAndStoreUser();
        if (userInfo) {
            const redirectTarget = normalizeInternalTarget(context.redirectQuery);
            if (redirectTarget && redirectTarget !== context.targetFullPath) {
                return { action: 'redirect_internal', path: redirectTarget };
            }
            if (context.targetPath === '/') {
                return { action: 'redirect_internal', path: '/index' };
            }
            return { action: 'allow' };
        }

        context.clearUser();
        return {
            action: 'redirect_external',
            url: context.buildLoginUrl(context.targetFullPath)
        };
    }

    return {
        action: 'redirect_external',
        url: context.buildLoginUrl(context.targetFullPath)
    };
}
