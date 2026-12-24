import { createHash } from 'node:crypto';
import { mkdirSync, readdirSync, rmSync, statSync } from 'node:fs';
import { readFile, rename, statfs, utimes, writeFile } from 'node:fs/promises';
import path from 'node:path';

/** Share of the cache that the first and last blocks of files may use, so that playback keeps room. */
const PINNED_SHARE = 0.7;

interface Item {
    size: number;
    used: number;
    pinned: boolean;
}

export interface DiskCacheOptions {
    directory: string;
    maxBytes: number;
    /** Nothing is written once the disk has less free space than this. */
    minFreeBytes: number;
}

/**
 * Blocks kept on disk across restarts. The first and last block of a file ("pinned") decide how fast
 * playback starts, so they outlive the blocks of the middle. Names are hashes, the folder is private.
 */
export class DiskCache {
    private readonly items = new Map<string, Item>();
    private total = 0;
    private pinnedTotal = 0;

    constructor(private readonly options: DiskCacheOptions) {
        mkdirSync(options.directory, { recursive: true, mode: 0o700 });
        for (const file of readdirSync(options.directory)) {
            const full = path.join(options.directory, file);
            const match = /^([0-9a-f]{64})\.(p|c)$/.exec(file);
            if (!match) {
                if (file.endsWith('.tmp')) {
                    rmSync(full, { force: true });
                }
                continue;
            }
            const info = statSync(full);
            this.add(match[1]!, { size: info.size, used: info.mtimeMs, pinned: match[2] === 'p' });
        }
        this.evict();
    }

    get usage() {
        return {
            bytes: this.total,
            pinnedBytes: this.pinnedTotal,
            maxBytes: this.options.maxBytes,
            blocks: this.items.size,
        };
    }

    /** False once the space for first and last blocks is used up. */
    hasRoomForPinned(bytes: number): boolean {
        return this.pinnedTotal + bytes <= this.options.maxBytes * PINNED_SHARE;
    }

    has(key: string): boolean {
        return this.items.has(hash(key));
    }

    /** Marks a block as still wanted, so that it is not the next one to be dropped. */
    touch(key: string): void {
        const name = hash(key);
        const item = this.items.get(name);
        if (item) {
            item.used = Date.now();
            const now = new Date(item.used);
            void utimes(this.file(name, item.pinned), now, now).catch(() => {});
        }
    }

    async get(key: string, length: number): Promise<Uint8Array | null> {
        const name = hash(key);
        const item = this.items.get(name);
        if (!item) {
            return null;
        }
        const file = this.file(name, item.pinned);
        try {
            const data = await readFile(file);
            if (data.length === length) {
                item.used = Date.now();
                const now = new Date(item.used);
                void utimes(file, now, now).catch(() => {});
                return new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
            }
        } catch {
            // Removed from outside: fetch again.
        }
        this.remove(name);
        return null;
    }

    async put(key: string, data: Uint8Array, pinned: boolean): Promise<void> {
        const name = hash(key);
        if (this.items.has(name) || data.length > this.options.maxBytes) {
            return;
        }
        const file = this.file(name, pinned);
        const temp = `${file}.${process.pid}.tmp`;
        try {
            const disk = await statfs(this.options.directory);
            if (disk.bavail * disk.bsize - data.length < this.options.minFreeBytes) {
                return;
            }
            await writeFile(temp, data, { mode: 0o600 });
            await rename(temp, file);
            if (!this.items.has(name)) {
                this.add(name, { size: data.length, used: Date.now(), pinned });
                this.evict(name);
            }
        } catch (error) {
            rmSync(temp, { force: true });
            console.error(`Disk cache: ${error instanceof Error ? error.message : error}`);
        }
    }

    clear(): void {
        for (const name of [...this.items.keys()]) {
            this.remove(name);
        }
    }

    private file(name: string, pinned: boolean): string {
        return path.join(this.options.directory, `${name}.${pinned ? 'p' : 'c'}`);
    }

    private add(name: string, item: Item): void {
        this.items.set(name, item);
        this.total += item.size;
        this.pinnedTotal += item.pinned ? item.size : 0;
    }

    private remove(name: string): void {
        const item = this.items.get(name);
        if (!item) {
            return;
        }
        this.items.delete(name);
        this.total -= item.size;
        this.pinnedTotal -= item.pinned ? item.size : 0;
        rmSync(this.file(name, item.pinned), { force: true });
    }

    private evict(keep?: string): void {
        if (this.total <= this.options.maxBytes) {
            return;
        }
        const oldest = [...this.items].filter(([name]) => name !== keep).sort((a, b) => a[1].used - b[1].used);
        const overPinned = () => this.pinnedTotal > this.options.maxBytes * PINNED_SHARE;
        // Pinned blocks only give way while they use more than their share, unless nothing else is left.
        for (const pass of [(item: Item) => (item.pinned ? overPinned() : true), () => true]) {
            for (const [name, item] of oldest) {
                if (this.total <= this.options.maxBytes) {
                    return;
                }
                if (this.items.has(name) && pass(item)) {
                    this.remove(name);
                }
            }
        }
    }
}

function hash(key: string): string {
    return createHash('sha256').update(key).digest('hex');
}
