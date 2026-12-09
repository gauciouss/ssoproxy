<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const store = useEtreasuryStore();
const { showToast } = useToast();

const showAddModal = ref(false);
const addCategory = ref<'deposit' | 'authDebit'>('deposit');
const newBankName = ref('凱基商業銀行');
const newBankCode = ref('809');
const newAccountNo = ref('');

const showDefaultPicker = ref(false);

async function copyVirtualAccount(): Promise<void> {
    const accountNo = store.virtualDepositAccount.accountNumber;
    if (import.meta.client && navigator.clipboard) {
        try {
            await navigator.clipboard.writeText(accountNo);
        }
        catch {
            // 忽略剪貼簿權限失敗
        }
    }
    showToast(`已複製虛擬入金帳號 ${accountNo}`);
}

function openAddAccountModal(category: 'deposit' | 'authDebit'): void {
    addCategory.value = category;
    newAccountNo.value = '';
    showAddModal.value = true;
}

function handleAddAccount(): void {
    const trimmed = newAccountNo.value.trim();
    if (!trimmed) {
        showToast('請輸入銀行帳號');
        return;
    }
    store.addBankAccount(addCategory.value, newBankName.value.trim() || '凱基商業銀行', newBankCode.value.trim() || '809', trimmed);
    showAddModal.value = false;
    showToast('已新增約定帳號');
}

function handleDeleteWithdrawAccount(id: string): void {
    store.deleteWithdrawAccount(id);
    showToast('已刪除該出金帳號');
}

function handleSelectDefaultWithdraw(id: string): void {
    store.setDefaultWithdrawAccount(id);
    showDefaultPicker.value = false;
    showToast('已變更預設出金帳號');
}
</script>

