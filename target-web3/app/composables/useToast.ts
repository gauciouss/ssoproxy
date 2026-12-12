export function useToast() {
    const message = useState<string | null>('et-toast-message', () => null);
    let timer: ReturnType<typeof setTimeout> | null = null;

    function showToast(text: string, durationMs = 2400): void {
        message.value = text;
        if (timer) {
            clearTimeout(timer);
        }
        if (import.meta.client) {
            timer = setTimeout(() => {
                message.value = null;
            }, durationMs);
        }
    }

    return {
        message,
        showToast
    };
}
