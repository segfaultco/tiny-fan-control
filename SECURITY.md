# Security

TinyFanControl's service runs as SYSTEM, talks to hardware and installs its own updates, so a hole in it can matter for the
whole PC.

## Reporting a vulnerability

**Don't open a public issue.** [Report it privately on GitHub](https://github.com/segfaultco/tiny-fan-control/security/advisories/new)
instead; only the maintainers see it. Please include:

- the version, and how you installed it;
- what an attacker needs, such as an account on the PC, and what they gain;
- the steps or code that show it.

A diagnostics file may help. Leave out `--dumps` unless asked: a crash dump is a copy of the service's memory, and nothing is
taken out of it.

We discuss the report and the fix in that private thread. Once a release has the fix, we publish an advisory, which credits
you unless you'd rather not be named. Please keep the details private until then.

## Supported versions

Only the [latest release](https://github.com/segfaultco/tiny-fan-control/releases/latest) gets security fixes. They come as a
new version, not as patches to older ones.

## What counts

These are the boundaries TinyFanControl means to keep. A way around one is a vulnerability:

- **From a standard user to SYSTEM or administrator**, through the service, its named pipe, the updater, the installer or the
  files they use.
- **From the network.** The pipe refuses clients from other machines.
- **Posing as the service.** The app and the command line only talk to a pipe that SYSTEM, an administrator or the same user
  owns.
- **Updates.** The service only installs a newer version whose MSI matches a `SHA256SUMS` signed with a key it was built with.
- **The release itself**: the workflows that build, sign and publish it.
- **Personal data in a diagnostics file**, other than in its crash dumps. User and computer names are taken out.

These are by design:

- **Any user signed in to the PC can control the fans** without being an administrator: change curves, run the fan tests,
  switch the update checks, and install the latest signed release.
- **An administrator can change what the service does**, including which update key it trusts.
- **Windows calls the publisher unknown.** The MSI has no code-signing certificate. The
  [README](README.md#install) says how to check a download.

Fans that run wrong without anyone attacking are a bug, not a vulnerability: open an
[issue](https://github.com/segfaultco/tiny-fan-control/issues), as [CONTRIBUTING.md](CONTRIBUTING.md#reporting-a-problem) says.

## Other projects' code

Report a hole in the [PawnIO](https://pawnio.eu) driver or in
[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) to that project. If TinyFanControl makes
it reachable or worse, or ships a version with a known hole, tell us too.
