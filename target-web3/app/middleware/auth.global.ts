import { useAuthStore } from '~/stores/auth';
import { useSsoAuth } from '~/composables/useSsoAuth';
import { evaluateAuthGuard } from '~/utils/authGuard';

export default defineNuxtRouteMiddleware(async (to) => {
    const authStore = useAuthStore();
    const { hasSsoTokenCookie, fetchCurrentUser, buildSsoLoginRedirectUrl } = useSsoAuth();

    const redirectQuery = typeof to.query.redirect === 'string' ? to.query.redirect : undefined;
    const cookieResult = authStore.hasUser
        ? { hasToken: true, tokenValue: null }
        : await hasSsoTokenCookie();

    const decision = await evaluateAuthGuard({
        hasPiniaUser: authStore.hasUser,
        hasSsoTokenCookie: cookieResult.hasToken,
        targetPath: to.path,
        targetFullPath: to.fullPath,
        redirectQuery,
        fetchAndStoreUser: () => fetchCurrentUser(cookieResult.tokenValue),
        clearUser: () => authStore.clearUser(),
        buildLoginUrl: (fullPath) => buildSsoLoginRedirectUrl(fullPath)
    });

    if (decision.action === 'redirect_internal') {
        return navigateTo(decision.path, { replace: true });
    }

    if (decision.action === 'redirect_external') {
        return navigateTo(decision.url, { external: true });
    }
});
