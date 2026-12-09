<script setup lang="ts">
import { useEtreasuryStore } from '~/stores/etreasury';
import type { TransferApplicationRecord } from '~/types/etreasury';

definePageMeta({
    cardVariant: 'compact'
});

const store = useEtreasuryStore();
const { showToast } = useToast();

const dateRangeMode = ref<'custom' | '7d' | '30d' | '90d'>('custom');
const startDate = ref('2026-11-01');
const endDate = ref('2026-12-09');
const selectedRecord = ref<TransferApplicationRecord | null>(null);

function formatChineseDate(isoDate: string): string {
    const [yyyy, mm, dd] = isoDate.split('-');
    if (!yyyy || !mm || !dd) {
        return isoDate;
    }
    return `${yyyy}年${Number(mm)}月${Number(dd)}日`;
}

function handleRangeModeChange(): void {
    const end = new Date('2026-12-09T00:00:00');
    if (dateRangeMode.value === 'custom') {
        return;
    }
    const days = dateRangeMode.value === '7d' ? 7 : dateRangeMode.value === '30d' ? 30 : 90;
    const start = new Date(end);
    start.setDate(end.getDate() - days);
    const yyyy = start.getFullYear();
    const mm = String(start.getMonth() + 1).padStart(2, '0');
    const dd = String(start.getDate()).padStart(2, '0');
    startDate.value = `${yyyy}-${mm}-${dd}`;
    endDate.value = '2026-12-09';
}

function handleSearch(): void {
    const start = new Date(startDate.value);
    const end = new Date(endDate.value);
    const diffDays = Math.ceil((end.getTime() - start.getTime()) / (1000 * 60 * 60 * 24));
    if (diffDays > 90) {
        showToast('最大查詢區間為近 90 日，請縮短查詢區間');
        return;
    }
    if (diffDays < 0) {
        showToast('起始日期不可大於結束日期');
        return;
    }
    showToast(`已更新查詢結果（共 ${filteredRecords.value.length} 筆）`);
}

const filteredRecords = computed(() => {
    const startNum = Number(startDate.value.replaceAll('-', ''));
    const endNum = Number(endDate.value.replaceAll('-', ''));
    return store.applicationRecords.filter((rec) => {
        const recNum = Number(rec.date.replaceAll('/', ''));
        return recNum >= startNum && recNum <= endNum;
    });
});
</script>

