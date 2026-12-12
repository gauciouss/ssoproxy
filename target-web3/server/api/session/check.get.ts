export default defineEventHandler((event) => {
    const token = getCookie(event, 'sso_token') || getCookie(event, '__Host-sso_token');

    return {
        hasSsoToken: Boolean(token && token.trim().length > 0)
    };
});
