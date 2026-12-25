export interface Entry {
    id: string;
    name: string;
    type: 'folder' | 'file';
    size: number | null;
    modified: string | null;
}

export interface FileInfo {
    name: string;
    size: number;
    /** Changes whenever the content changes. Used as cache key and ETag. */
    revision: string;
}

export interface LoginState {
    state: 'idle' | 'waiting' | 'succeeded' | 'failed';
    url: string | null;
    message: string | null;
}

export class NotFoundError extends Error {}
export class BadRequestError extends Error {}

/** Tells whether something changed in the Drive since the bridge started. */
export interface Changes {
    /** False while changes cannot be followed, then only regular full updates find them. */
    watching: boolean;
    count: number;
}

export interface Backend {
    changes(): Changes;
    signedIn(): boolean;
    startLogin(): Promise<LoginState>;
    loginState(): LoginState;
    logout(): Promise<void>;
    /**
     * Lists a folder, addressed either by Drive path or by the id of a folder returned earlier. Changes
     * are only counted in folders that were listed with `follow`, once there is one.
     */
    list(target: { path: string } | { id: string }, follow?: boolean): Promise<Entry[]>;
    /** Nobody is watching: give back what is only kept to be faster. */
    idle?(): void;
    stat(id: string): Promise<FileInfo>;
    read(id: string, offset: number, length: number): Promise<Uint8Array>;
    dispose(): Promise<void>;
}