<template>
    <div class="space-y-4 pb-6">
        <h2 class="text-[20px] font-bold text-gray-900 text-center py-2">
            出入金申請狀態查詢
        </h2>

        <!-- 日期模式選擇 -->
        <div class="w-1/2">
            <select
                v-model="dateRangeMode"
                class="w-full bg-white border border-gray-300 rounded-xl px-3.5 py-2.5 text-[15px] text-gray-800 focus:border-[#0A66E8] focus:outline-none"
                @change="handleRangeModeChange"
            >
                <option value="custom">自訂日期</option>
                <option value="7d">近7日</option>
                <option value="30d">近30日</option>
                <option value="90d">近90日</option>
            </select>
        </div>

        <!-- 日期區間選擇 -->
        <div>
            <div class="flex items-center gap-2">
                <label class="relative flex-1 bg-white border border-gray-300 rounded-xl px-3 py-2.5 flex items-center justify-between cursor-pointer">
                    <span class="text-[14px] text-gray-800">{{ formatChineseDate(startDate) }}</span>
                    <EtIcons name="calendar" size-class="w-4 h-4 text-gray-500" />
                    <input
                        v-model="startDate"
                        type="date"
                        class="absolute inset-0 opacity-0 cursor-pointer"
                    >
                </label>

                <span class="text-gray-500 font-medium">~</span>

                <label class="relative flex-1 bg-white border border-gray-300 rounded-xl px-3 py-2.5 flex items-center justify-between cursor-pointer">
                    <span class="text-[14px] text-gray-800">{{ formatChineseDate(endDate) }}</span>
                    <EtIcons name="calendar" size-class="w-4 h-4 text-gray-500" />
                    <input
                        v-model="endDate"
                        type="date"
                        class="absolute inset-0 opacity-0 cursor-pointer"
                    >
                </label>
            </div>
            <p class="mt-2 text-xs text-gray-500">*最大查詢區間為近90日</p>
        </div>

        <!-- 查詢按鈕 -->
        <button
            type="button"
            class="w-full py-3.5 rounded-full bg-[#0A66E8] hover:bg-[#0052CC] text-white text-[16px] font-medium shadow-xs cursor-pointer"
            @click="handleSearch"
        >
            查詢
        </button>

        <!-- 申請紀錄列表 -->
        <div class="space-y-3 pt-1">
            <button
                v-for="record in filteredRecords"
                :key="record.id"
                type="button"
                class="w-full text-left bg-white rounded-2xl px-4 py-4 shadow-2xs flex items-center justify-between hover:bg-gray-50/70 transition-colors cursor-pointer"
                @click="selectedRecord = record"
            >
                <div class="flex items-center gap-2.5">
                    <span class="text-[14px] text-gray-600 tabular-nums">{{ record.date }}</span>
                    <span
                        class="px-3 py-0.5 rounded-full text-[13px] font-medium"
                        :class="record.status === 'failed'
                            ? 'bg-[#F00014] text-white'
                            : 'border border-gray-400 bg-white text-gray-700'"
                    >
                        {{ record.statusLabel }}
                    </span>
                </div>

                <div class="flex items-center gap-2">
                    <span
                        class="text-[18px] font-medium tabular-nums"
                        :class="record.status === 'failed' ? 'text-gray-400' : 'text-[#2E9E1E]'"
                    >
                        {{ record.type === 'deposit' ? '+' : '-' }}${{ record.amount.toLocaleString('en-US') }}
                    </span>
                    <span class="text-gray-700 text-lg">→</span>
                </div>
            </button>

            <div
                v-if="filteredRecords.length === 0"
                class="bg-white rounded-2xl px-5 py-8 text-center text-sm text-gray-500"
            >
                此查詢區間內尚無出入金申請紀錄
            </div>
        </div>

        <!-- 單筆明細 Modal -->
        <Teleport to="body">
            <div
                v-if="selectedRecord"
                class="fixed inset-0 z-50 bg-black/45 flex items-center justify-center px-6"
                @click.self="selectedRecord = null"
            >
                <div class="w-full max-w-[360px] bg-white rounded-2xl p-5 shadow-xl space-y-3">
                    <div class="flex items-center justify-between pb-2 border-b border-gray-100">
                        <h3 class="text-base font-bold text-gray-900">申請明細</h3>
                        <button
                            type="button"
                            class="text-gray-500 hover:text-gray-800 cursor-pointer"
                            @click="selectedRecord = null"
                        >
                            ✕
                        </button>
                    </div>
                    <div class="text-sm space-y-2 text-gray-700">
                        <p><span class="text-gray-500">申請日期：</span>{{ selectedRecord.date }}</p>
                        <p><span class="text-gray-500">交易狀態：</span>{{ selectedRecord.statusLabel }}</p>
                        <p><span class="text-gray-500">交易金額：</span>${{ selectedRecord.amount.toLocaleString('en-US') }}</p>
                        <p><span class="text-gray-500">往來銀行：</span>{{ selectedRecord.bankName }}</p>
                        <p><span class="text-gray-500">往來帳號：</span>{{ selectedRecord.accountNo }}</p>
                        <p><span class="text-gray-500">備註說明：</span>{{ selectedRecord.note }}</p>
                    </div>
                    <button
                        type="button"
                        class="w-full py-2.5 rounded-full bg-[#003B95] text-white text-sm font-medium cursor-pointer"
                        @click="selectedRecord = null"
                    >
                        確認
                    </button>
                </div>
            </div>
        </Teleport>
    </div>
</template>
