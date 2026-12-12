import tailwindcss from '@tailwindcss/vite';

export default defineNuxtConfig({
    compatibilityDate: '2025-07-15',
    devtools: { enabled: false },
    modules: ['@pinia/nuxt'],
    css: ['~/assets/css/main.css'],
    vite: {
        plugins: [tailwindcss()]
    },
    typescript: {
        strict: true,
        typeCheck: false
    },
    app: {
        baseURL: '/etreasury',
        head: {
            htmlAttrs: {
                lang: 'zh-Hant'
            },
            title: 'e財庫',
            meta: [
                { charset: 'utf-8' },
                { name: 'viewport', content: 'width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no' },
                { name: 'theme-color', content: '#003B95' }
            ]
        }
    },
    runtimeConfig: {
        ssoProxyBaseUrl: '',
        public: {
            ssoAuthMePath: '/api/auth/me',
            ssoLoginPath: '/Home/SsoLogin'
        }
    }
});
