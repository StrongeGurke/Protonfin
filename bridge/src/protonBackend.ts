/**
 * Proton Drive backend. It reuses sign-in, session storage, caches and event handling of the official
 * Proton Drive CLI and reads file content through the official Proton Drive SDK.
 *
 * This file is compiled inside a checkout of https://github.com/ProtonDriveApps/sdk (see build.sh).
 */
import { type NodeEntity, NodeType } from '@protontech/drive-sdk';

import { getName, PathType } from '../cli';
import { init } from '../init';
import { type Backend, BadRequestError, type Entry, type FileInfo, type LoginState, NotFoundError } from './backend';

declare const APP_VERSION: string;
declare const SDK_VERSION: string;

type Session = Awaited<ReturnType<typeof init>>;

export class ProtonBackend implements Backend {
    private login: LoginState = { state: 'idle', url: null, message: null };

    private constructor(private readonly session: Session) {}

    static async create(): Promise<ProtonBackend> {
        const session = await init({
            appVersion: APP_VERSION,
            sdkVersion: SDK_VERSION,
            clientUidPrefix: 'protonfin',
            enablePersistedEvents: true,
            enableMetrics: false,
            flags: {},
        });
        return new ProtonBackend(session);
    }

    signedIn() {
        return this.session.auth.isLoggedIn();
    }

    loginState() {
        return this.login;
    }

    async startLogin(): Promise<LoginState> {
        if (this.login.state === 'waiting') {
            return this.login;
        }
        this.login = { state: 'waiting', url: null, message: null };
        const { promise: gotUrl, resolve } = Promise.withResolvers<void>();
        const signal = AbortSignal.timeout(10 * 60 * 1000);

        this.session.auth
            .authViaWeb((url) => {
                this.login = { state: 'waiting', url, message: null };
                resolve();
            }, signal)
            .then(async () => {
                await this.session.eventsManager.startSubscriptions();
                this.login = { state: 'succeeded', url: null, message: 'Signed in.' };
            })
            .catch((error: unknown) => {
                this.login = { state: 'failed', url: null, message: error instanceof Error ? error.message : 'Failed' };
            })
            .finally(resolve);

        await gotUrl;
        return this.login;
    }

    async logout() {
        await this.session.auth.logout();
        await this.session.clearCaches();
        this.login = { state: 'idle', url: null, message: null };
    }

    async list(target: { path: string } | { id: string }): Promise<Entry[]> {
        const folder =
            'id' in target
                ? target.id
                : await this.session.paths.getNode(target.path, [PathType.MyFiles, PathType.Devices, PathType.SharedWithMe]);
        const entries: Entry[] = [];
        for await (const node of this.session.sdk.iterateFolderChildren(folder)) {
            const entry = toEntry(node);
            if (entry) {
                entries.push(entry);
            }
        }
        return entries;
    }

    async stat(id: string): Promise<FileInfo> {
        const node = await this.session.sdk.getNode(id);
        const revision = node.activeRevision;
        if (node.trashTime || node.type === NodeType.Folder || !revision) {
            throw new NotFoundError('File not found');
        }
        if (revision.claimedSize === undefined) {
            throw new BadRequestError('This file has no recorded size and cannot be streamed');
        }
        return { name: getName(node), size: revision.claimedSize, revision: revision.uid };
    }

    async read(id: string, offset: number, length: number): Promise<Uint8Array> {
        // One downloader per block. Aborting its signal afterwards returns the SDK's download slot,
        // also when reading failed.
        const abort = new AbortController();
        const downloader = await this.session.sdk.getFileDownloader(id, abort.signal);
        let stream: ReturnType<typeof downloader.getSeekableStream>;
        try {
            stream = downloader.getSeekableStream();
        } catch (error) {
            // Very old uploads have no block sizes. Starting an aborted download frees the slot.
            abort.abort();
            await downloader.downloadToStream(new WritableStream()).completion().catch(() => {});
            throw new BadRequestError(
                `This file cannot be streamed, upload it again: ${error instanceof Error ? error.message : error}`,
            );
        }
        try {
            await stream.seek(offset);
            const { value } = await stream.read(length);
            return value;
        } finally {
            abort.abort();
        }
    }

    async dispose() {
        await this.session.dispose();
    }
}

function toEntry(node: NodeEntity): Entry | null {
    if (node.type !== NodeType.File && node.type !== NodeType.Folder) {
        return null;
    }
    const revision = node.activeRevision;
    return {
        id: node.uid,
        name: getName(node),
        type: node.type === NodeType.Folder ? 'folder' : 'file',
        size: revision?.claimedSize ?? null,
        modified: (revision?.claimedModificationTime ?? revision?.creationTime)?.toISOString() ?? null,
    };
}
