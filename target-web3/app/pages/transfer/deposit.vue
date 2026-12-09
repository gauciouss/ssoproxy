<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const router = useRouter();
const store = useEtreasuryStore();
const { showToast } = useToast();

const amount = ref(1000);
const showAccountPicker = ref(false);
const errorText = ref<string | null>(null);

function handleSelectAccount(accountId: string): void {
    store.selectedAuthDebitAccountId = accountId;
    showAccountPicker.value = false;
}

function handleSubmit(): void {
    errorText.value = null;
    if (!Number.isFinite(amount.value) || amount.value < 1000 || amount.value > 50000000) {
        errorText.value = '每筆入金金額須介於台幣 1,000 元至 5,000 萬元之間';
        return;
    }

    const ok = store.submitDeposit(amount.value);
    if (ok) {
        showToast(`已成功申請入金 $${amount.value.toLocaleString('en-US')}`);
        router.push('/inquiry/status');
    }
}

function handleCancel(): void {
    router.back();
}
</script>

<template>
    <div class="space-y-4 pb-6">
        <!-- 頂部圖示與標題 -->
        <div class="flex flex-col items-center pt-1 pb-1">
            <EtIcons name="deposit" size-class="w-20 h-20" />
            <h2 class="mt-2 text-[20px] font-bold text-gray-900">授權扣款入金e財庫</h2>
        </div>

        <!-- 可用餘額卡片 -->
        <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs">
            <p class="text-[15px] text-gray-500">可用餘額(不含已圈存金額)</p>
            <p class="mt-1.5 text-[28px] font-bold text-gray-900 leading-tight">
                ${{ store.availableBalance.toLocaleString('en-US') }}
            </p>
        </div>

        <!-- 授權扣款帳號卡片 -->
        <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-3">
            <p class="text-[15px] text-gray-500">授權扣款帳號</p>

            <p class="text-[17px] text-gray-900">
                {{ store.selectedAuthDebitAccount?.bankName }}{{ store.selectedAuthDebitAccount?.displayText }}
            </p>

            <div>
                <button
                    type="button"
                    class="inline-flex items-center gap-1.5 px-4 py-1.5 rounded-full border border-[#0A66E8] text-[#0A66E8] text-[15px] font-medium hover:bg-blue-50 cursor-pointer"
                    @click="showAccountPicker = true"
                >
                    <span>變更帳號</span>
                    <EtIcons name="refresh" size-class="w-4 h-4" />
                </button>
            </div>

            <p class="text-[14px] text-[#F00014]">限已約定e財庫之授權扣款帳號</p>
        </div>

        <!-- 入金金額卡片 -->
        <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-3">
            <p class="text-[15px] text-gray-500">入金金額</p>

            <input
                v-model.number="amount"
                type="number"
                min="1000"
                max="50000000"
                step="100"
                class="w-full rounded-xl border border-gray-300 px-4 py-3 text-[18px] text-gray-900 focus:border-[#0A66E8] focus:outline-none"
            >

            <p class="text-[14px] text-gray-600">每筆最低台幣1,000元，最高5,000萬</p>
            <p v-if="errorText" class="text-sm text-[#F00014] font-medium">{{ errorText }}</p>
        </div>

        <!-- 操作按鈕 -->
        <div class="space-y-3 pt-1">
            <button
                type="button"
                class="w-full py-3.5 rounded-full bg-[#003B95] hover:bg-[#002F78] text-white text-[16px] font-medium shadow-xs cursor-pointer"
                @click="handleSubmit"
            >
                申請入金
            </button>
            <button
                type="button"
                class="w-full py-3.5 rounded-full bg-[#ECEEEF] hover:bg-gray-200 text-gray-800 text-[16px] font-medium cursor-pointer"
                @click="handleCancel"
            >
                取消
            </button>
        </div>

        <EtAccountPickerModal
            :open="showAccountPicker"
            title="選擇授權扣款帳號"
            :accounts="store.authDebitAccounts"
            :selected-id="store.selectedAuthDebitAccountId"
            @close="showAccountPicker = false"
            @select="handleSelectAccount"
        />
    </div>
</template>
