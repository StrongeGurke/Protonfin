import { ProtonBackend } from './protonBackend';
import { serve } from './serve';

declare const APP_VERSION: string;
declare const SDK_VERSION: string;

// Session files must only be readable by the user that runs the bridge.
process.umask(0o077);

const version = APP_VERSION.slice(APP_VERSION.indexOf('@') + 1);

if (process.argv[2] === 'version') {
    console.log(`protonfin-bridge ${version} (${SDK_VERSION})`);
    process.exit(0);
}

await serve(() => ProtonBackend.create(), version);