<template>
    <div class="space-y-5 pb-8">
        <h2 class="text-[20px] font-bold text-gray-900 text-center py-2">
            出入金帳號查詢/約定
        </h2>

        <!-- 1. 虛擬入金帳號 -->
        <section class="space-y-2.5">
            <div class="flex items-center gap-2">
                <h3 class="text-[18px] font-bold text-gray-900">虛擬入金帳號</h3>
                <button
                    type="button"
                    aria-label="虛擬入金帳號說明"
                    class="cursor-pointer"
                    @click="showToast('匯款至專屬虛擬帳號即可即時入金至 e財庫')"
                >
                    <EtIcons name="info" />
                </button>
            </div>

            <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs divide-y divide-gray-200">
                <div class="pb-3 flex items-center justify-between gap-3">
                    <span class="text-[15px] text-gray-500">銀行</span>
                    <span class="text-[15px] text-gray-900 text-right">{{ store.virtualDepositAccount.bankShort }}</span>
                </div>

                <div class="py-3 space-y-1.5">
                    <p class="text-[15px] text-gray-500">戶名</p>
                    <p class="text-[15px] text-gray-900 text-right">{{ store.virtualDepositAccount.accountName }}</p>
                </div>

                <div class="pt-3 flex items-center justify-between gap-3">
                    <span class="text-[15px] text-gray-500">帳號</span>
                    <div class="flex items-center gap-2.5">
                        <button
                            type="button"
                            class="inline-flex items-center gap-1.5 text-[#0A66E8] underline underline-offset-4 text-[16px] font-medium cursor-pointer"
                            @click="copyVirtualAccount"
                        >
                            <span>{{ store.virtualDepositAccount.accountNumber }}</span>
                            <EtIcons name="copy" size-class="w-4 h-4" />
                        </button>
                        <button
                            type="button"
                            aria-label="開啟分享帳號 QR Code"
                            class="w-9 h-9 rounded-lg border border-[#0A66E8] text-[#0A66E8] flex items-center justify-center cursor-pointer"
                            @click="store.openShareModal()"
                        >
                            <EtIcons name="qrcode" size-class="w-5 h-5" />
                        </button>
                    </div>
                </div>
            </div>
        </section>

        <!-- 2. 約定銀行入金帳號 -->
        <section class="space-y-2.5">
            <div class="flex items-center justify-between">
                <div class="flex items-center gap-2">
                    <h3 class="text-[18px] font-bold text-gray-900">約定銀行入金帳號</h3>
                    <button
                        type="button"
                        aria-label="約定銀行入金帳號說明"
                        class="cursor-pointer"
                        @click="showToast('僅可使用以下約定銀行帳號匯入虛擬入金帳號')"
                    >
                        <EtIcons name="info" />
                    </button>
                </div>

                <button
                    type="button"
                    aria-label="新增約定銀行入金帳號"
                    class="text-[#0A66E8] text-2xl font-light leading-none px-1 cursor-pointer"
                    @click="openAddAccountModal('deposit')"
                >
                    +
                </button>
            </div>

            <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs divide-y divide-gray-200">
                <div
                    v-for="(account, idx) in store.depositBankAccounts"
                    :key="account.id"
                    :class="idx === 0 ? 'pb-4' : 'pt-4'"
                >
                    <span
                        v-if="account.tag"
                        class="inline-block mb-2 px-3 py-0.5 rounded-full bg-[#2E9E1E] text-white text-xs font-medium"
                    >
                        {{ account.tag }}
                    </span>
                    <p class="text-[16px] text-gray-900">{{ account.bankName }}</p>
                    <p class="mt-0.5 text-[16px] text-gray-800">{{ account.displayText }}</p>
                </div>
            </div>
        </section>

        <!-- 3. 授權扣款帳號 -->
        <section class="space-y-2.5">
            <div class="flex items-center justify-between">
                <div class="flex items-center gap-2">
                    <h3 class="text-[18px] font-bold text-gray-900">授權扣款帳號</h3>
                    <button
                        type="button"
                        aria-label="授權扣款帳號說明"
                        class="cursor-pointer"
                        @click="showToast('已授權扣款之帳號可直接發起入金申請')"
                    >
                        <EtIcons name="info" />
                    </button>
                </div>

                <button
                    type="button"
                    aria-label="新增授權扣款帳號"
                    class="text-[#0A66E8] text-2xl font-light leading-none px-1 cursor-pointer"
                    @click="openAddAccountModal('authDebit')"
                >
                    +
                </button>
            </div>

            <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-4">
                <div class="divide-y divide-gray-200 space-y-3">
                    <div
                        v-for="(account, idx) in store.authDebitAccounts"
                        :key="account.id"
                        :class="idx > 0 ? 'pt-3' : ''"
                    >
                        <p class="text-[16px] text-gray-900">{{ account.bankName }}</p>
                        <p class="mt-0.5 text-[16px] text-gray-800">{{ account.displayText }}</p>
                    </div>
                </div>

                <div class="space-y-2.5 pt-1">
                    <NuxtLink
                        to="/transfer/deposit"
                        class="block w-full py-3 rounded-full bg-[#003B95] hover:bg-[#002F78] text-white text-center text-[15px] font-medium"
                    >
                        授權扣款入金e財庫
                    </NuxtLink>
                    <button
                        type="button"
                        class="w-full py-3 rounded-full border border-[#0A66E8] bg-white text-[#0A66E8] text-[15px] font-medium cursor-pointer"
                        @click="openAddAccountModal('authDebit')"
                    >
                        新增帳號
                    </button>
                </div>
            </div>
        </section>

        <!-- 4. 二次扣款帳號 -->
        <section class="space-y-2.5">
            <div class="flex items-center gap-2">
                <h3 class="text-[18px] font-bold text-gray-900">二次扣款帳號</h3>
                <button
                    type="button"
                    aria-label="二次扣款帳號說明"
                    class="cursor-pointer"
                    @click="showToast('當分戶帳餘額不足交割時將啟動二次扣款')"
                >
                    <EtIcons name="info" />
                </button>
            </div>

            <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-3">
                <div v-for="account in store.secondaryDebitAccounts" :key="account.id">
                    <p class="text-[16px] text-gray-900">{{ account.bankName }}</p>
                    <p class="mt-0.5 text-[16px] text-gray-800">{{ account.displayText }}</p>
                </div>
            </div>
        </section>

        <!-- 5. 出金帳號 -->
        <section class="space-y-2.5">
            <h3 class="text-[18px] font-bold text-gray-900">出金帳號</h3>

            <div class="bg-white rounded-2xl px-5 py-4 shadow-2xs space-y-4">
                <div class="divide-y divide-gray-200">
                    <div
                        v-for="(account, idx) in store.withdrawAccounts"
                        :key="account.id"
                        class="flex items-start justify-between gap-2"
                        :class="idx === 0 ? 'pb-4' : 'pt-4'"
                    >
                        <div>
                            <div class="flex items-center gap-2 mb-2">
                                <span
                                    v-if="account.tag"
                                    class="inline-block px-3 py-0.5 rounded-full bg-[#2E9E1E] text-white text-xs font-medium"
                                >
                                    {{ account.tag }}
                                </span>
                                <span
                                    v-if="account.isDefaultWithdraw"
                                    title="預設出金帳號"
                                    class="inline-flex items-center justify-center w-5 h-5 rounded-full bg-[#0A66E8] text-white text-xs"
                                >
                                    ✓
                                </span>
                            </div>
                            <p class="text-[16px] text-gray-900">{{ account.bankName }}</p>
                            <p class="mt-0.5 text-[16px] text-gray-800">{{ account.displayText }}</p>
                        </div>

                        <button
                            v-if="account.deletable"
                            type="button"
                            aria-label="刪除出金帳號"
                            class="text-gray-500 hover:text-[#F00014] p-1 mt-1 cursor-pointer"
                            @click="handleDeleteWithdrawAccount(account.id)"
                        >
                            <EtIcons name="trash" size-class="w-5 h-5" />
                        </button>
                    </div>
                </div>

                <div class="space-y-2.5 pt-1">
                    <NuxtLink
                        to="/transfer/withdraw"
                        class="block w-full py-3 rounded-full border border-[#0A66E8] bg-white text-[#0A66E8] text-center text-[15px] font-medium"
                    >
                        出金申請
                    </NuxtLink>
                    <button
                        type="button"
                        class="w-full py-3 rounded-full bg-[#ECEEEF] hover:bg-gray-200 text-gray-800 text-[15px] font-medium cursor-pointer"
                        @click="showDefaultPicker = true"
                    >
                        更改預設帳號
                    </button>
                </div>
            </div>
        </section>

        <!-- 新增帳號 Modal -->
        <Teleport to="body">
            <div
                v-if="showAddModal"
                class="fixed inset-0 z-50 bg-black/45 flex items-center justify-center px-6"
                @click.self="showAddModal = false"
            >
                <div class="w-full max-w-[360px] bg-white rounded-2xl p-5 shadow-xl space-y-3.5">
                    <h3 class="text-base font-bold text-gray-900">
                        {{ addCategory === 'deposit' ? '新增約定銀行入金帳號' : '新增授權扣款帳號' }}
                    </h3>
                    <div class="space-y-2.5 text-sm">
                        <div>
                            <label class="block text-gray-600 mb-1">銀行名稱</label>
                            <input
                                v-model="newBankName"
                                type="text"
                                class="w-full rounded-xl border border-gray-300 px-3 py-2"
                            >
                        </div>
                        <div>
                            <label class="block text-gray-600 mb-1">銀行代碼</label>
                            <input
                                v-model="newBankCode"
                                type="text"
                                class="w-full rounded-xl border border-gray-300 px-3 py-2"
                            >
                        </div>
                        <div>
                            <label class="block text-gray-600 mb-1">銀行帳號</label>
                            <input
                                v-model="newAccountNo"
                                type="text"
                                placeholder="請輸入帳號"
                                class="w-full rounded-xl border border-gray-300 px-3 py-2"
                            >
                        </div>
                    </div>
                    <div class="flex gap-2.5 pt-1">
                        <button
                            type="button"
                            class="flex-1 py-2.5 rounded-full bg-gray-100 text-gray-700 text-sm font-medium cursor-pointer"
                            @click="showAddModal = false"
                        >
                            取消
                        </button>
                        <button
                            type="button"
                            class="flex-1 py-2.5 rounded-full bg-[#003B95] text-white text-sm font-medium cursor-pointer"
                            @click="handleAddAccount"
                        >
                            確認新增
                        </button>
                    </div>
                </div>
            </div>
        </Teleport>

        <EtAccountPickerModal
            :open="showDefaultPicker"
            title="變更預設出金帳號"
            :accounts="store.withdrawAccounts"
            :selected-id="store.withdrawAccounts.find((a) => a.isDefaultWithdraw)?.id || store.selectedWithdrawAccountId"
            @close="showDefaultPicker = false"
            @select="handleSelectDefaultWithdraw"
        />
    </div>
</template>
