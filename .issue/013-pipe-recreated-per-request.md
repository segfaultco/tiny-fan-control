# 013 — The IPC pipe and its ACL are recreated for every request

- **Status:** Open (new in the re-review at `e19d0e5`)
- **Area:** Service — `src/FanControl.Service/Services/BackgroundGateway.cs:45-81`
- **Kind:** Idle CPU (while a client is connected)
- **Priority:** Low

## Problem
Every request creates a new `NamedPipeServerStream` (max 1 instance) with a freshly built `PipeSecurity`
(three SIDs, three access rules), handles one message, and disposes everything. A UI client polls every 2 s, so
this kernel-object and security-descriptor churn happens every 2 s while the app is open. The single instance also
means a second client waits for the first to finish.

The cost per request is small, but it is constant overhead on the watched path, which 012 makes the common case.

## Proposed fix
- Build the `PipeSecurity` once.
- Keep a connection open and serve several requests on it, or let the daemon push snapshots once per tick
  (this also removes the client's 2 s timer).
- Measure with the service soak in `PLAN-verification-loop.md` before and after.
