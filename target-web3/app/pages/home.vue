<script setup lang="ts">
import { useAuthStore } from '~/stores/auth';
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    path: '/index',
    cardVariant: 'expanded'
});

const authStore = useAuthStore();
const store = useEtreasuryStore();
const { showToast } = useToast();

const showPrepaymentModal = ref(false);
const primaryStkAccount = computed(() => authStore.user?.accounts.stk[0] ?? null);

const quickActions = [
    { label: '出金申請', icon: 'withdraw' as const, to: '/transfer/withdraw' },
    { label: '入金申請', icon: 'deposit' as const, to: '/transfer/deposit' },
    { label: '帳務明細', icon: 'ledger' as const, to: '/inquiry/details' }
];

function handlePrepaymentClick(): void {
    showPrepaymentModal.value = true;
}

function submitPrepayment(): void {
    showPrepaymentModal.value = false;
    showToast('已送出證券預收款查詢申請');
}
</script>

<template>
    <div class="space-y-4 pb-4">
        <!-- 三格快捷功能按鈕 -->
        <div class="grid grid-cols-3 gap-2.5">
            <NuxtLink
                v-for="action in quickActions"
                :key="action.to"
                :to="action.to"
                class="bg-white rounded-xl border border-gray-300/90 py-3.5 px-2 flex flex-col items-center justify-center gap-2 shadow-2xs hover:border-[#0A66E8] transition-colors"
            >
                <EtIcons :name="action.icon" size-class="w-12 h-12" />
                <span class="text-[15px] font-medium text-gray-800">{{ action.label }}</span>
            </NuxtLink>
        </div>

        <!-- 已圈存金額卡片 -->
        <NuxtLink
            to="/inquiry/details?tab=frozen"
            class="block bg-white rounded-2xl px-5 py-4 shadow-2xs hover:bg-gray-50/60 transition-colors"
        >
            <div class="flex items-center justify-between">
                <div>
                    <p class="text-[15px] text-gray-600">已圈存金額</p>
                    <p class="mt-1 text-[28px] font-bold text-gray-900 leading-tight">
                        ${{ store.frozenAmount.toLocaleString('en-US') }}
                    </p>
                </div>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </div>
        </NuxtLink>

        <!-- 證券預收款申請 -->
        <button
            type="button"
            class="w-full text-left bg-white rounded-2xl px-5 py-4 shadow-2xs hover:bg-gray-50/60 transition-colors cursor-pointer"
            @click="handlePrepaymentClick"
        >
            <div class="flex items-center justify-between">
                <span class="text-[17px] text-gray-800">證券預收款申請</span>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </div>
        </button>

        <!-- 出入金帳號查詢/約定 -->
        <NuxtLink
            to="/accounts"
            class="block bg-white rounded-2xl px-5 py-4 shadow-2xs hover:bg-gray-50/60 transition-colors"
        >
            <div class="flex items-center justify-between">
                <span class="text-[17px] text-gray-800">出入金帳號查詢/約定</span>
                <span class="text-gray-700 text-xl font-medium">→</span>
            </div>
        </NuxtLink>

        <!-- 底部專戶與契約資訊 -->
        <div class="pt-1 px-1 space-y-1 text-[14px] text-gray-500">
            <p>交割專戶(e財庫帳號)：{{ store.settlementAccountNo }}</p>
            <p>契約狀態：{{ store.contractStatus }}</p>
            <p v-if="primaryStkAccount" class="text-xs text-gray-400">
                已綁定證券帳號：{{ primaryStkAccount.bhno }}-{{ primaryStkAccount.acno }}
            </p>
        </div>

        <!-- 證券預收款申請彈窗 -->
        <Teleport to="body">
            <div
                v-if="showPrepaymentModal"
                class="fixed inset-0 z-50 bg-black/45 flex items-center justify-center px-6"
                @click.self="showPrepaymentModal = false"
            >
                <div class="w-full max-w-[360px] bg-white rounded-2xl p-5 shadow-xl">
                    <h3 class="text-base font-bold text-gray-900">證券預收款申請</h3>
                    <p class="mt-2 text-sm text-gray-600 leading-relaxed">
                        您目前 e財庫可用餘額為 ${{ store.availableBalance.toLocaleString('en-US') }}，可依交易需求進行圈存預收款作業。
                    </p>
                    <div class="mt-5 flex gap-2.5">
                        <button
                            type="button"
                            class="flex-1 py-2.5 rounded-full bg-gray-100 text-gray-700 text-sm font-medium cursor-pointer"
                            @click="showPrepaymentModal = false"
                        >
                            關閉
                        </button>
                        <button
                            type="button"
                            class="flex-1 py-2.5 rounded-full bg-[#003B95] text-white text-sm font-medium cursor-pointer"
                            @click="submitPrepayment"
                        >
                            確認申請
                        </button>
                    </div>
                </div>
            </div>
        </Teleport>
    </div>
</template>
