import type { Backend, FileInfo } from './backend';

/** Proton Drive stores files in blocks of 4 MiB, so reading in the same unit wastes nothing. */
export const CHUNK_SIZE = 4 * 1024 * 1024;

export interface StreamOptions {
    cacheBytes: number;
    readAhead: number;
    parallel: number;
    retries: number;
    chunkSize?: number;
}

interface Job {
    urgent: boolean;
    signals: (AbortSignal | undefined)[];
    run: () => Promise<void>;
    drop: () => void;
}

/**
 * Block cache with read ahead. Blocks a player is waiting for are always fetched before blocks that
 * are only read ahead, and queued read ahead is dropped when its request is closed.
 */
export class ChunkStore {
    private readonly cache = new Map<string, Uint8Array>();
    private readonly pending = new Map<string, { promise: Promise<Uint8Array>; job: Job }>();
    private readonly queue: Job[] = [];
    private cachedBytes = 0;
    private running = 0;
    readonly chunkSize: number;

    constructor(
        private readonly backend: Backend,
        private readonly options: StreamOptions,
    ) {
        this.chunkSize = options.chunkSize ?? CHUNK_SIZE;
    }

    /** Streams the inclusive byte range of a file. The first block is loaded before this resolves. */
    async open(id: string, info: FileInfo, start: number, end: number): Promise<ReadableStream<Uint8Array>> {
        const abort = new AbortController();
        let position = start;
        let first: Uint8Array | null = await this.slice(id, info, position, end, abort.signal);

        return new ReadableStream<Uint8Array>(
            {
                pull: async (controller) => {
                    try {
                        const data = first ?? (await this.slice(id, info, position, end, abort.signal));
                        first = null;
                        position += data.length;
                        controller.enqueue(data);
                        if (position > end) {
                            controller.close();
                        }
                    } catch (error) {
                        abort.abort();
                        controller.error(error);
                    }
                },
                cancel: () => {
                    abort.abort();
                    this.prune();
                },
            },
            { highWaterMark: 0 },
        );
    }

    clear(): void {
        this.cache.clear();
        this.cachedBytes = 0;
    }

    private async slice(
        id: string,
        info: FileInfo,
        position: number,
        end: number,
        signal: AbortSignal,
    ): Promise<Uint8Array> {
        const index = Math.floor(position / this.chunkSize);
        const wanted = this.chunk(id, info, index, true, signal);

        const lastIndex = Math.floor((info.size - 1) / this.chunkSize);
        // Only read ahead for requests that continue past this block, not for short probes.
        const limit = Math.min(Math.floor(end / this.chunkSize), index + this.options.readAhead, lastIndex);
        for (let next = index + 1; next <= limit; next++) {
            this.chunk(id, info, next, false, signal).catch(() => {});
        }

        const data = await wanted;
        const from = position - index * this.chunkSize;
        const to = Math.min(data.length, end - index * this.chunkSize + 1);
        return data.subarray(from, to);
    }

    private chunk(id: string, info: FileInfo, index: number, urgent: boolean, signal: AbortSignal): Promise<Uint8Array> {
        const key = `${id}\n${info.revision}\n${index}`;

        const cached = this.cache.get(key);
        if (cached) {
            this.cache.delete(key);
            this.cache.set(key, cached);
            return Promise.resolve(cached);
        }

        const existing = this.pending.get(key);
        if (existing) {
            existing.job.urgent ||= urgent;
            existing.job.signals.push(signal);
            this.schedule();
            return existing.promise;
        }

        const offset = index * this.chunkSize;
        const length = Math.min(this.chunkSize, info.size - offset);
        const { promise, resolve, reject } = Promise.withResolvers<Uint8Array>();
        const job: Job = {
            urgent,
            signals: [signal],
            drop: () => {
                this.pending.delete(key);
                reject(new Error('Request closed'));
            },
            run: async () => {
                try {
                    const data = await this.fetch(id, offset, length);
                    this.store(key, data);
                    resolve(data);
                } catch (error) {
                    reject(error);
                } finally {
                    this.pending.delete(key);
                }
            },
        };
        promise.catch(() => {});
        this.pending.set(key, { promise, job });
        this.queue.push(job);
        this.schedule();
        return promise;
    }

    private async fetch(id: string, offset: number, length: number): Promise<Uint8Array> {
        for (let attempt = 0; ; attempt++) {
            try {
                const data = await this.backend.read(id, offset, length);
                if (data.length !== length) {
                    throw new Error(`Short read: expected ${length} bytes, got ${data.length}`);
                }
                return data;
            } catch (error) {
                if (attempt >= this.options.retries) {
                    throw error;
                }
                await Bun.sleep(500 * 2 ** attempt);
            }
        }
    }

    private store(key: string, data: Uint8Array): void {
        this.cache.set(key, data);
        this.cachedBytes += data.length;
        for (const [oldKey, old] of this.cache) {
            if (this.cachedBytes <= this.options.cacheBytes || oldKey === key) {
                break;
            }
            this.cache.delete(oldKey);
            this.cachedBytes -= old.length;
        }
    }

    private prune(): void {
        for (let i = this.queue.length - 1; i >= 0; i--) {
            const job = this.queue[i]!;
            if (job.signals.every((signal) => signal?.aborted)) {
                this.queue.splice(i, 1);
                job.drop();
            }
        }
    }

    private schedule(): void {
        this.prune();
        while (this.queue.length > 0) {
            let next = this.queue.findIndex((job) => job.urgent);
            // One slot stays free for blocks a player is waiting for.
            const limit = next >= 0 ? this.options.parallel : Math.max(1, this.options.parallel - 1);
            if (this.running >= limit) {
                return;
            }
            next = Math.max(next, 0);
            const [job] = this.queue.splice(next, 1);
            this.running++;
            void job!.run().finally(() => {
                this.running--;
                this.schedule();
            });
        }
    }
}
