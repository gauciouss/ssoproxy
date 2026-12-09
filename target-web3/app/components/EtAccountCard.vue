<script setup lang="ts">
import { useAuthStore } from '~/stores/auth';
import { useEtreasuryStore } from '~/stores/etreasury';

const props = withDefaults(defineProps<{
    variant?: 'expanded' | 'compact';
}>(), {
    variant: 'expanded'
});

const authStore = useAuthStore();
const store = useEtreasuryStore();

const defaultCard = computed(() => ({
    title: authStore.user?.name || '何立偉',
    idText: authStore.user?.maskedId || 'F12591****',
    subLabel: '凱基證券分戶帳',
    balance: store.availableBalance
}));

const cardList = computed(() => {
    const stkAccount = authStore.user?.accounts.stk[0];
    const osbAccount = authStore.user?.accounts.osb[0];

    const list = [
        {
            ...defaultCard.value,
            subLabel: stkAccount ? `${stkAccount.name} ${stkAccount.bhno}-${stkAccount.acno}` : '凱基證券分戶帳'
        }
    ];

    if (osbAccount) {
        list.push({
            ...defaultCard.value,
            subLabel: `${osbAccount.name} ${osbAccount.bhno}-${osbAccount.acno}`
        });
    }

    return list;
});

const currentCard = computed(() => cardList.value[store.activeCardIndex % cardList.value.length] ?? defaultCard.value);

const formattedBalance = computed(() => {
    if (!store.showBalance) {
        return '$******';
    }
    return `$${currentCard.value.balance.toLocaleString('en-US')}`;
});

function prevCard(): void {
    const len = cardList.value.length;
    store.activeCardIndex = (store.activeCardIndex - 1 + len) % len;
}

function nextCard(): void {
    const len = cardList.value.length;
    store.activeCardIndex = (store.activeCardIndex + 1) % len;
}
</script>

<template>
    <section class="px-3 pt-2.5 pb-1 bg-white">
        <div
            class="relative overflow-hidden rounded-2xl bg-gradient-to-br from-[#023E9B] via-[#003482] to-[#002868] text-white shadow-md transition-all"
            :class="props.variant === 'expanded' ? 'px-5 pt-5 pb-6 min-h-[176px]' : 'px-5 py-4 min-h-[84px]'"
        >
            <!-- 右上角亮藍弧形裝飾 -->
            <div
                class="pointer-events-none absolute -top-10 -right-10 w-40 h-40 rounded-full bg-[#0A66E8]/85"
            />

            <!-- 頂部使用者名稱與 QRCode 按鈕 -->
            <div class="relative z-10 flex items-start justify-between">
                <div class="flex items-baseline gap-2.5 pt-1">
                    <span class="text-[18px] font-semibold tracking-wide">
                        {{ currentCard.title }}
                    </span>
                    <span class="text-xs text-blue-200/80 tracking-wider">
                        ID : {{ currentCard.idText }}
                    </span>
                </div>

                <button
                    type="button"
                    aria-label="顯示分享帳號 QR Code"
                    class="w-10 h-10 rounded-xl border border-white/75 bg-white/10 hover:bg-white/20 flex items-center justify-center text-white cursor-pointer"
                    @click="store.openShareModal()"
                >
                    <EtIcons name="qrcode" size-class="w-6 h-6" />
                </button>
            </div>

            <!-- 展開模式：可用餘額 -->
            <div v-if="props.variant === 'expanded'" class="relative z-10 mt-4">
                <p class="text-[13px] text-white/95">
                    可用餘額 <span class="text-blue-200/75">(不含已圈存金額)</span>
                </p>
                <div class="mt-1.5 flex items-center gap-3">
                    <span class="text-[36px] font-bold leading-none tracking-tight">
                        {{ formattedBalance }}
                    </span>
                    <button
                        type="button"
                        aria-label="切換顯示或隱藏餘額"
                        class="text-white/90 hover:text-white cursor-pointer p-1"
                        @click="store.toggleBalanceVisibility()"
                    >
                        <EtIcons :name="store.showBalance ? 'eye' : 'eye-off'" size-class="w-5 h-5" />
                    </button>
                </div>
            </div>

            <!-- 右下角左右切換圓形箭頭 -->
            <div
                class="relative z-10 flex items-center justify-end gap-2"
                :class="props.variant === 'expanded' ? 'mt-2 -mb-3' : 'mt-1 -mb-1'"
            >
                <button
                    type="button"
                    aria-label="上一張帳戶卡"
                    class="w-7 h-7 rounded-full bg-[#0A66E8] border border-white/60 flex items-center justify-center text-white hover:bg-[#1976F3] cursor-pointer"
                    @click="prevCard"
                >
                    <svg class="w-4 h-4" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5">
                        <path d="M15 18l-6-6 6-6" stroke-linecap="round" stroke-linejoin="round" />
                    </svg>
                </button>
                <button
                    type="button"
                    aria-label="下一張帳戶卡"
                    class="w-7 h-7 rounded-full bg-[#0A66E8] border border-white/60 flex items-center justify-center text-white hover:bg-[#1976F3] cursor-pointer"
                    @click="nextCard"
                >
                    <svg class="w-4 h-4" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5">
                        <path d="M9 18l6-6-6-6" stroke-linecap="round" stroke-linejoin="round" />
                    </svg>
                </button>
            </div>
        </div>

        <!-- 卡片下方指示短線 -->
        <div class="flex items-center gap-1.5 px-1 pt-2 pb-1">
            <span
                v-for="(_, index) in cardList"
                :key="index"
                class="h-[3px] rounded-full transition-all"
                :class="index === store.activeCardIndex % cardList.length ? 'w-5 bg-[#003B95]' : 'w-2.5 bg-gray-300'"
            />
        </div>
    </section>
</template>
