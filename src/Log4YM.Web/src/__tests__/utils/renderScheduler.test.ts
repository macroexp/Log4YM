import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createRenderScheduler } from '../../utils/renderScheduler';

describe('createRenderScheduler', () => {
  let clock = 0;
  const target = { pauseAnimation: vi.fn(), resumeAnimation: vi.fn() };
  const make = () => createRenderScheduler(target, { defaultWakeMs: 1000, now: () => clock });

  beforeEach(() => {
    vi.useFakeTimers();
    clock = 0;
    target.pauseAnimation.mockClear();
    target.resumeAnimation.mockClear();
  });
  afterEach(() => vi.useRealTimers());

  const advance = (ms: number) => {
    clock += ms;
    vi.advanceTimersByTime(ms);
  };

  it('pauses the loop once the wake window ends', () => {
    const s = make();
    s.wake();
    advance(999);
    expect(target.pauseAnimation).not.toHaveBeenCalled();
    expect(s.isAwake()).toBe(true);
    advance(1);
    expect(target.pauseAnimation).toHaveBeenCalledTimes(1);
    expect(s.isAwake()).toBe(false);
  });

  it('resumes a paused loop on wake, once', () => {
    const s = make();
    s.wake(10);
    advance(10);
    s.wake();
    s.wake();
    expect(target.resumeAnimation).toHaveBeenCalledTimes(1);
    expect(s.isAwake()).toBe(true);
  });

  it('extends the window on repeated wakes and never shortens it', () => {
    const s = make();
    s.wake(3000);
    advance(500);
    s.wake(100); // shorter than what is left: no change
    advance(2400);
    expect(target.pauseAnimation).not.toHaveBeenCalled();
    s.wake(1000); // 100ms left, now extended to 1000
    advance(999);
    expect(target.pauseAnimation).not.toHaveBeenCalled();
    advance(1);
    expect(target.pauseAnimation).toHaveBeenCalledTimes(1);
  });

  it('keeps a single timer however often it is woken', () => {
    const s = make();
    for (let i = 0; i < 100; i++) s.wake();
    expect(vi.getTimerCount()).toBe(1);
  });

  it('does nothing after dispose', () => {
    const s = make();
    s.wake();
    s.dispose();
    advance(5000);
    s.wake();
    expect(target.pauseAnimation).not.toHaveBeenCalled();
    expect(target.resumeAnimation).not.toHaveBeenCalled();
    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('onTextureLoaded', () => {
  it('notifies every listener on each load and keeps an existing handler', async () => {
    const { onTextureLoaded } = await import('../../utils/renderScheduler');
    const existing = vi.fn();
    const three = { DefaultLoadingManager: { onProgress: existing as ((u: string, l: number, t: number) => void) | undefined } };
    const a = vi.fn();
    const b = vi.fn();
    const stopA = onTextureLoaded(three, a);
    onTextureLoaded(three, b);

    three.DefaultLoadingManager.onProgress?.('tile.png', 1, 2);
    expect(existing).toHaveBeenCalledWith('tile.png', 1, 2);
    expect(a).toHaveBeenCalledTimes(1);
    expect(b).toHaveBeenCalledTimes(1);

    stopA();
    three.DefaultLoadingManager.onProgress?.('tile2.png', 2, 2);
    expect(a).toHaveBeenCalledTimes(1);
    expect(b).toHaveBeenCalledTimes(2);
    expect(existing).toHaveBeenCalledTimes(2);
  });
});
