import { expect, test } from 'bun:test';

import { ReaderPool } from '../src/pool';

function counter() {
    const state = { opened: 0, closed: 0 };
    const open = async () => {
        state.opened++;
        return { close: () => void state.closed++ };
    };
    return { state, open };
}

test('reuses the reader of a file', async () => {
    const { state, open } = counter();
    const pool = new ReaderPool<{ close(): void }>(2);
    pool.release(await pool.acquire('a', open), true);
    pool.release(await pool.acquire('a', open), true);
    expect(state).toEqual({ opened: 1, closed: 0 });
});

test('closes the longest idle reader when full', async () => {
    const { state, open } = counter();
    const pool = new ReaderPool<{ close(): void }>(2);
    pool.release(await pool.acquire('a', open), true);
    pool.release(await pool.acquire('b', open), true);
    pool.release(await pool.acquire('c', open), true);
    expect(state).toEqual({ opened: 3, closed: 1 });
});

test('never opens more than its size and serves waiting reads', async () => {
    const { state, open } = counter();
    const pool = new ReaderPool<{ close(): void }>(2);
    await Promise.all(
        Array.from({ length: 12 }, async (_, i) => {
            const reader = await pool.acquire(`file${i % 4}`, open);
            expect(state.opened - state.closed).toBeLessThanOrEqual(2);
            await Bun.sleep(1);
            pool.release(reader, true);
        }),
    );
});

test('drops a failed reader and frees its place when opening fails', async () => {
    const { state, open } = counter();
    const pool = new ReaderPool<{ close(): void }>(1);
    pool.release(await pool.acquire('a', open), false);
    expect(state.closed).toBe(1);
    await expect(pool.acquire('a', async () => Promise.reject(new Error('no')))).rejects.toThrow('no');
    pool.release(await pool.acquire('a', open), true);
    expect(state.opened).toBe(2);
});
