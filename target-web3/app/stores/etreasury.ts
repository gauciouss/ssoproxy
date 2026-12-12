import { defineStore } from 'pinia';
import type { BankAccount, LedgerEntry, TransferApplicationRecord } from '~/types/etreasury';

export const useEtreasuryStore = defineStore('etreasury', () => {
    const availableBalance = ref(213080);
    const frozenAmount = ref(0);
    const showBalance = ref(true);
    const activeCardIndex = ref(0);
    const shareModalOpen = ref(false);
    const lastUpdatedDate = ref('2026/12/9');
    const settlementAccountNo = ref('027980695');
    const contractStatus = ref('正常');

    const virtualDepositAccount = ref({
        bank: '凱基商業銀行城東分行(8090072)',
        bankShort: '凱基商業銀行城東分行(809)',
        accountName: '凱基證券股份有限公司客戶分戶帳交割專戶',
        accountNumber: '00620027980695'
    });

    const depositBankAccounts = ref<BankAccount[]>([
        {
            id: 'dep-1',
            tag: '原交割帳戶',
            bankName: '凱基銀',
            bankCode: '809',
            accountNumber: '60198000004550',
            displayText: '(809)-60198000004550',
            category: 'deposit'
        },
        {
            id: 'dep-2',
            tag: '自設出入金帳戶',
            bankName: '凱基商業銀行中和分行',
            bankCode: '809',
            accountNumber: '0060268200001021',
            displayText: '(809)-0060268200001021',
            category: 'deposit',
            deletable: true
        }
    ]);

    const authDebitAccounts = ref<BankAccount[]>([
        {
            id: 'auth-1',
            bankName: '凱基商業銀行',
            bankCode: '809',
            accountNumber: '0060268200001021',
            displayText: '(809)0060268200001021',
            category: 'authDebit'
        }
    ]);

    const secondaryDebitAccounts = ref<BankAccount[]>([
        {
            id: 'sec-1',
            bankName: '凱基商業銀行',
            bankCode: '809',
            accountNumber: '60198000004550',
            displayText: '(809)-60198000004550',
            category: 'secondaryDebit'
        }
    ]);

    const withdrawAccounts = ref<BankAccount[]>([
        {
            id: 'wd-1',
            tag: '原交割帳戶',
            bankName: '凱基銀',
            bankCode: '809',
            accountNumber: '60198000004550',
            displayText: '(809)-60198000004550',
            isDefaultWithdraw: false,
            deletable: false,
            category: 'withdraw'
        },
        {
            id: 'wd-2',
            tag: '自設出入金帳戶',
            bankName: '凱基商業銀行中和分行',
            bankCode: '809',
            accountNumber: '0060268200001021',
            displayText: '(809)0060268200001021',
            isDefaultWithdraw: true,
            deletable: true,
            category: 'withdraw'
        }
    ]);

    const selectedWithdrawAccountId = ref('wd-2');
    const selectedAuthDebitAccountId = ref('auth-1');

    const applicationRecords = ref<TransferApplicationRecord[]>([
        {
            id: 'app-1',
            date: '2026/11/17',
            type: 'deposit',
            status: 'success',
            statusLabel: '入金成功',
            amount: 200000,
            bankName: '凱基商業銀行中和分行',
            accountNo: '(809)0060268200001021',
            note: '授權扣款入金已完成入帳'
        },
        {
            id: 'app-2',
            date: '2026/11/17',
            type: 'deposit',
            status: 'failed',
            statusLabel: '入金失敗',
            amount: 200000,
            bankName: '凱基商業銀行中和分行',
            accountNo: '(809)0060268200001021',
            note: '授權扣款餘額不足或逾時未完成'
        }
    ]);

    const ledgerEntries = ref<LedgerEntry[]>([
        {
            id: 'led-1',
            date: '2026/12/08',
            title: '授權扣款入金',
            type: 'credit',
            amount: 50000,
            balanceAfter: 213080,
            referenceNo: 'ET202612080012'
        },
        {
            id: 'led-2',
            date: '2026/12/05',
            title: '證券交割款扣款',
            type: 'debit',
            amount: 36920,
            balanceAfter: 163080,
            referenceNo: 'ET202612050089'
        },
        {
            id: 'led-3',
            date: '2026/11/17',
            title: '授權扣款入金',
            type: 'credit',
            amount: 200000,
            balanceAfter: 200000,
            referenceNo: 'ET202611170003'
        }
    ]);

    const selectedWithdrawAccount = computed<BankAccount | undefined>(() =>
        withdrawAccounts.value.find((item) => item.id === selectedWithdrawAccountId.value)
        ?? withdrawAccounts.value[0]
    );

    const selectedAuthDebitAccount = computed<BankAccount | undefined>(() =>
        authDebitAccounts.value.find((item) => item.id === selectedAuthDebitAccountId.value)
        ?? authDebitAccounts.value[0]
    );

    function toggleBalanceVisibility(): void {
        showBalance.value = !showBalance.value;
    }

    function openShareModal(): void {
        shareModalOpen.value = true;
    }

    function closeShareModal(): void {
        shareModalOpen.value = false;
    }

    function refreshShareDate(): void {
        const now = new Date();
        lastUpdatedDate.value = `${now.getFullYear()}/${now.getMonth() + 1}/${now.getDate()}`;
    }

    function setDefaultWithdrawAccount(accountId: string): void {
        withdrawAccounts.value = withdrawAccounts.value.map((acc) => ({
            ...acc,
            isDefaultWithdraw: acc.id === accountId
        }));
        selectedWithdrawAccountId.value = accountId;
    }

    function deleteWithdrawAccount(accountId: string): void {
        const target = withdrawAccounts.value.find((a) => a.id === accountId);
        if (!target || !target.deletable) {
            return;
        }
        withdrawAccounts.value = withdrawAccounts.value.filter((a) => a.id !== accountId);
        if (selectedWithdrawAccountId.value === accountId && withdrawAccounts.value[0]) {
            selectedWithdrawAccountId.value = withdrawAccounts.value[0].id;
            withdrawAccounts.value[0].isDefaultWithdraw = true;
        }
    }

    function addBankAccount(category: 'deposit' | 'authDebit', bankName: string, bankCode: string, accountNumber: string): void {
        const id = `${category}-${Date.now()}`;
        const formatted = `(${bankCode})-${accountNumber}`;
        if (category === 'deposit') {
            depositBankAccounts.value.push({
                id,
                tag: '自設出入金帳戶',
                bankName,
                bankCode,
                accountNumber,
                displayText: formatted,
                deletable: true,
                category: 'deposit'
            });
            withdrawAccounts.value.push({
                id: `wd-${Date.now()}`,
                tag: '自設出入金帳戶',
                bankName,
                bankCode,
                accountNumber,
                displayText: `(${bankCode})${accountNumber}`,
                isDefaultWithdraw: false,
                deletable: true,
                category: 'withdraw'
            });
        }
        else {
            authDebitAccounts.value.push({
                id,
                bankName,
                bankCode,
                accountNumber,
                displayText: `(${bankCode})${accountNumber}`,
                category: 'authDebit'
            });
        }
    }

    function submitWithdraw(amount: number, setAsDefault: boolean): boolean {
        if (amount < 1000 || amount > availableBalance.value) {
            return false;
        }

        const account = selectedWithdrawAccount.value;
        if (setAsDefault && account) {
            setDefaultWithdrawAccount(account.id);
        }

        availableBalance.value -= amount;
        const today = formatTodaySlash();

        applicationRecords.value.unshift({
            id: `app-${Date.now()}`,
            date: today,
            type: 'withdraw',
            status: 'success',
            statusLabel: '出金成功',
            amount,
            bankName: account?.bankName ?? '凱基商業銀行中和分行',
            accountNo: account?.displayText ?? '(809)0060268200001021',
            note: 'eACH 即時出金申請已完成'
        });

        ledgerEntries.value.unshift({
            id: `led-${Date.now()}`,
            date: today,
            title: 'e財庫出金',
            type: 'debit',
            amount,
            balanceAfter: availableBalance.value,
            referenceNo: `ET${Date.now()}`
        });

        return true;
    }

    function submitDeposit(amount: number): boolean {
        if (amount < 1000 || amount > 50000000) {
            return false;
        }

        const account = selectedAuthDebitAccount.value;
        availableBalance.value += amount;
        const today = formatTodaySlash();

        applicationRecords.value.unshift({
            id: `app-${Date.now()}`,
            date: today,
            type: 'deposit',
            status: 'success',
            statusLabel: '入金成功',
            amount,
            bankName: account?.bankName ?? '凱基商業銀行',
            accountNo: account?.displayText ?? '(809)0060268200001021',
            note: '授權扣款入金e財庫完成'
        });

        ledgerEntries.value.unshift({
            id: `led-${Date.now()}`,
            date: today,
            title: '授權扣款入金',
            type: 'credit',
            amount,
            balanceAfter: availableBalance.value,
            referenceNo: `ET${Date.now()}`
        });

        return true;
    }

    function formatTodaySlash(): string {
        const now = new Date();
        const yyyy = now.getFullYear();
        const mm = String(now.getMonth() + 1).padStart(2, '0');
        const dd = String(now.getDate()).padStart(2, '0');
        return `${yyyy}/${mm}/${dd}`;
    }

    return {
        availableBalance,
        frozenAmount,
        showBalance,
        activeCardIndex,
        shareModalOpen,
        lastUpdatedDate,
        settlementAccountNo,
        contractStatus,
        virtualDepositAccount,
        depositBankAccounts,
        authDebitAccounts,
        secondaryDebitAccounts,
        withdrawAccounts,
        selectedWithdrawAccountId,
        selectedAuthDebitAccountId,
        selectedWithdrawAccount,
        selectedAuthDebitAccount,
        applicationRecords,
        ledgerEntries,
        toggleBalanceVisibility,
        openShareModal,
        closeShareModal,
        refreshShareDate,
        setDefaultWithdrawAccount,
        deleteWithdrawAccount,
        addBankAccount,
        submitWithdraw,
        submitDeposit
    };
});
