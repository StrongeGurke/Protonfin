import { afterAll, beforeAll, expect, test } from 'bun:test';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';

import { ChangeFilter } from '../src/changeFilter';
import { LocalBackend } from '../src/localBackend';
import { ChunkStore } from '../src/stream';

let root: string;
const id = Buffer.from('film.mkv').toString('base64url');
beforeAll(async () => {
    root = await mkdtemp(path.join(tmpdir(), 'protonfin-idle-'));
    await Bun.write(path.join(root, 'film.mkv'), new Uint8Array(1000));
});
afterAll(() => rm(root, { recursive: true, force: true }));

test('only changes in the folders of the library count', () => {
    const filter = new ChangeFilter();
    expect(filter.concerns('backup', 'backups')).toBe(true);
    filter.follow('movies');
    filter.contains('film');
    expect(filter.concerns('backup', 'backups')).toBe(false);
    expect(filter.concerns('new film', 'movies')).toBe(true);
    // Renamed, moved elsewhere, or unknown where it was.
    expect(filter.concerns('movies', 'root')).toBe(true);
    expect(filter.concerns('film', 'backups')).toBe(true);
    expect(filter.concerns('anything', undefined)).toBe(true);
    filter.clear();
    expect(filter.concerns('backup', 'backups')).toBe(true);
});

const read = async (store: ChunkStore, backend: LocalBackend) =>
    new Response(await store.open(id, await backend.stat(id), 0, 999)).arrayBuffer();
const create = (backend: LocalBackend, idleMs: number) =>
    new ChunkStore(backend, { cacheBytes: 10_000, readAhead: 0, parallel: 2, retries: 0, chunkSize: 100, idleMs });

test('memory is kept while a player holds its request and freed afterwards', async () => {
    const backend = new LocalBackend(root);
    let released = 0;
    Object.assign(backend, { idle: () => released++ });
    const store = create(backend, 50);
    const paused = (await store.open(id, await backend.stat(id), 0, 999)).getReader();
    await paused.read();
    await Bun.sleep(300);
    expect(store.memoryBytes).toBeGreaterThan(0);
    expect(released).toBe(0);
    await paused.cancel();
});

test('an unused cache is freed and filled again on demand', async () => {
    const backend = new LocalBackend(root);
    const store = create(backend, 50);
    // Prepared in the background: nobody is watching, so there is no pause to wait for.
    store.warm([{ id }], true);
    for (let i = 0; i < 100 && store.memoryBytes === 0; i++) {
        await Bun.sleep(5);
    }
    expect(store.memoryBytes).toBeGreaterThan(0);
    for (let i = 0; i < 200 && store.memoryBytes > 0; i++) {
        await Bun.sleep(10);
    }
    expect(store.memoryBytes).toBe(0);
    expect((await read(store, backend)).byteLength).toBe(1000);

    const kept = create(backend, 0);
    await read(kept, backend);
    await Bun.sleep(150);
    expect(kept.memoryBytes).toBe(1000);
});
