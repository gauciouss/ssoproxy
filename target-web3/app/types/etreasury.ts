export interface SsoAccountItem {
    acno: string;
    bhno: string;
    name: string;
}

export interface SsoRawUserRecord {
    ID?: string;
    id?: string;
    name?: string;
    Name?: string;
    Accounts?: {
        STK?: SsoAccountItem[];
        OSB?: SsoAccountItem[];
    };
    accounts?: {
        stk?: SsoAccountItem[];
        osb?: SsoAccountItem[];
    };
}

export interface SsoUserInfo {
    id: string;
    name: string;
    maskedId: string;
    accounts: {
        stk: SsoAccountItem[];
        osb: SsoAccountItem[];
    };
    raw: unknown;
}

export interface BankAccount {
    id: string;
    tag?: string;
    bankName: string;
    bankCode: string;
    accountNumber: string;
    displayText: string;
    isDefaultWithdraw?: boolean;
    deletable?: boolean;
    category: 'deposit' | 'authDebit' | 'secondaryDebit' | 'withdraw';
}

export type TransferStatusType = 'success' | 'failed' | 'pending';

export interface TransferApplicationRecord {
    id: string;
    date: string;
    type: 'deposit' | 'withdraw';
    status: TransferStatusType;
    statusLabel: string;
    amount: number;
    bankName: string;
    accountNo: string;
    note: string;
}

export interface LedgerEntry {
    id: string;
    date: string;
    title: string;
    type: 'credit' | 'debit' | 'frozen';
    amount: number;
    balanceAfter: number;
    referenceNo: string;
}
