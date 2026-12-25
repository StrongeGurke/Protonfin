/**
 * Decides which events of a Drive concern the library. Drive reports every change of the account, also
 * backups and photos, and each one used to cause a full update.
 */
export class ChangeFilter {
    private readonly folders = new Set<string>();
    private readonly entries = new Set<string>();

    /** The library shows this folder. Call it before listing, so that nothing in between is missed. */
    follow(folder: string): void {
        this.folders.add(folder);
    }

    /** Seen inside a followed folder. Needed for things that are moved away or deleted. */
    contains(entry: string): void {
        this.entries.add(entry);
    }

    /** True in case of doubt: an update too many is better than a film that does not appear. */
    concerns(node: string, parent: string | undefined): boolean {
        return (
            this.folders.size === 0 ||
            parent === undefined ||
            this.folders.has(parent) ||
            this.folders.has(node) ||
            this.entries.has(node)
        );
    }

    clear(): void {
        this.folders.clear();
        this.entries.clear();
    }
}
