import { afterAll, beforeAll, describe, expect, test } from 'bun:test';
import { mkdtemp, mkdir, readdir, rm, stat } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';

import { DiskCache } from '../src/diskCache';
import { LocalBackend } from '../src/localBackend';
import { ChunkStore } from '../src/stream';

const data = new Uint8Array(1000).map((_, i) => (i * 13) % 241);
let root: string;
let backend: LocalBackend;
let id: string;

beforeAll(async () => {
    root = await mkdtemp(path.join(tmpdir(), 'protonfin-disk-'));
    await mkdir(path.join(root, 'media'));
    await Bun.write(path.join(root, 'media', 'film.mkv'), data);
    backend = new LocalBackend(path.join(root, 'media'));
    id = Buffer.from('film.mkv').toString('base64url');
});

afterAll(() => rm(root, { recursive: true, force: true }));

const open = (directory: string, maxBytes = 10_000) => new DiskCache({ directory, maxBytes, minFreeBytes: 0 });
const store = (disk: DiskCache | null) =>
    new ChunkStore(backend, { cacheBytes: 10_000, readAhead: 0, parallel: 3, retries: 0, chunkSize: 100, disk });
const read = async (chunks: ChunkStore, start: number, end: number) => {
    const info = await backend.stat(id);
    return new Uint8Array(await new Response(await chunks.open(id, info, start, end)).arrayBuffer());
};
const until = async (check: () => boolean) => {
    for (let i = 0; i < 200 && !check(); i++) {
        await Bun.sleep(10);
    }
    expect(check()).toBe(true);
};

describe('disk cache', () => {
    test('survives a restart without asking Proton again', async () => {
        const directory = path.join(root, 'restart');
        const first = open(directory);
        await read(store(first), 0, 999);
        await until(() => first.usage.blocks === 10);

        const before = backend.reads;
        const again = store(open(directory));
        expect(await read(again, 0, 999)).toEqual(data);
        expect(backend.reads).toBe(before);
        expect(again.traffic.fromProton).toBe(0);
        expect(again.traffic.fromCache).toBe(1000);
    });

    test('files are private and do not show names', async () => {
        const directory = path.join(root, 'private');
        const disk = open(directory);
        await disk.put('secret name', new Uint8Array(10), false);
        const [file] = await readdir(directory);
        expect(file).toMatch(/^[0-9a-f]{64}\.c$/);
        expect((await stat(path.join(directory, file!))).mode & 0o777).toBe(0o600);
    });

    test('keeps first and last blocks longer than the middle', async () => {
        const disk = open(path.join(root, 'evict'), 500);
        await disk.put('head', new Uint8Array(100), true);
        for (let i = 0; i < 10; i++) {
            await disk.put(`middle ${i}`, new Uint8Array(100), false);
        }
        expect(disk.usage.bytes).toBe(500);
        expect(await disk.get('head', 100)).not.toBeNull();
        expect(await disk.get('middle 0', 100)).toBeNull();
        expect(await disk.get('middle 9', 100)).not.toBeNull();
    });

    test('pinned blocks leave room for playback', async () => {
        const disk = open(path.join(root, 'share'), 1000);
        for (let i = 0; i < 12; i++) {
            await disk.put(`head ${i}`, new Uint8Array(100), true);
        }
        await disk.put('playing', new Uint8Array(100), false);
        expect(disk.has('playing')).toBe(true);
        expect(disk.usage.pinnedBytes).toBeLessThanOrEqual(900);
        expect(disk.hasRoomForPinned(100)).toBe(false);
    });

    test('switching the cache off removes what was stored', async () => {
        const directory = path.join(root, 'off');
        await open(directory).put('block', new Uint8Array(100), true);
        await Bun.write(path.join(directory, 'unrelated.txt'), 'stays');
        open(directory, 0);
        expect(await readdir(directory)).toEqual(['unrelated.txt']);
    });

    test('drops a damaged block', async () => {
        const disk = open(path.join(root, 'damaged'));
        await disk.put('block', new Uint8Array(100), false);
        expect(await disk.get('block', 99)).toBeNull();
        expect(disk.has('block')).toBe(false);
    });
});

describe('warming', () => {
    test('prepares the beginning, the end and the resume point', async () => {
        const disk = open(path.join(root, 'warm'));
        const chunks = store(disk);
        chunks.warm([{ id, fraction: 0.55 }], false);
        await until(() => chunks.warmState.done === 1);
        // Blocks 0 and 9, and 4 to 6 around the resume point.
        await until(() => disk.usage.blocks === 5);

        const before = backend.reads;
        expect(await read(chunks, 0, 99)).toEqual(data.subarray(0, 100));
        expect(backend.reads).toBe(before);
    });

    test('a file that is gone does not stop the list', async () => {
        const chunks = store(open(path.join(root, 'gone')));
        chunks.warm([{ id: Buffer.from('missing.mkv').toString('base64url') }, { id }], false);
        await until(() => chunks.warmState.done === 1 && chunks.warmState.pending === 0);
    });

    test('without a disk only urgent items are loaded', async () => {
        const chunks = store(null);
        const before = backend.reads;
        chunks.warm([{ id }], false);
        await until(() => chunks.warmState.done === 1);
        expect(backend.reads).toBe(before);
        chunks.warm([{ id }], true);
        await until(() => backend.reads === before + 2);
    });
});

describe('activity', () => {
    test('shows what is being streamed', async () => {
        const chunks = store(null);
        await read(chunks, 100, 399);
        const [playing] = chunks.active();
        expect(playing).toMatchObject({ name: 'film.mkv', size: 1000, position: 400 });
        expect(chunks.traffic.served).toBe(300);
    });
});
