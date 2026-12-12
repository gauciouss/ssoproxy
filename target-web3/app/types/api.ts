export interface RequestHeader {
    [key: string]: unknown;
}

export interface RequestEntity<TBody = Record<string, unknown>> {
    header: RequestHeader;
    body: TBody;
}

export interface ResponseHeader {
    code: string;
    message: string;
    execTime: number;
}

export interface ResponseEntity<TBody = unknown> {
    body: TBody | null;
    header: ResponseHeader;
}

export interface RawResponseHeader {
    code?: string;
    Code?: string;
    message?: string;
    Message?: string;
    execTime?: number;
    ExecTime?: number;
}

export interface RawResponseEntity<TBody = unknown> {
    body?: TBody | null;
    Body?: TBody | null;
    header?: RawResponseHeader;
    Header?: RawResponseHeader;
}

export function normalizeResponseEntity<TBody>(
    raw: RawResponseEntity<TBody> | null | undefined
): ResponseEntity<TBody> {
    const rawHeader = raw?.header ?? raw?.Header;
    const body = raw?.body !== undefined ? raw.body : (raw?.Body ?? null);

    return {
        body,
        header: {
            code: rawHeader?.code ?? rawHeader?.Code ?? '',
            message: rawHeader?.message ?? rawHeader?.Message ?? '',
            execTime: rawHeader?.execTime ?? rawHeader?.ExecTime ?? 0
        }
    };
}
