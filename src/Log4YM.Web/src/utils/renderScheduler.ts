/**
 * Render-on-demand for a WebGL view with its own animation loop (globe.gl).
 *
 * globe.gl redraws the whole scene on every animation frame, 60 times a second,
 * even when nothing moves, which keeps the GPU busy while the app sits idle.
 * The scheduler pauses that loop and lets callers wake it for as long as they
 * need it: a camera flight, a fade-in, or orbit-control damping after a drag.
 */

export interface PausableAnimation {
  pauseAnimation(): unknown;
  resumeAnimation(): unknown;
}

export interface RenderScheduler {
  /** Keep the animation loop running for at least `ms` from now. */
  wake(ms?: number): void;
  /** Whether the loop is currently running. */
  isAwake(): boolean;
  /** Stop scheduling; leaves the loop paused. */
  dispose(): void;
}

export interface RenderSchedulerOptions {
  /** How long a plain wake() keeps the loop running, ms. */
  defaultWakeMs?: number;
  now?: () => number;
  setTimer?: (fn: () => void, ms: number) => unknown;
  clearTimer?: (id: unknown) => void;
}

export function createRenderScheduler(
  target: PausableAnimation,
  {
    defaultWakeMs = 1500,
    now = () => performance.now(),
    setTimer = (fn, ms) => setTimeout(fn, ms),
    clearTimer = (id) => clearTimeout(id as ReturnType<typeof setTimeout>),
  }: RenderSchedulerOptions = {},
): RenderScheduler {
  let awake = true; // a new globe.gl instance starts with its loop running
  let awakeUntil = now();
  let timer: unknown = null;
  let disposed = false;

  const sleepCheck = () => {
    timer = null;
    if (disposed) return;
    const remaining = awakeUntil - now();
    if (remaining > 0) {
      timer = setTimer(sleepCheck, remaining);
      return;
    }
    awake = false;
    target.pauseAnimation();
  };

  const wake = (ms = defaultWakeMs) => {
    if (disposed) return;
    awakeUntil = Math.max(awakeUntil, now() + ms);
    if (!awake) {
      awake = true;
      target.resumeAnimation();
    }
    if (timer === null) timer = setTimer(sleepCheck, Math.max(0, awakeUntil - now()));
  };

  return {
    wake,
    isAwake: () => awake,
    dispose: () => {
      disposed = true;
      if (timer !== null) clearTimer(timer);
      timer = null;
    },
  };
}

/** The part of three's module that onTextureLoaded needs. */
export interface LoadingManagerHost {
  DefaultLoadingManager: {
    onProgress?: ((url: string, loaded: number, total: number) => void) | undefined;
  };
}

const textureListeners = new Set<() => void>();
const hookedManagers = new WeakSet<object>();

/**
 * Calls `listener` each time three.js finishes loading something through its default
 * loading manager. Every texture globe.gl loads goes through it: the earth imagery,
 * the background and each map tile. Several globes can listen at once; any
 * onProgress handler already set is kept. Returns a function that stops listening.
 */
export function onTextureLoaded(three: LoadingManagerHost, listener: () => void): () => void {
  const manager = three.DefaultLoadingManager;
  if (!hookedManagers.has(manager)) {
    hookedManagers.add(manager);
    const previous = manager.onProgress;
    manager.onProgress = (url, loaded, total) => {
      previous?.(url, loaded, total);
      textureListeners.forEach((fn) => fn());
    };
  }
  textureListeners.add(listener);
  return () => {
    textureListeners.delete(listener);
  };
}
