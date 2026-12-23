/** Entry point of the test build: the real server in front of a local folder. */
import { LocalBackend } from './localBackend';
import { serve } from './serve';

await serve(
    async () => new LocalBackend(process.env.PROTONFIN_TEST_ROOT!, process.env.PROTONFIN_TEST_SIGNED_OUT !== '1'),
    '0.0.0-test',
);
