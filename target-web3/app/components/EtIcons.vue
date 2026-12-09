<script setup lang="ts">
export type EtIconName =
    | 'withdraw'
    | 'deposit'
    | 'ledger'
    | 'qrcode'
    | 'eye'
    | 'eye-off'
    | 'copy'
    | 'refresh'
    | 'nav-home'
    | 'nav-transfer'
    | 'nav-inquiry'
    | 'nav-accounts'
    | 'trash'
    | 'calendar'
    | 'info';

defineProps<{
    name: EtIconName;
    sizeClass?: string;
}>();
</script>

<template>
    <!-- 出金申請圖示：手托錢幣 + 向上雙藍箭頭 -->
    <svg
        v-if="name === 'withdraw'"
        :class="sizeClass || 'w-12 h-12'"
        viewBox="0 0 64 64"
        fill="none"
        xmlns="http://www.w3.org/2000/svg"
    >
        <path
            d="M17 24V12M17 12L12.5 16.5M17 12L21.5 16.5"
            stroke="#0A66E8"
            stroke-width="2.5"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
        <path
            d="M47 28V16M47 16L42.5 20.5M47 16L51.5 20.5"
            stroke="#0A66E8"
            stroke-width="2.5"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
        <circle cx="32" cy="27" r="11" stroke="#4B5563" stroke-width="2.2" fill="#FFFFFF" />
        <text
            x="32"
            y="32"
            text-anchor="middle"
            fill="#4B5563"
            font-size="14"
            font-weight="600"
            font-family="sans-serif"
        >
            $
        </text>
        <path
            d="M16 42H23V53H16V42Z"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linejoin="round"
        />
        <path
            d="M23 44H35.5C37.5 44 38.5 45.2 38.5 46.8C38.5 48.2 37.3 49 35.5 49H30"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linecap="round"
        />
        <path
            d="M23 52H41.5L49 44.5C50 43.5 51.6 43.8 52.2 44.8C52.8 45.8 52.4 47.2 51.2 48.2L43.2 55.2C42.4 55.8 41.3 56 40.2 56H23"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
    </svg>

    <!-- 入金申請圖示：手托錢袋 + 向下雙藍箭頭 -->
    <svg
        v-else-if="name === 'deposit'"
        :class="sizeClass || 'w-12 h-12'"
        viewBox="0 0 64 64"
        fill="none"
        xmlns="http://www.w3.org/2000/svg"
    >
        <path
            d="M16 12V24M16 24L11.5 19.5M16 24L20.5 19.5"
            stroke="#0A66E8"
            stroke-width="2.5"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
        <path
            d="M47 10V22M47 22L42.5 17.5M47 22L51.5 17.5"
            stroke="#0A66E8"
            stroke-width="2.5"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
        <path
            d="M28 16H36L34.5 21H29.5L28 16Z"
            stroke="#4B5563"
            stroke-width="2"
            stroke-linejoin="round"
        />
        <path
            d="M29.5 21C24.5 23.5 22 28 22 33C22 37.5 25.5 40.5 32 40.5C38.5 40.5 42 37.5 42 33C42 28 39.5 23.5 34.5 21"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
        <text
            x="32"
            y="35"
            text-anchor="middle"
            fill="#0A66E8"
            font-size="13"
            font-weight="700"
            font-family="sans-serif"
        >
            $
        </text>
        <path
            d="M15 43H21.5V54H15V43Z"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linejoin="round"
        />
        <path
            d="M21.5 52H41L48.5 45C49.5 44 51 44.2 51.6 45.2C52.2 46.2 51.8 47.6 50.6 48.6L42.8 55.2C42 55.8 41 56 39.8 56H21.5"
            stroke="#4B5563"
            stroke-width="2.2"
            stroke-linecap="round"
            stroke-linejoin="round"
        />
    </svg>

    <!-- 帳務明細圖示：清單與硬幣 -->
    <svg
        v-else-if="name === 'ledger'"
        :class="sizeClass || 'w-12 h-12'"
        viewBox="0 0 64 64"
        fill="none"
        xmlns="http://www.w3.org/2000/svg"
    >
        <rect x="13" y="12" width="28" height="38" rx="3" stroke="#4B5563" stroke-width="2.2" />
        <path d="M22 10H32V15H22V10Z" fill="#FFFFFF" stroke="#4B5563" stroke-width="2" />
        <rect x="18" y="21" width="4" height="4" stroke="#0A66E8" stroke-width="1.8" />
        <path d="M25 23H36" stroke="#4B5563" stroke-width="2" stroke-linecap="round" />
        <rect x="18" y="29" width="4" height="4" stroke="#0A66E8" stroke-width="1.8" />
        <path d="M25 31H36" stroke="#4B5563" stroke-width="2" stroke-linecap="round" />
        <rect x="18" y="37" width="4" height="4" stroke="#0A66E8" stroke-width="1.8" />
        <path d="M25 39H33" stroke="#4B5563" stroke-width="2" stroke-linecap="round" />
        <circle cx="38" cy="44" r="9.5" fill="#FFFFFF" stroke="#4B5563" stroke-width="2.2" />
        <text
            x="38"
            y="48.5"
            text-anchor="middle"
            fill="#4B5563"
            font-size="13"
            font-weight="600"
            font-family="sans-serif"
        >
            $
        </text>
        <ellipse cx="51" cy="36" rx="5.5" ry="2.5" fill="#FFFFFF" stroke="#4B5563" stroke-width="2" />
        <path d="M45.5 36V41C45.5 42.4 48 43.5 51 43.5C54 43.5 56.5 42.4 56.5 41V36" stroke="#4B5563" stroke-width="2" />
        <path d="M45.5 41V46C45.5 47.4 48 48.5 51 48.5C54 48.5 56.5 47.4 56.5 46V41" stroke="#4B5563" stroke-width="2" />
        <path d="M45.5 46V51C45.5 52.4 48 53.5 51 53.5C54 53.5 56.5 52.4 56.5 51V46" stroke="#4B5563" stroke-width="2" />
    </svg>

    <!-- QR Code 圖示 -->
    <svg
        v-else-if="name === 'qrcode'"
        :class="sizeClass || 'w-6 h-6'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.8"
    >
        <rect x="3" y="3" width="7" height="7" rx="1" />
        <rect x="5" y="5" width="3" height="3" fill="currentColor" />
        <rect x="14" y="3" width="7" height="7" rx="1" />
        <rect x="16" y="5" width="3" height="3" fill="currentColor" />
        <rect x="3" y="14" width="7" height="7" rx="1" />
        <rect x="5" y="16" width="3" height="3" fill="currentColor" />
        <path d="M14 14H17V17H14V14ZM19 14H21V16H19V14ZM14 19H16V21H14V19ZM18 18H21V21H18V18Z" fill="currentColor" stroke="none" />
    </svg>

    <!-- 眼睛開 -->
    <svg
        v-else-if="name === 'eye'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="currentColor"
    >
        <path d="M12 5C6.5 5 2 9.2 1 12c1 2.8 5.5 7 11 7s10-4.2 11-7c-1-2.8-5.5-7-11-7zm0 11.5a4.5 4.5 0 1 1 0-9 4.5 4.5 0 0 1 0 9zm0-7a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5z" />
    </svg>

    <!-- 眼睛關 -->
    <svg
        v-else-if="name === 'eye-off'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
    >
        <path d="M17.94 17.94A10.94 10.94 0 0 1 12 19c-5.5 0-10-4.2-11-7a18.2 18.2 0 0 1 5.06-5.94" stroke-linecap="round" />
        <path d="M9.9 4.24A10.8 10.8 0 0 1 12 4c5.5 0 10 4.2 11 7a18.3 18.3 0 0 1-2.16 3.19" stroke-linecap="round" />
        <path d="M1 1l22 22" stroke-linecap="round" />
    </svg>

    <!-- 複製圖示 -->
    <svg
        v-else-if="name === 'copy'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
    >
        <rect x="9" y="9" width="11" height="11" rx="2" />
        <path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1" />
    </svg>

    <!-- 更新圖示 -->
    <svg
        v-else-if="name === 'refresh'"
        :class="sizeClass || 'w-4 h-4'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2.2"
    >
        <path d="M21 12a9 9 0 1 1-2.64-6.36" stroke-linecap="round" />
        <path d="M21 3v6h-6" stroke-linecap="round" stroke-linejoin="round" />
    </svg>

    <!-- 底部導覽：帳戶總覽 -->
    <svg
        v-else-if="name === 'nav-home'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="currentColor"
    >
        <path d="M12 3.2 3 10.5V20a1 1 0 0 0 1 1h5v-6h6v6h5a1 1 0 0 0 1-1v-9.5L12 3.2z" />
    </svg>

    <!-- 底部導覽：出入金申請 -->
    <svg
        v-else-if="name === 'nav-transfer'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
    >
        <circle cx="12" cy="9" r="6" fill="currentColor" fill-opacity="0.15" />
        <path d="M12 6v6m-2-4.5c0-.8.9-1.5 2-1.5s2 .7 2 1.5-.9 1.5-2 1.5-2 .7-2 1.5.9 1.5 2 1.5 2-.7 2-1.5" stroke-linecap="round" />
        <path d="M5 18h11l3-2" stroke-linecap="round" stroke-linejoin="round" />
    </svg>

    <!-- 底部導覽：帳務查詢 -->
    <svg
        v-else-if="name === 'nav-inquiry'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.8"
    >
        <path d="M6 3h9l4 4v14H6V3z" stroke-linejoin="round" />
        <path d="M15 3v4h4" stroke-linejoin="round" />
        <text x="12.5" y="16" text-anchor="middle" fill="currentColor" stroke="none" font-size="9" font-weight="700">$</text>
    </svg>

    <!-- 底部導覽：帳戶約定 -->
    <svg
        v-else-if="name === 'nav-accounts'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
    >
        <path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71" stroke-linecap="round" />
        <path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" stroke-linecap="round" />
    </svg>

    <!-- 垃圾桶 -->
    <svg
        v-else-if="name === 'trash'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.8"
    >
        <path d="M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14M10 11v6M14 11v6" stroke-linecap="round" stroke-linejoin="round" />
    </svg>

    <!-- 日曆 -->
    <svg
        v-else-if="name === 'calendar'"
        :class="sizeClass || 'w-5 h-5'"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="1.8"
    >
        <rect x="3" y="5" width="18" height="16" rx="2" />
        <path d="M16 3v4M8 3v4M3 10h18" stroke-linecap="round" />
    </svg>

    <!-- 藍色 i 提示圖示 -->
    <span
        v-else-if="name === 'info'"
        class="inline-flex items-center justify-center w-5 h-5 rounded-full bg-[#0A66E8] text-white text-xs font-bold leading-none"
    >
        i
    </span>
</template>
