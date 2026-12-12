<script setup lang="ts">
import type { BankAccount } from '~/types/etreasury';

defineProps<{
    open: boolean;
    title: string;
    accounts: BankAccount[];
    selectedId: string;
}>();

const emit = defineEmits<{
    close: [];
    select: [accountId: string];
}>();
</script>

<template>
    <Teleport to="body">
        <div
            v-if="open"
            class="fixed inset-0 z-50 bg-black/45 flex items-end justify-center"
            @click.self="emit('close')"
        >
            <div class="w-full max-w-[430px] bg-white rounded-t-3xl px-5 pt-5 pb-7 shadow-2xl">
                <div class="flex items-center justify-between pb-3 border-b border-gray-100">
                    <h3 class="text-base font-bold text-gray-900">{{ title }}</h3>
                    <button
                        type="button"
                        class="text-gray-500 hover:text-gray-800 p-1 cursor-pointer"
                        @click="emit('close')"
                    >
                        ✕
                    </button>
                </div>

                <div class="mt-3 space-y-2.5 max-h-[55vh] overflow-y-auto">
                    <button
                        v-for="account in accounts"
                        :key="account.id"
                        type="button"
                        class="w-full text-left p-3.5 rounded-xl border transition-colors cursor-pointer"
                        :class="account.id === selectedId ? 'border-[#0A66E8] bg-blue-50/60' : 'border-gray-200 bg-white'"
                        @click="emit('select', account.id)"
                    >
                        <div class="flex items-center justify-between gap-2">
                            <div>
                                <span
                                    v-if="account.tag"
                                    class="inline-block mb-1 px-2.5 py-0.5 rounded-full text-xs font-medium bg-[#7B7B7B] text-white"
                                >
                                    {{ account.tag }}
                                </span>
                                <p class="text-[15px] font-medium text-gray-900">{{ account.bankName }}</p>
                                <p class="text-sm text-gray-600">{{ account.displayText }}</p>
                            </div>
                            <span
                                v-if="account.id === selectedId"
                                class="w-5 h-5 rounded-full bg-[#0A66E8] text-white text-xs flex items-center justify-center shrink-0"
                            >
                                ✓
                            </span>
                        </div>
                    </button>
                </div>
            </div>
        </div>
    </Teleport>
</template>
