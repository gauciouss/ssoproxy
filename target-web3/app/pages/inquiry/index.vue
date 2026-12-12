<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const store = useEtreasuryStore();
</script>

<template>
    <div class="space-y-4 pb-4">
        <h2 class="text-[20px] font-bold text-gray-900 text-center py-2">
            帳務查詢
        </h2>

        <div class="space-y-3">
            <NuxtLink
                to="/inquiry/details"
                class="flex items-center justify-between bg-white rounded-2xl px-5 py-4.5 shadow-2xs hover:bg-gray-50/70 transition-colors"
            >
                <span class="text-[17px] text-gray-800">帳務明細</span>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </NuxtLink>

            <NuxtLink
                to="/inquiry/status"
                class="flex items-center justify-between bg-white rounded-2xl px-5 py-4.5 shadow-2xs hover:bg-gray-50/70 transition-colors"
            >
                <span class="text-[17px] text-gray-800">出入金申請狀態查詢</span>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </NuxtLink>

            <NuxtLink
                to="/inquiry/details?tab=frozen"
                class="flex items-center justify-between bg-white rounded-2xl px-5 py-4 shadow-2xs hover:bg-gray-50/70 transition-colors"
            >
                <div>
                    <p class="text-[15px] text-gray-600">已圈存金額</p>
                    <p class="mt-1 text-[28px] font-bold text-gray-900 leading-tight">
                        ${{ store.frozenAmount.toLocaleString('en-US') }}
                    </p>
                </div>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </NuxtLink>
        </div>
    </div>
</template>
