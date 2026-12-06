/**
 * expo-crypto, for the test runner: the same calls, answered by node's own
 * generator rather than the native module a node process cannot load.
 */
import { randomBytes, randomUUID as nodeRandomUUID } from 'node:crypto';

export const getRandomBytes = (count: number): Uint8Array => new Uint8Array(randomBytes(count));
export const randomUUID = (): string => nodeRandomUUID();
