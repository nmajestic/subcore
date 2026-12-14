---
name: test
description: >-
  Deploy and launch the current RimWorld 1.7 mod in an isolated test game and report its errors.
  Use when asked to test a mod, run /test, or verify mod changes in-game.
---

# /test — Deploy, Launch, and Report Mod Errors

Run one complete test round on the current RimWorld 1.7 mod (or a mod path/profile provided in the request):

1. Call `subcore_dev(action="deploy", launch=true)` (pass `mod`, `profile`, or `no_map=true` if requested).
2. When an `op_id` is returned, wait using `subcore_status(op_id=..., wait_seconds=15)` until `done: true`. Do not tight-poll without `wait_seconds`.
3. If the build, tests, deploy, or launch failed, report the failing step or launch error concisely and suggest the fix.
4. Once ready, inspect the `log` summary (or call `subcore_log()`). Always read the summary first before asking for full detail.
5. For any tested-mod error needing diagnosis, call `subcore_log(entry_id=N)` to inspect its full stack trace.
6. Report:
   - Build, test, and deploy status
   - Launch load time and profile (noting whether the test game is still running)
   - Tested-mod errors and warnings (with root cause and file/line if present), plus counts for other mods
   - Next step: offer to fix the errors or close the test game with `subcore_dev(action="stop")`.
