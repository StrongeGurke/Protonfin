import { afterAll, beforeAll, describe, expect, test } from 'bun:test';
import { mkdtemp, mkdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';

import { LocalBackend } from '../src/localBackend';
import { parseRange, sign, startServer } from '../src/server';

const TOKEN = 't'.repeat(32);
const KEY = 'k'.repeat(32);
const data = new Uint8Array(1000).map((_, i) => (i * 7) % 251);

let root: string;
let backend: LocalBackend;
let server: ReturnType<typeof startServer>;
let base: string;
let id: string;

beforeAll(async () => {
    root = await mkdtemp(path.join(tmpdir(), 'protonfin-'));
    await mkdir(path.join(root, 'Movies'));
    await Bun.write(path.join(root, 'Movies', 'film.mkv'), data);
    backend = new LocalBackend(root);
    server = startServer(backend, {
        version: 'test', hostname: '127.0.0.1', port: 0, token: TOKEN, streamKey: KEY,
        cacheBytes: 300, readAhead: 3, parallel: 3, retries: 0, chunkSize: 64,
    });
    base = `http://127.0.0.1:${server.port}`;
    id = Buffer.from('Movies/film.mkv').toString('base64url');
});

afterAll(async () => {
    await server.stop(true);
    await rm(root, { recursive: true, force: true });
});

const link = (fileId = id, signature = sign(KEY, fileId)) => `${base}/s/${signature}/${fileId}/film.mkv`;
const bytes = async (response: Response) => new Uint8Array(await response.arrayBuffer());

describe('ranges', () => {
    test('parsing', () => {
        expect(parseRange(null, 10)).toBeNull();
        expect(parseRange('bytes=2-', 10)).toEqual([2, 9]);
        expect(parseRange('bytes=-3', 10)).toEqual([7, 9]);
        expect(parseRange('bytes=0-99', 10)).toEqual([0, 9]);
        expect(parseRange('bytes=10-', 10)).toBe('invalid');
    });

    test('whole file is identical, also when larger than the cache', async () => {
        const response = await fetch(link());
        expect(response.status).toBe(200);
        expect(await bytes(response)).toEqual(data);
    });

    test.each([['bytes=0-0', 0, 0], ['bytes=63-64', 63, 64], ['bytes=100-700', 100, 700], ['bytes=990-', 990, 999]])(
        '%s',
        async (range, start, end) => {
            const response = await fetch(link(), { headers: { range } });
            expect(response.status).toBe(206);
            expect(response.headers.get('content-range')).toBe(`bytes ${start}-${end}/1000`);
            expect(await bytes(response)).toEqual(data.slice(start, end + 1));
        },
    );

    test('unsatisfiable and HEAD', async () => {
        expect((await fetch(link(), { headers: { range: 'bytes=5000-' } })).status).toBe(416);
        const head = await fetch(link(), { method: 'HEAD' });
        expect(head.headers.get('content-length')).toBe('1000');
        expect(head.headers.get('accept-ranges')).toBe('bytes');
    });

    test('many seeks at once and a dropped connection', async () => {
        const controller = new AbortController();
        const dropped = await fetch(link(), { signal: controller.signal });
        controller.abort();
        await dropped.arrayBuffer().catch(() => {});
        const starts = Array.from({ length: 40 }, (_, i) => (i * 137) % 900);
        await Promise.all(
            starts.map(async (start) => {
                const response = await fetch(link(), { headers: { range: `bytes=${start}-${start + 99}` } });
                expect(await bytes(response)).toEqual(data.slice(start, start + 100));
            }),
        );
    });
});

describe('background reads', () => {
    test('the plugin reading an index is not shown as somebody watching', async () => {
        const auth = { authorization: `Bearer ${TOKEN}` };
        await Bun.write(path.join(root, 'indexed.mkv'), data);
        const other = Buffer.from('indexed.mkv').toString('base64url');
        const names = async () => {
            const stats = await (await fetch(`${base}/stats`, { headers: auth })).json();
            return stats.streams.map((stream: { name: string }) => stream.name);
        };
        const headers = { range: 'bytes=10-200', 'x-protonfin-background': '1' };
        expect(await bytes(await fetch(link(other), { headers }))).toEqual(data.slice(10, 201));
        expect(await names()).not.toContain('indexed.mkv');
        await bytes(await fetch(link(other)));
        expect(await names()).toContain('indexed.mkv');
    });
});

describe('access', () => {
    test('a wrong signature is refused', async () => {
        expect((await fetch(link(id, sign(KEY, 'other')))).status).toBe(403);
    });

    test('control requests need the token', async () => {
        expect((await fetch(`${base}/status`)).status).toBe(401);
        const auth = { authorization: `Bearer ${TOKEN}` };
        expect((await fetch(`${base}/status`, { headers: auth })).status).toBe(200);
        const list = await (await fetch(`${base}/list?path=/my-files/Movies`, { headers: auth })).json();
        expect(list).toMatchObject([{ id, name: 'film.mkv', type: 'file', size: 1000 }]);
    });

    test('unknown files', async () => {
        const missing = Buffer.from('Movies/none.mkv').toString('base64url');
        expect((await fetch(link(missing))).status).toBe(404);
    });
});
