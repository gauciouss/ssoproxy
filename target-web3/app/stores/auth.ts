import { defineStore } from 'pinia';
import type { SsoAccountItem, SsoRawUserRecord, SsoUserInfo } from '~/types/etreasury';

function maskIdentity(rawId: string): string {
    const trimmed = rawId.trim();
    if (!trimmed) {
        return 'F12591****';
    }
    if (trimmed.length <= 4) {
        return `${trimmed}****`;
    }
    return `${trimmed.slice(0, 6)}****`;
}

export function normalizeUserPayload(body: unknown): SsoUserInfo | null {
    if (!body) {
        return null;
    }

    const record: SsoRawUserRecord | undefined = Array.isArray(body)
        ? (body[0] as SsoRawUserRecord | undefined)
        : (body as SsoRawUserRecord);

    if (!record || typeof record !== 'object') {
        return null;
    }

    const id = String(record.ID ?? record.id ?? '').trim();
    if (!id) {
        return null;
    }

    const rawName = String(record.name ?? record.Name ?? '').trim();
    const stkRaw = record.Accounts?.STK ?? record.accounts?.stk ?? [];
    const osbRaw = record.Accounts?.OSB ?? record.accounts?.osb ?? [];

    const mapAccounts = (items: SsoAccountItem[]): SsoAccountItem[] =>
        items.map((item) => ({
            acno: String(item.acno ?? ''),
            bhno: String(item.bhno ?? ''),
            name: String(item.name ?? '')
        }));

    return {
        id,
        name: rawName || '何立偉',
        maskedId: maskIdentity(id),
        accounts: {
            stk: Array.isArray(stkRaw) ? mapAccounts(stkRaw) : [],
            osb: Array.isArray(osbRaw) ? mapAccounts(osbRaw) : []
        },
        raw: body
    };
}

export const useAuthStore = defineStore('auth', () => {
    const user = ref<SsoUserInfo | null>(null);
    const isLoading = ref(false);
    const lastError = ref<string | null>(null);

    const hasUser = computed(() => user.value !== null);

    function setUser(info: SsoUserInfo | null): void {
        user.value = info;
    }

    function clearUser(): void {
        user.value = null;
    }

    function setLoading(loading: boolean): void {
        isLoading.value = loading;
    }

    function setError(message: string | null): void {
        lastError.value = message;
    }

    return {
        user,
        isLoading,
        lastError,
        hasUser,
        setUser,
        clearUser,
        setLoading,
        setError
    };
});
