<script setup lang="ts">
const router = useRouter();
const route = useRoute();
const { logout } = useSsoAuth();
const showCloseMenu = ref(false);

function handleBack(): void {
    if (route.path === '/index') {
        return;
    }
    if (import.meta.client && window.history.length > 1) {
        router.back();
        return;
    }
    router.push('/index');
}

function handleClose(): void {
    if (route.path === '/index') {
        showCloseMenu.value = true;
        return;
    }
    router.push('/index');
}

async function handleLogout(): Promise<void> {
    showCloseMenu.value = false;
    await logout();
}
</script>

<template>
    <header class="sticky top-0 z-30 bg-white border-b border-gray-100">
        <div class="h-12 px-4 flex items-center justify-between">
            <button
                type="button"
                aria-label="返回上一頁"
                class="w-9 h-9 flex items-center justify-start text-gray-700 hover:text-gray-900 cursor-pointer"
                @click="handleBack"
            >
                <svg class="w-5 h-5" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2">
                    <path d="M15 18l-6-6 6-6" stroke-linecap="round" stroke-linejoin="round" />
                </svg>
            </button>

            <h1 class="text-[17px] font-bold text-gray-900 tracking-wide">
                e財庫
            </h1>

            <button
                type="button"
                aria-label="關閉或登出"
                class="w-9 h-9 flex items-center justify-end text-gray-700 hover:text-gray-900 cursor-pointer"
                @click="handleClose"
            >
                <svg class="w-5 h-5" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
                    <path d="M18 6L6 18M6 6l12 12" stroke-linecap="round" stroke-linejoin="round" />
                </svg>
            </button>
        </div>

        <div
            v-if="showCloseMenu"
            class="fixed inset-0 z-50 bg-black/45 flex items-center justify-center px-6"
            @click.self="showCloseMenu = false"
        >
            <div class="w-full max-w-[340px] bg-white rounded-2xl p-5 shadow-xl">
                <h2 class="text-base font-bold text-gray-900 mb-2">離開 e財庫</h2>
                <p class="text-sm text-gray-600 mb-5">
                    您目前位於 e財庫首頁，是否要登出 SSO Proxy 工作階段？
                </p>
                <div class="flex flex-col gap-2.5">
                    <button
                        type="button"
                        class="w-full py-2.5 rounded-full bg-[#003B95] text-white text-sm font-medium cursor-pointer"
                        @click="handleLogout"
                    >
                        登出並返回登入頁
                    </button>
                    <button
                        type="button"
                        class="w-full py-2.5 rounded-full bg-gray-100 text-gray-700 text-sm font-medium cursor-pointer"
                        @click="showCloseMenu = false"
                    >
                        取消
                    </button>
                </div>
            </div>
        </div>
    </header>
</template>
