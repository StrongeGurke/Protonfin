/**
 * Proton Drive backend. It reuses sign-in, session storage, caches and event handling of the official
 * Proton Drive CLI and reads file content through the official Proton Drive SDK.
 *
 * This file is compiled inside a checkout of https://github.com/ProtonDriveApps/sdk (see build.sh).
 */
import { DriveEventType, type NodeEntity, NodeType } from '@protontech/drive-sdk';

import { getName, PathType } from '../cli';
import { init } from '../init';
import { type Backend, BadRequestError, type Entry, type FileInfo, type LoginState, NotFoundError } from './backend';
import { ChangeFilter } from './changeFilter';
import { ReaderPool } from './pool';

declare const APP_VERSION: string;
declare const SDK_VERSION: string;

type Session = Awaited<ReturnType<typeof init>>;

interface Reader {
    stream: {
        seek(position: number): Promise<void>;
        read(length: number): Promise<{ value: Uint8Array }>;
    };
    close(): void;
}

export class ProtonBackend implements Backend {
    private login: LoginState = { state: 'idle', url: null, message: null };
    private watch: { dispose(): void } | null = null;
    private changed = 0;
    private readonly filter = new ChangeFilter();

    // The SDK allows five downloads at a time, and every idle reader keeps one of them.
    private readonly readers = new ReaderPool<Reader>(5);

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
        const backend = new ProtonBackend(session);
        void backend.follow();
        return backend;
    }

    changes() {
        return { watching: this.watch !== null, count: this.changed };
    }

    /** Listens to the events of the own volume, in addition to the CLI that keeps the caches current. */
    private async follow() {
        if (this.watch || !this.session.auth.isLoggedIn()) {
            return;
        }
        try {
            const root = await this.session.sdk.getMyFilesRootFolder();
            this.watch = await this.session.sdk.subscribeToTreeEvents(root.treeEventScopeId, async (event) => {
                // A fast forward only records where to continue from.
                if (event.type === DriveEventType.FastForward) {
                    return;
                }
                const node = 'nodeUid' in event ? event : null;
                if (!node || this.filter.concerns(node.nodeUid, node.parentNodeUid)) {
                    this.changed++;
                }
            });
        } catch (error) {
            console.error(`Following changes failed: ${error instanceof Error ? error.message : error}`);
            setTimeout(() => void this.follow(), 5 * 60 * 1000).unref();
        }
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
                await this.follow();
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
        this.readers.clear();
        this.watch?.dispose();
        this.watch = null;
        this.filter.clear();
        await this.session.auth.logout();
        await this.session.clearCaches();
        this.login = { state: 'idle', url: null, message: null };
    }

    async list(target: { path: string } | { id: string }, follow = false): Promise<Entry[]> {
        const folder =
            'id' in target
                ? target.id
                : await this.session.paths.getNode(target.path, [PathType.MyFiles, PathType.Devices, PathType.SharedWithMe]);
        if (follow) {
            this.filter.follow(typeof folder === 'string' ? folder : folder.uid);
        }
        const entries: Entry[] = [];
        for await (const node of this.session.sdk.iterateFolderChildren(folder)) {
            const entry = toEntry(node);
            if (entry) {
                if (follow) {
                    this.filter.contains(entry.id);
                }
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
        const { revision } = await this.stat(id);
        const reader = await this.readers.acquire(revision, () => this.openReader(id));
        let ok = false;
        try {
            await reader.value.stream.seek(offset);
            const { value } = await reader.value.stream.read(length);
            ok = true;
            return value;
        } finally {
            this.readers.release(reader, ok);
        }
    }

    /** Opening costs extra requests and key decryption, so readers are kept for the following blocks. */
    private async openReader(id: string): Promise<Reader> {
        // Aborting the signal returns the SDK's download slot, also when reading failed.
        const abort = new AbortController();
        const downloader = await this.session.sdk.getFileDownloader(id, abort.signal);
        try {
            return { stream: downloader.getSeekableStream(), close: () => abort.abort() };
        } catch (error) {
            // Very old uploads have no block sizes. Starting an aborted download frees the slot.
            abort.abort();
            await downloader.downloadToStream(new WritableStream()).completion().catch(() => {});
            throw new BadRequestError(
                `This file cannot be streamed, upload it again: ${error instanceof Error ? error.message : error}`,
            );
        }
    }

    /** Only called while no block is being read. */
    idle() {
        this.readers.clear();
    }

    async dispose() {
        this.readers.clear();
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
