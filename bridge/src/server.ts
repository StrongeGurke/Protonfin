import { createHmac, timingSafeEqual } from 'node:crypto';

import { type Backend, BadRequestError, NotFoundError } from './backend';
import { ChunkStore, type StreamOptions, type WarmItem } from './stream';

export interface ServerOptions extends StreamOptions {
    version: string;
    hostname: string;
    port: number;
    /** Required for every control request. */
    token: string;
    /** Signs stream links. A link only ever grants access to the one file it was made for. */
    streamKey: string;
}

export function sign(streamKey: string, id: string): string {
    return createHmac('sha256', streamKey).update(id).digest('base64url').slice(0, 32);
}

function same(a: string, b: string): boolean {
    const left = Buffer.from(a);
    const right = Buffer.from(b);
    return left.length === right.length && timingSafeEqual(left, right);
}

const CONTENT_TYPES: Record<string, string> = {
    mkv: 'video/x-matroska',
    mp4: 'video/mp4',
    m4v: 'video/mp4',
    webm: 'video/webm',
    avi: 'video/x-msvideo',
    mov: 'video/quicktime',
    ts: 'video/mp2t',
    m2ts: 'video/mp2t',
    mpg: 'video/mpeg',
    mpeg: 'video/mpeg',
    wmv: 'video/x-ms-wmv',
    mp3: 'audio/mpeg',
    flac: 'audio/flac',
    m4a: 'audio/mp4',
    m4b: 'audio/mp4',
    ogg: 'audio/ogg',
    opus: 'audio/ogg',
    aac: 'audio/aac',
    wav: 'audio/wav',
    jpg: 'image/jpeg',
    jpeg: 'image/jpeg',
    png: 'image/png',
    webp: 'image/webp',
    srt: 'application/x-subrip',
    vtt: 'text/vtt',
};

/** Returns the inclusive range, null for the whole file, or 'invalid' if it cannot be satisfied. */
export function parseRange(header: string | null, size: number): [number, number] | null | 'invalid' {
    const match = header ? /^bytes=(\d*)-(\d*)$/.exec(header.trim()) : null;
    if (!match || (match[1] === '' && match[2] === '')) {
        return null;
    }
    if (match[1] === '') {
        const suffix = Number(match[2]);
        return suffix > 0 && size > 0 ? [Math.max(0, size - suffix), size - 1] : 'invalid';
    }
    const start = Number(match[1]);
    const end = match[2] === '' ? size - 1 : Math.min(Number(match[2]), size - 1);
    return start < size && start <= end ? [start, end] : 'invalid';
}

export function startServer(backend: Backend, options: ServerOptions) {
    const store = new ChunkStore(backend, options);

    async function stream(request: Request, signature: string, id: string): Promise<Response> {
        if (!same(signature, sign(options.streamKey, id))) {
            return new Response('Forbidden', { status: 403 });
        }
        if (!backend.signedIn()) {
            return new Response('Not signed in to Proton', { status: 503 });
        }

        const info = await backend.stat(id);
        const extension = info.name.slice(info.name.lastIndexOf('.') + 1).toLowerCase();
        const headers = new Headers({
            'Accept-Ranges': 'bytes',
            'Content-Type': CONTENT_TYPES[extension] ?? 'application/octet-stream',
            ETag: `"${info.revision.replace(/[^\w.~=-]/g, '_')}"`,
            'Cache-Control': 'private, no-store',
        });

        const range = parseRange(request.headers.get('range'), info.size);
        if (range === 'invalid') {
            headers.set('Content-Range', `bytes */${info.size}`);
            return new Response(null, { status: 416, headers });
        }
        const [start, end] = range ?? [0, info.size - 1];
        if (range) {
            headers.set('Content-Range', `bytes ${start}-${end}/${info.size}`);
        }
        headers.set('Content-Length', String(info.size === 0 ? 0 : end - start + 1));
        const status = range ? 206 : 200;

        if (request.method === 'HEAD' || info.size === 0) {
            return new Response(null, { status, headers });
        }
        // The plugin reads the index of films itself. That is not somebody watching.
        const background = request.headers.has('x-protonfin-background');
        return new Response(await store.open(id, info, start, end, background), { status, headers });
    }

    async function control(request: Request, url: URL): Promise<Response> {
        if (!same(request.headers.get('authorization') ?? '', `Bearer ${options.token}`)) {
            return Response.json({ error: 'Unauthorized' }, { status: 401 });
        }

        const route = `${request.method} ${url.pathname}`;
        switch (route) {
            case 'GET /status':
                return Response.json({
                    version: options.version,
                    signedIn: backend.signedIn(),
                    login: backend.loginState(),
                    changes: backend.changes(),
                });
            case 'GET /stats':
                return Response.json({
                    streams: store.active(),
                    traffic: store.traffic,
                    disk: options.disk?.usage ?? null,
                    warm: store.warmState,
                });
            case 'POST /warm': {
                const body = (await request.json().catch(() => null)) as { items?: unknown; urgent?: unknown } | null;
                if (!Array.isArray(body?.items) || body.items.length > 5000) {
                    throw new BadRequestError('items is required');
                }
                const items = body.items.filter(
                    (item): item is WarmItem => typeof (item as WarmItem | null)?.id === 'string',
                );
                store.warm(items, body.urgent === true);
                return Response.json({ queued: items.length });
            }
            case 'POST /auth/login':
                return Response.json(await backend.startLogin());
            case 'POST /auth/logout':
                await backend.logout();
                store.clear();
                return Response.json({ signedIn: false });
            case 'GET /list': {
                const id = url.searchParams.get('id');
                const path = url.searchParams.get('path');
                if (!id && !path) {
                    throw new BadRequestError('path or id is required');
                }
                if (!backend.signedIn()) {
                    return Response.json({ error: 'Not signed in to Proton' }, { status: 503 });
                }
                return Response.json(await backend.list(id ? { id } : { path: path! }, url.searchParams.has('follow')));
            }
            case 'POST /cache/clear':
                store.clear();
                return Response.json({});
            default:
                return Response.json({ error: 'Not found' }, { status: 404 });
        }
    }

    return Bun.serve({
        hostname: options.hostname,
        port: options.port,
        idleTimeout: 255,
        async fetch(request) {
            const url = new URL(request.url);
            try {
                const [, kind, signature, id] = url.pathname.split('/');
                if (kind === 's' && signature && id) {
                    if (request.method !== 'GET' && request.method !== 'HEAD') {
                        return new Response(null, { status: 405 });
                    }
                    return await stream(request, signature, decodeURIComponent(id));
                }
                return await control(request, url);
            } catch (error) {
                const status = error instanceof NotFoundError ? 404 : error instanceof BadRequestError ? 400 : 502;
                const message = error instanceof Error ? error.message : String(error);
                if (status === 502) {
                    console.error(`${request.method} failed: ${message}`);
                }
                return Response.json({ error: message }, { status });
            }
        },
    });
}
