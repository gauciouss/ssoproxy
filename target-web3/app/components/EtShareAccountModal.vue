<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';

const store = useEtreasuryStore();
const { showToast } = useToast();

async function copyAccountNumber(): Promise<void> {
    const accountNo = store.virtualDepositAccount.accountNumber;
    if (import.meta.client && navigator.clipboard) {
        try {
            await navigator.clipboard.writeText(accountNo);
        }
        catch {
            // 忽略剪貼簿權限失敗
        }
    }
    showToast(`已複製帳號 ${accountNo}`);
}

async function handleShare(): Promise<void> {
    const info = store.virtualDepositAccount;
    const text = `銀行：${info.bank}\n戶名：${info.accountName}\n帳號：${info.accountNumber}`;
    if (import.meta.client && navigator.share) {
        try {
            await navigator.share({ title: 'e財庫虛擬入金帳號', text });
            return;
        }
        catch {
            // 使用者取消或系統不支援時改用複製
        }
    }
    await copyAccountNumber();
}

function handleDownloadQr(): void {
    showToast('請長按上方 QR Code 圖片即可儲存下載');
}
</script>

<template>
    <Teleport to="body">
        <div
            v-if="store.shareModalOpen"
            class="fixed inset-0 z-50 bg-black/45 flex items-end justify-center"
            @click.self="store.closeShareModal()"
        >
            <div class="relative w-full max-w-[430px] bg-white rounded-t-3xl px-5 pt-6 pb-7 shadow-2xl">
                <!-- 上方置中白色凸耳關閉按鈕 -->
                <button
                    type="button"
                    aria-label="關閉分享帳號視窗"
                    class="absolute -top-9 left-1/2 -translate-x-1/2 w-28 h-10 bg-white rounded-t-2xl flex items-center justify-center text-gray-800 shadow-sm cursor-pointer"
                    @click="store.closeShareModal()"
                >
                    <svg class="w-4 h-4" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2">
                        <path d="M18 6L6 18M6 6l12 12" stroke-linecap="round" />
                    </svg>
                </button>

                <h2 class="text-[19px] font-bold text-gray-900 pb-3.5 border-b border-gray-200">
                    分享帳號
                </h2>

                <div class="mt-4 space-y-2.5 text-[15px] text-gray-800">
                    <p>
                        <span class="text-gray-700">銀行：</span>
                        <span>{{ store.virtualDepositAccount.bank }}</span>
                    </p>
                    <p>
                        <span class="text-gray-700">戶名：</span>
                        <span>{{ store.virtualDepositAccount.accountName }}</span>
                    </p>
                    <p class="flex items-center gap-1.5">
                        <span class="text-gray-700">帳號：</span>
                        <button
                            type="button"
                            class="inline-flex items-center gap-1.5 text-[#0A66E8] underline underline-offset-4 font-medium cursor-pointer"
                            @click="copyAccountNumber"
                        >
                            <span>{{ store.virtualDepositAccount.accountNumber }}</span>
                            <EtIcons name="copy" size-class="w-4 h-4" />
                        </button>
                    </p>
                </div>

                <!-- 高對比 QR Code 方框 -->
                <div class="mt-5 flex flex-col items-center">
                    <div class="w-48 h-48 rounded-2xl border border-gray-300 bg-white p-4 flex items-center justify-center shadow-xs">
                        <svg viewBox="0 0 21 21" class="w-full h-full text-gray-900" shape-rendering="crispEdges">
                            <rect width="21" height="21" fill="#FFFFFF" />
                            <!-- 左上定位框 -->
                            <path fill="currentColor" d="M0 0h7v7H0zM1 1v5h5V1zM2 2h3v3H2z" />
                            <!-- 右上定位框 -->
                            <path fill="currentColor" d="M14 0h7v7h-7zM15 1v5h5V1zM16 2h3v3h-3z" />
                            <!-- 左下定位框 -->
                            <path fill="currentColor" d="M0 14h7v7H0zM1 15v5h5v-5zM2 16h3v3H2z" />
                            <!-- 資料矩陣 -->
                            <path
                                fill="currentColor"
                                d="M8 0h2v2H8zm3 1h2v1h-2zM9 3h1v2H9zm2 1h2v2h-2zM8 6h3v2H8zM0 8h2v2H0zm3 1h3v1H3zm4 0h2v3H7zm3 1h2v2h-2zm3-2h3v2h-3zm4 0h4v2h-4zM1 11h2v2H1zm4 0h2v2H5zm5 1h3v2h-3zm4 0h2v2h-2zm4 1h3v2h-3zM8 14h2v2H8zm3 1h2v3h-2zm4-1h2v2h-2zm3 2h3v2h-3zM8 18h2v3H8zm5 1h3v2h-3zm4-1h2v3h-2zm-3-2h2v2h-2z"
                            />
                        </svg>
                    </div>

                    <button
                        type="button"
                        class="mt-3 inline-flex items-center gap-1 text-xs text-gray-500 hover:text-gray-700 cursor-pointer"
                        @click="store.refreshShareDate()"
                    >
                        <span>最後更新日期{{ store.lastUpdatedDate }}</span>
                        <EtIcons name="refresh" size-class="w-3.5 h-3.5" />
                    </button>
                </div>

                <div class="mt-5 space-y-3">
                    <button
                        type="button"
                        class="w-full py-3 rounded-full bg-[#003B95] hover:bg-[#002F78] text-white text-[15px] font-medium cursor-pointer"
                        @click="handleShare"
                    >
                        分享帳號
                    </button>
                    <button
                        type="button"
                        class="w-full py-3 rounded-full border border-[#0A66E8] bg-white text-[#0A66E8] text-[15px] font-medium cursor-pointer"
                        @click="handleDownloadQr"
                    >
                        長按圖片即可下載 QRCode
                    </button>
                </div>
            </div>
        </div>
    </Teleport>
</template>
