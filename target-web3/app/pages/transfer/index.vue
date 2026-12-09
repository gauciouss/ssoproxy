<script setup lang="ts">
definePageMeta({
    cardVariant: 'compact'
});

const menuItems = [
    { label: '出金申請', to: '/transfer/withdraw' },
    { label: '授權扣款入金e財庫', to: '/transfer/deposit' },
    { label: '出入金帳號查詢/約定', to: '/accounts' },
    { label: '出入金申請狀態查詢', to: '/inquiry/status' }
];
</script>

<template>
    <div class="space-y-4 pb-4">
        <h2 class="text-[20px] font-bold text-gray-900 text-center py-2">
            出入金申請
        </h2>

        <div class="space-y-3">
            <NuxtLink
                v-for="item in menuItems"
                :key="item.to"
                :to="item.to"
                class="flex items-center justify-between bg-white rounded-2xl px-5 py-4.5 shadow-2xs hover:bg-gray-50/70 transition-colors"
            >
                <span class="text-[17px] text-gray-800">{{ item.label }}</span>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </NuxtLink>
        </div>
    </div>
</template>
