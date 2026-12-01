import { loadEnvFile } from 'node:process';

loadEnvFile(new URL('../monsterasp.env', import.meta.url));
await import('next/dist/bin/next');
