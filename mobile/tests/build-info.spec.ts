import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The EAS project a push token is asked for. app.json's extra is where
 * `eas init` puts it; a build EAS made also carries it in its own config.
 * Either will do, and neither is no project at all.
 */

const config = vi.hoisted(() => ({
  expoConfig: { version: '1.0.0', extra: {} as Record<string, unknown> },
  easConfig: null as { projectId?: string } | null,
}));

vi.mock('expo-constants', () => ({ default: config }));
vi.mock('react-native', () => ({ Platform: { OS: 'android' } }));

beforeEach(() => {
  vi.resetModules();
  config.expoConfig.extra = {};
  config.easConfig = null;
});

describe('the EAS project of this build', () => {
  it('is the one in app.json', async () => {
    config.expoConfig.extra = { eas: { projectId: 'from-app-json' } };

    const { pushProjectId } = await import('@/lib/build-info');

    expect(pushProjectId()).toBe('from-app-json');
  });

  it('is the one EAS built in, where app.json has none', async () => {
    config.easConfig = { projectId: 'from-eas' };

    const { pushProjectId } = await import('@/lib/build-info');

    expect(pushProjectId()).toBe('from-eas');
  });

  it('is none where neither has one, or only an empty one', async () => {
    config.expoConfig.extra = { eas: { projectId: '' } };

    const { pushProjectId } = await import('@/lib/build-info');

    expect(pushProjectId()).toBeNull();
  });

  it('names the build in every request as the stores number it', async () => {
    const { CLIENT } = await import('@/lib/build-info');

    expect(CLIENT).toBe('mobile/1.0.0+1 (android)');
  });
});
