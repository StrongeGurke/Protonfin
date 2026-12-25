import type { Backend, FileInfo } from './backend';
import type { DiskCache } from './diskCache';

/** Proton Drive stores files in blocks of 4 MiB, so reading in the same unit wastes nothing. */
export const CHUNK_SIZE = 4 * 1024 * 1024;

export interface StreamOptions {
    cacheBytes: number;
    readAhead: number;
    parallel: number;
    retries: number;
    chunkSize?: number;
    disk?: DiskCache | null;
    /** The memory cache is emptied after this long without use. 0 keeps it. */
    idleMs?: number;
}

/** A file to prepare before anybody asks for it. */
export interface WarmItem {
    id: string;
    /** Where somebody stopped watching, between 0 and 1. */
    fraction?: number;
}

export interface ActiveStream {
    name: string;
    size: number;
    position: number;
    bytesPerSecond: number;
}

interface Playing {
    name: string;
    size: number;
    position: number;
    requests: number;
    seen: number;
    served: { at: number; bytes: number }[];
}

/** A player pausing for a moment between two range requests is still playing. */
const LINGER_MS = 15_000;
const SPEED_WINDOW_MS = 10_000;
/** The first entries of a list are prepared even when that pushes out something less wanted. */
const ALWAYS_PREPARE = 50;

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
    readonly traffic = { fromProton: 0, served: 0, fromCache: 0 };
    private readonly playing = new Map<string, Playing>();
    private readonly urgentWarm: WarmItem[] = [];
    private backgroundWarm: WarmItem[] = [];
    private warming = false;
    private warmed = 0;
    private used = 0;
    private idleTimer: ReturnType<typeof setTimeout> | null = null;
    /** How far the current background list has been worked through. */
    private position = 0;

    constructor(
        private readonly backend: Backend,
        private readonly options: StreamOptions,
    ) {
        this.chunkSize = options.chunkSize ?? CHUNK_SIZE;
    }

    /** Streams the inclusive byte range of a file. The first block is loaded before this resolves. */
    async open(
        id: string,
        info: FileInfo,
        start: number,
        end: number,
        background = false,
    ): Promise<ReadableStream<Uint8Array>> {
        const abort = new AbortController();
        let position = start;
        let first: Uint8Array | null = await this.slice(id, info, position, end, !background, abort.signal);
        const playing = background ? null : this.track(id, info, start);
        let done = false;
        const finish = () => {
            if (!done && playing) {
                done = true;
                playing.requests--;
                playing.seen = Date.now();
            }
        };

        return new ReadableStream<Uint8Array>(
            {
                pull: async (controller) => {
                    try {
                        const data = first ?? (await this.slice(id, info, position, end, !background, abort.signal));
                        first = null;
                        position += data.length;
                        if (playing) {
                            this.count(playing, position, data.length);
                        }
                        controller.enqueue(data);
                        if (position > end) {
                            finish();
                            controller.close();
                        }
                    } catch (error) {
                        finish();
                        abort.abort();
                        controller.error(error);
                    }
                },
                cancel: () => {
                    finish();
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
        this.urgentWarm.length = 0;
        this.backgroundWarm = [];
        this.options.disk?.clear();
    }

    /**
     * Prepares the start of files. Urgent items (somebody is looking at them) jump the queue, other
     * calls replace the list of what to prepare when there is time.
     */
    warm(items: WarmItem[], urgent: boolean): void {
        if (urgent) {
            this.urgentWarm.unshift(...items);
            this.urgentWarm.length = Math.min(this.urgentWarm.length, 20);
        } else {
            this.backgroundWarm = [...items];
            this.position = 0;
        }
        void this.runWarm();
    }

    get warmState() {
        return { pending: this.urgentWarm.length + this.backgroundWarm.length, done: this.warmed };
    }

    get memoryBytes(): number {
        return this.cachedBytes;
    }

    /** One timer while something is cached and none otherwise, so an idle bridge really sleeps. */
    private armIdle(delay: number): void {
        if (this.idleTimer || delay <= 0) {
            return;
        }
        this.idleTimer = setTimeout(() => {
            this.idleTimer = null;
            const idleMs = this.options.idleMs ?? 0;
            const left = this.used + idleMs - Date.now();
            if (left > 0 || this.pending.size > 0 || this.active().length > 0) {
                // A paused player still holds its request open.
                this.armIdle(Math.max(left, Math.min(idleMs, LINGER_MS)));
                return;
            }
            this.cache.clear();
            this.cachedBytes = 0;
            this.backend.idle?.();
            Bun.gc(true);
        }, delay);
        this.idleTimer.unref();
    }

    /** What is being watched or listened to right now. */
    active(): ActiveStream[] {
        const now = Date.now();
        const result: ActiveStream[] = [];
        for (const [id, playing] of this.playing) {
            if (playing.requests <= 0 && now - playing.seen > LINGER_MS) {
                this.playing.delete(id);
                continue;
            }
            playing.served = playing.served.filter((entry) => now - entry.at <= SPEED_WINDOW_MS);
            const bytes = playing.served.reduce((sum, entry) => sum + entry.bytes, 0);
            result.push({
                name: playing.name,
                size: playing.size,
                position: playing.position,
                bytesPerSecond: Math.round(bytes / (SPEED_WINDOW_MS / 1000)),
            });
        }
        return result;
    }

    private track(id: string, info: FileInfo, start: number): Playing {
        let playing = this.playing.get(id);
        if (!playing) {
            playing = { name: info.name, size: info.size, position: start, requests: 0, seen: Date.now(), served: [] };
            this.playing.set(id, playing);
        }
        playing.requests++;
        return playing;
    }

    private count(playing: Playing, position: number, bytes: number): void {
        playing.position = position;
        playing.seen = Date.now();
        playing.served.push({ at: playing.seen, bytes });
        if (playing.served.length > 200) {
            playing.served.shift();
        }
        this.traffic.served += bytes;
    }

    /** One file after the other, so that players always find free download slots. */
    private async runWarm(): Promise<void> {
        if (this.warming) {
            return;
        }
        this.warming = true;
        try {
            for (;;) {
                const urgent = this.urgentWarm.length > 0;
                const item = urgent ? this.urgentWarm.shift() : this.backgroundWarm.shift();
                if (!item) {
                    return;
                }
                const important = urgent || this.position++ < ALWAYS_PREPARE;
                try {
                    await this.prepare(item, urgent, important);
                    this.warmed++;
                } catch (error) {
                    console.error(`Preparing a file failed: ${error instanceof Error ? error.message : error}`);
                }
            }
        } finally {
            this.warming = false;
        }
    }

    private async prepare(item: WarmItem, urgent: boolean, important: boolean): Promise<void> {
        if (!this.backend.signedIn()) {
            this.backgroundWarm = [];
            return;
        }
        const disk = this.options.disk;
        // Without a disk, only what is about to be played is worth holding in memory.
        if (!urgent && !disk) {
            return;
        }
        const info = await this.backend.stat(item.id);
        if (info.size === 0) {
            return;
        }
        const last = Math.floor((info.size - 1) / this.chunkSize);
        // The beginning and the end hold what a player reads first.
        const wanted = new Set([0, last]);
        if (item.fraction && item.fraction > 0 && item.fraction < 1) {
            const resume = Math.floor((info.size * item.fraction) / this.chunkSize);
            wanted.add(Math.max(0, resume - 1)).add(resume).add(Math.min(last, resume + 1));
        }
        for (const index of wanted) {
            const key = `${item.id}\n${info.revision}\n${index}`;
            if (this.cache.has(key) || disk?.has(key)) {
                disk?.touch(key);
                continue;
            }
            if (!important && disk && !disk.hasRoomForPinned(this.chunkSize)) {
                this.backgroundWarm = [];
                return;
            }
            await this.chunk(item.id, info, index, false);
        }
    }

    private async slice(
        id: string,
        info: FileInfo,
        position: number,
        end: number,
        urgent: boolean,
        signal: AbortSignal,
    ): Promise<Uint8Array> {
        const index = Math.floor(position / this.chunkSize);
        const wanted = this.chunk(id, info, index, urgent, signal);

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

    private chunk(id: string, info: FileInfo, index: number, urgent: boolean, signal?: AbortSignal): Promise<Uint8Array> {
        const key = `${id}\n${info.revision}\n${index}`;

        const cached = this.cache.get(key);
        if (cached) {
            this.used = Date.now();
            this.cache.delete(key);
            this.cache.set(key, cached);
            this.traffic.fromCache += signal ? cached.length : 0;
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
                    this.traffic.fromProton += data.length;
                    this.store(key, data);
                    resolve(data);
                    const edge = index === 0 || index === Math.floor((info.size - 1) / this.chunkSize);
                    await this.options.disk?.put(key, data, edge);
                } catch (error) {
                    reject(error);
                } finally {
                    this.pending.delete(key);
                }
            },
        };
        promise.catch(() => {});
        this.pending.set(key, { promise, job });

        const enqueue = () => {
            this.queue.push(job);
            this.schedule();
        };
        const disk = this.options.disk;
        if (disk?.has(key)) {
            // Reading from disk needs no download slot.
            void disk.get(key, length).then((data) => {
                if (!data) {
                    return enqueue();
                }
                this.traffic.fromCache += signal ? data.length : 0;
                this.store(key, data);
                this.pending.delete(key);
                resolve(data);
            });
        } else {
            enqueue();
        }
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
        this.used = Date.now();
        this.armIdle(this.options.idleMs ?? 0);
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
