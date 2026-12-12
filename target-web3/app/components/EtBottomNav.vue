<script setup lang="ts">
const route = useRoute();

const navItems = [
    { label: '帳戶總覽', to: '/index', icon: 'nav-home' as const, matchPrefix: '/index' },
    { label: '出入金申請', to: '/transfer', icon: 'nav-transfer' as const, matchPrefix: '/transfer' },
    { label: '帳務查詢', to: '/inquiry', icon: 'nav-inquiry' as const, matchPrefix: '/inquiry' },
    { label: '帳戶約定', to: '/accounts', icon: 'nav-accounts' as const, matchPrefix: '/accounts' }
];

function isActive(prefix: string): boolean {
    return route.path === prefix || route.path.startsWith(`${prefix}/`);
}
</script>

<template>
    <nav
        aria-label="主導覽列"
        class="fixed bottom-3 left-1/2 -translate-x-1/2 z-30 w-[calc(100%-24px)] max-w-[406px]"
    >
        <div class="bg-[#0B0C0E] rounded-full px-2 py-2 shadow-xl flex items-center">
            <template v-for="(item, idx) in navItems" :key="item.to">
                <NuxtLink
                    :to="item.to"
                    class="flex-1 flex flex-col items-center justify-center gap-1 py-0.5 transition-colors"
                    :class="isActive(item.matchPrefix) ? 'text-white font-semibold' : 'text-gray-400 hover:text-gray-200'"
                >
                    <EtIcons :name="item.icon" size-class="w-5 h-5" />
                    <span class="text-[11px] leading-tight">{{ item.label }}</span>
                </NuxtLink>
                <span
                    v-if="idx < navItems.length - 1"
                    class="w-px h-7 bg-white/15 shrink-0"
                />
            </template>
        </div>
    </nav>
</template>
