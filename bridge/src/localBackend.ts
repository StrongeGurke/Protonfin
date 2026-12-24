/** Test backend that serves a local folder. It is not part of release builds. */
import { watch } from 'node:fs';
import { readdir, stat } from 'node:fs/promises';
import path from 'node:path';

import { type Backend, type Entry, type FileInfo, type LoginState, NotFoundError } from './backend';

export class LocalBackend implements Backend {
    private signed: boolean;
    private login: LoginState = { state: 'idle', url: null, message: null };
    reads = 0;

    constructor(
        private readonly root: string,
        signedIn = true,
    ) {
        this.signed = signedIn;
        try {
            watch(root, { recursive: true }, () => this.changed++).unref();
            this.watching = true;
        } catch {
            this.watching = false;
        }
    }

    private changed = 0;
    private watching: boolean;

    changes() {
        return { watching: this.watching, count: this.changed };
    }

    signedIn() {
        return this.signed;
    }

    async startLogin() {
        this.login = { state: 'waiting', url: 'https://account.proton.me/test-sign-in', message: null };
        setTimeout(() => {
            this.signed = true;
            this.login = { state: 'succeeded', url: null, message: 'Signed in.' };
        }, 1000);
        return this.login;
    }

    loginState() {
        return this.login;
    }

    async logout() {
        this.signed = false;
    }

    async list(target: { path: string } | { id: string }): Promise<Entry[]> {
        const relative = 'id' in target ? this.decode(target.id) : target.path.replace(/^\/my-files\/?/, '');
        const directory = this.resolve(relative);
        const names = await readdir(directory).catch(() => {
            throw new NotFoundError('Folder not found');
        });
        return Promise.all(
            names.sort().map(async (name) => {
                const info = await stat(path.join(directory, name));
                return {
                    id: Buffer.from(path.posix.join(relative, name)).toString('base64url'),
                    name,
                    type: info.isDirectory() ? ('folder' as const) : ('file' as const),
                    size: info.isDirectory() ? null : info.size,
                    modified: info.mtime.toISOString(),
                };
            }),
        );
    }

    async stat(id: string): Promise<FileInfo> {
        const file = this.resolve(this.decode(id));
        const info = await stat(file).catch(() => null);
        if (!info?.isFile()) {
            throw new NotFoundError('File not found');
        }
        return { name: path.basename(file), size: info.size, revision: `${info.size}-${info.mtimeMs}` };
    }

    async read(id: string, offset: number, length: number) {
        this.reads++;
        const file = this.resolve(this.decode(id));
        return new Uint8Array(await Bun.file(file).slice(offset, offset + length).arrayBuffer());
    }

    async dispose() {}

    private decode(id: string) {
        return Buffer.from(id, 'base64url').toString();
    }

    private resolve(relative: string) {
        const full = path.resolve(this.root, relative);
        if (full !== path.resolve(this.root) && !full.startsWith(path.resolve(this.root) + path.sep)) {
            throw new NotFoundError('Outside of the test folder');
        }
        return full;
    }
}
