/** An open reader for one revision of a file. */
export interface Pooled<T> {
    key: string;
    value: T;
    busy: boolean;
    used: number;
}

/**
 * Keeps a limited number of readers open. A reader is used by one block at a time; when the pool is
 * full, the reader that was idle for the longest is closed to make room.
 */
export class ReaderPool<T extends { close(): void }> {
    private readonly readers: Pooled<T>[] = [];
    private readonly waiting: (() => void)[] = [];
    private opening = 0;
    private clock = 0;

    constructor(private readonly size: number) {}

    async acquire(key: string, open: () => Promise<T>): Promise<Pooled<T>> {
        for (;;) {
            const free = this.readers.find((reader) => !reader.busy && reader.key === key);
            if (free) {
                free.busy = true;
                return free;
            }
            if (this.readers.length + this.opening >= this.size) {
                const idle = this.readers.filter((reader) => !reader.busy).sort((a, b) => a.used - b.used)[0];
                if (!idle) {
                    await new Promise<void>((resolve) => this.waiting.push(resolve));
                    continue;
                }
                this.remove(idle);
            }
            this.opening++;
            try {
                const reader = { key, value: await open(), busy: true, used: 0 };
                this.readers.push(reader);
                return reader;
            } finally {
                this.opening--;
                this.wake();
            }
        }
    }

    /** A reader that failed is closed instead of being used again. */
    release(reader: Pooled<T>, reusable: boolean): void {
        reader.busy = false;
        reader.used = ++this.clock;
        if (!reusable) {
            this.remove(reader);
        }
        this.wake();
    }

    clear(): void {
        for (const reader of [...this.readers]) {
            this.remove(reader);
        }
        this.wake();
    }

    private remove(reader: Pooled<T>): void {
        const index = this.readers.indexOf(reader);
        if (index >= 0) {
            this.readers.splice(index, 1);
            reader.value.close();
        }
    }

    private wake(): void {
        for (const resolve of this.waiting.splice(0)) {
            resolve();
        }
    }
}
