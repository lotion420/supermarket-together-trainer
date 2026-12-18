# Supermarket Together: crash log (2026-12-17)

## Crash 1: 22:11:10, NOT caused by the mod
- Module: `UnityPlayer.dll` + `0x2843C7`, exception `0xC0000005` (access violation), PID 0x776C
- Where: main menu, shortly after scene load. No `[STHelper]` line in that session's log, and nothing had been injected.
- Unity crash report: `%LOCALAPPDATA%\Temp\DDTNL\Supermarket Together\Crashes\Crash_2026-12-18_061106132\` (`crash.dmp`, `Player.log`)
- This is the game, a driver or an overlay crashing by itself. Worth watching if it happens again without the mod.

## Crash 2: 22:15:08, caused by injector v1
- Module: `mono-2.0-bdwgc.dll` + `0x27BB9D` (internal function, near `mono_unity_allocation_granularity`), exception `0xC0000005`, PID 13796 (0x35E4)
- Timeline: 22:14 injected → `[STHelper] loaded` logged twice, the second time as `[Thread8]` → about 1 minute later the game died with no Unity crash handler output.
- Cause:
  1. The loader thread called `mono_thread_attach` and exited **without `mono_thread_detach`**. Mono kept the dead thread registered, and the next garbage collection tried to suspend or scan it, which crashed the game.
  2. The mod created its GameObject on the injector thread rather than Unity's main thread (the `[Thread8]` tag), which Unity doesn't support.

## Fix (injector v2)
- The loader stub now always calls `mono_thread_detach` before the thread exits. The injector checks a "detached" marker and fails loudly if it's missing.
- The mod's `Load()` does no Unity work on the injector thread. It only subscribes to `Application.onBeforeRender` / `Canvas.willRenderCanvases` / `activeSceneChanged`, and creates the window on the main thread on the next frame.
- A second injection in the same session is ignored instead of loading a second copy.

## Log files (all in `%USERPROFILE%\AppData\LocalLow\DDTNL\Supermarket Together\`)
| File | Written by | Contents |
|---|---|---|
| `STInjector.log` | injector | PID, Mono base, every export address, stub address, result of each loader step |
| `STHelper.log` | mod | load, main-thread creation, every button action, any Unity error/exception while the mod is loaded |
| `Player.log` / `Player-prev.log` | game | normal Unity log; `-prev` is the previous run (the crashed one) |
