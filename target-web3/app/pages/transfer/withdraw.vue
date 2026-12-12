<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const router = useRouter();
const store = useEtreasuryStore();
const { showToast } = useToast();

const amount = ref(1000);
const setAsDefault = ref(true);
const showAccountPicker = ref(false);
const showInstructions = ref(true);
const errorText = ref<string | null>(null);

const sliderMax = computed(() => Math.max(1000, store.availableBalance));

function handleSelectAccount(accountId: string): void {
    store.selectedWithdrawAccountId = accountId;
    showAccountPicker.value = false;
}

function handleSubmit(): void {
    errorText.value = null;
    if (!Number.isFinite(amount.value) || amount.value < 1000) {
        errorText.value = '每筆出金金額最低台幣 1,000 元';
        return;
    }
    if (amount.value > store.availableBalance) {
        errorText.value = '出金金額不可大於可用餘額';
        return;
    }

    const ok = store.submitWithdraw(amount.value, setAsDefault.value);
    if (ok) {
        showToast(`已成功申請出金 $${amount.value.toLocaleString('en-US')}`);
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
            <EtIcons name="withdraw" size-class="w-20 h-20" />
            <h2 class="mt-2 text-[20px] font-bold text-gray-900">出金申請</h2>
        </div>

        <!-- 可用餘額卡片 -->
        <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs">
            <p class="text-[15px] text-gray-500">可用餘額(不含已圈存金額)</p>
            <p class="mt-1.5 text-[28px] font-bold text-gray-900 leading-tight">
                ${{ store.availableBalance.toLocaleString('en-US') }}
            </p>
        </div>

        <!-- 出金帳號卡片 -->
        <div class="bg-white rounded-2xl overflow-hidden shadow-2xs">
            <div class="px-5 pt-4 pb-4 space-y-3">
                <p class="text-[15px] text-gray-500">出金帳號</p>

                <div class="flex items-start gap-3">
                    <span
                        v-if="store.selectedWithdrawAccount?.tag"
                        class="shrink-0 mt-0.5 px-3 py-1 rounded-full bg-[#7A7A7A] text-white text-xs font-medium"
                    >
                        {{ store.selectedWithdrawAccount.tag }}
                    </span>
                    <div class="text-[16px] text-gray-900 leading-snug">
                        <p>{{ store.selectedWithdrawAccount?.bankName }}</p>
                        <p>{{ store.selectedWithdrawAccount?.displayText }}</p>
                    </div>
                </div>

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
            </div>

            <label class="flex items-center gap-2.5 bg-[#EAECEF] px-5 py-3 text-[15px] text-gray-800 cursor-pointer">
                <input
                    v-model="setAsDefault"
                    type="checkbox"
                    class="w-4 h-4 rounded accent-[#0A66E8]"
                >
                <span>將所選帳號變更為預設帳號</span>
            </label>
        </div>

        <!-- 出金金額卡片 -->
        <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-3">
            <p class="text-[15px] text-gray-500">出金金額</p>

            <input
                v-model.number="amount"
                type="number"
                min="1000"
                :max="sliderMax"
                step="100"
                class="w-full rounded-xl border border-gray-300 px-4 py-3 text-[18px] text-gray-900 focus:border-[#0A66E8] focus:outline-none"
            >

            <input
                v-model.number="amount"
                type="range"
                min="1000"
                :max="sliderMax"
                step="100"
                class="et-slider"
            >

            <p class="text-[14px] text-gray-600">每筆最低台幣1,000元</p>
            <p v-if="errorText" class="text-sm text-[#F00014] font-medium">{{ errorText }}</p>
        </div>

        <!-- 操作按鈕 -->
        <div class="space-y-3 pt-1">
            <button
                type="button"
                class="w-full py-3.5 rounded-full bg-[#003B95] hover:bg-[#002F78] text-white text-[16px] font-medium shadow-xs cursor-pointer"
                @click="handleSubmit"
            >
                申請出金
            </button>
            <button
                type="button"
                class="w-full py-3.5 rounded-full bg-[#ECEEEF] hover:bg-gray-200 text-gray-800 text-[16px] font-medium cursor-pointer"
                @click="handleCancel"
            >
                取消
            </button>
        </div>

        <!-- 說明區塊 -->
        <div class="bg-white rounded-2xl p-4 shadow-2xs">
            <button
                type="button"
                class="w-full py-2.5 rounded-xl border border-gray-300 text-[15px] font-medium text-gray-800 flex items-center justify-center gap-1.5 cursor-pointer"
                @click="showInstructions = !showInstructions"
            >
                <span>說明</span>
                <span class="text-xs">{{ showInstructions ? '▲' : '▼' }}</span>
            </button>

            <ol v-if="showInstructions" class="mt-4 space-y-2.5 text-[14px] text-gray-700 leading-relaxed pl-5 list-decimal">
                <li>
                    本功能提供您查詢凱基交割戶(e財庫)餘額及申請出入金。須使用電子憑證，請先備妥並確認您的電子憑證仍在有效期限內。
                </li>
                <li>
                    出金金額限制：單筆出金金額最低台幣1,000元。
                </li>
                <li>
                    出金方式：若約定出金銀行帳號為eACH參加銀行，採24H即時出金方式；出金銀行帳號非eACH參加銀行，將依一般匯款作業時間處理。
                </li>
            </ol>
        </div>

        <EtAccountPickerModal
            :open="showAccountPicker"
            title="選擇出金帳號"
            :accounts="store.withdrawAccounts"
            :selected-id="store.selectedWithdrawAccountId"
            @close="showAccountPicker = false"
            @select="handleSelectAccount"
        />
    </div>
</template>
