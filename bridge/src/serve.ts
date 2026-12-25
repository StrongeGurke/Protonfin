import type { Backend } from './backend';
import { DiskCache } from './diskCache';
import { startServer } from './server';

function number(name: string, fallback: number, min: number, max: number): number {
    const value = Number(process.env[name] ?? fallback);
    return Number.isFinite(value) ? Math.min(max, Math.max(min, Math.floor(value))) : fallback;
}

function secret(name: string): string {
    const value = process.env[name] ?? '';
    if (value.length < 24) {
        throw new Error(`${name} must be set to a random value of at least 24 characters`);
    }
    return value;
}

/** Runs the server until the process is told to stop or the parent closes standard input. */
export async function serve(createBackend: () => Promise<Backend>, version: string): Promise<void> {
    const token = secret('PROTONFIN_TOKEN');
    const streamKey = secret('PROTONFIN_STREAM_KEY');
    const backend = await createBackend();
    const cacheDirectory = process.env.PROTONFIN_DISK_CACHE_DIR;
    const diskMb = number('PROTONFIN_DISK_CACHE_MB', 0, 0, 1024 * 1024);
    let disk: DiskCache | null = null;
    if (cacheDirectory) {
        try {
            // With a size of zero the constructor removes what an earlier setting left behind.
            const cache = new DiskCache({
                directory: cacheDirectory,
                maxBytes: diskMb * 1024 * 1024,
                minFreeBytes: 5 * 1024 * 1024 * 1024,
            });
            disk = diskMb > 0 ? cache : null;
        } catch (error) {
            console.error(`Disk cache is off: ${error instanceof Error ? error.message : error}`);
        }
    }
    const server = startServer(backend, {
        version,
        token,
        streamKey,
        hostname: process.env.PROTONFIN_HOST || '127.0.0.1',
        port: number('PROTONFIN_PORT', 8765, 0, 65535),
        cacheBytes: number('PROTONFIN_CACHE_MB', 256, 32, 4096) * 1024 * 1024,
        readAhead: number('PROTONFIN_READ_AHEAD', 8, 0, 32),
        parallel: number('PROTONFIN_PARALLEL', 5, 1, 5),
        retries: 2,
        idleMs: number('PROTONFIN_IDLE_MINUTES', 10, 0, 1440) * 60_000,
        disk,
    });
    console.log(`Protonfin bridge ${version} listening on ${server.hostname}:${server.port}`);

    let stopping = false;
    const stop = async () => {
        if (stopping) {
            return;
        }
        stopping = true;
        await server.stop(true);
        await backend.dispose();
        process.exit(0);
    };
    process.on('SIGINT', () => void stop());
    process.on('SIGTERM', () => void stop());
    if (process.env.PROTONFIN_EXIT_ON_STDIN_CLOSE === '1') {
        process.stdin.on('end', () => void stop());
        process.stdin.resume();
    }
}
