<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const route = useRoute();
const store = useEtreasuryStore();

const activeTab = ref<'all' | 'frozen'>(route.query.tab === 'frozen' ? 'frozen' : 'all');

const displayedEntries = computed(() => {
    if (activeTab.value === 'frozen') {
        return store.ledgerEntries.filter((entry) => entry.type === 'frozen');
    }
    return store.ledgerEntries;
});
</script>

<template>
    <div class="space-y-4 pb-6">
        <h2 class="text-[20px] font-bold text-gray-900 text-center py-2">
            帳務明細
        </h2>

        <div class="bg-white rounded-full p-1 flex border border-gray-200">
            <button
                type="button"
                class="flex-1 py-2 rounded-full text-sm font-medium transition-colors cursor-pointer"
                :class="activeTab === 'all' ? 'bg-[#003B95] text-white' : 'text-gray-600'"
                @click="activeTab = 'all'"
            >
                帳務明細
            </button>
            <button
                type="button"
                class="flex-1 py-2 rounded-full text-sm font-medium transition-colors cursor-pointer"
                :class="activeTab === 'frozen' ? 'bg-[#003B95] text-white' : 'text-gray-600'"
                @click="activeTab = 'frozen'"
            >
                已圈存明細 (${{ store.frozenAmount.toLocaleString('en-US') }})
            </button>
        </div>

        <div class="space-y-3">
            <div
                v-for="item in displayedEntries"
                :key="item.id"
                class="bg-white rounded-2xl px-5 py-4 shadow-2xs flex items-center justify-between"
            >
                <div>
                    <p class="text-[15px] font-medium text-gray-900">{{ item.title }}</p>
                    <p class="mt-0.5 text-xs text-gray-500">{{ item.date }} · {{ item.referenceNo }}</p>
                </div>
                <div class="text-right">
                    <p
                        class="text-[16px] font-bold tabular-nums"
                        :class="item.type === 'credit' ? 'text-[#2E9E1E]' : 'text-gray-900'"
                    >
                        {{ item.type === 'credit' ? '+' : '-' }}${{ item.amount.toLocaleString('en-US') }}
                    </p>
                    <p class="mt-0.5 text-xs text-gray-500">
                        餘額 ${{ item.balanceAfter.toLocaleString('en-US') }}
                    </p>
                </div>
            </div>

            <div
                v-if="displayedEntries.length === 0"
                class="bg-white rounded-2xl px-5 py-10 text-center text-sm text-gray-500"
            >
                目前尚無已圈存金額明細
            </div>
        </div>
    </div>
</template>
