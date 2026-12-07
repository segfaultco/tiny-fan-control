# 013 — The IPC pipe and its ACL are recreated for every request

- **Status:** Closed. Fixed in `0aab52d`, though not as proposed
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

## Resolution
Measuring moved the problem. The pipe and its access rules cost 12–20 µs a request; keeping one pipe was built,
saved under 10 %, and was dropped as not worth its complexity. What cost about 30 ms of CPU was sending the snapshot: one
blocking pipe write per field. `0aab52d` writes each message at once, and the client reads ahead.

Two bugs found on the way:
- `46feeab`: with its zero-size buffers, the pipe deadlocked on every request since the hello handshake. No client could
  talk to the service.
- `906eb7a`: a gateway that couldn't create its pipe retried at once, flooding the log.

Not changed: one request per connection, and one client at a time. A client that connected and sent nothing held the gateway up
until it hung up; since the pipe was hardened, the gateway hangs up on it after a second.

## Evidence
`fcperf service --watched`, medians of 3, before and after interleaved (`measurements/before-after.tsv`). "Before" has
the deadlock fix, since nothing can be measured without it.

| | Before | After |
|---|---:|---:|
| CPU per tick | 86.8 Mcycles, 35 ms | 25.9 Mcycles, 10 ms |
| Private memory | 16.0 MB | 14.4 MB |
