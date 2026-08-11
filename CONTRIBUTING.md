# Contributing to EVOWORKS Control

Thank you for helping make this a useful, safe community project.

## Before opening an issue

1. Check the README and existing issues.
2. State the keyboard model, connection type, app version, and Windows version.
3. Do **not** include serial numbers, personal paths, complete local logs, firmware dumps, or vendor software that you are not allowed to redistribute.

## Before opening a pull request

1. Discuss significant protocol, firmware, or device-support changes in an issue first.
2. Keep a pull request focused and explain the hardware evidence behind every new VID/PID or protocol command.
3. Never enable a write path based only on a name match or a community report.
4. Preserve the safety boundary: discovery is read-only; configuration requires an identified device, verified transport, an explicit user action, and read-back validation where available.
5. Run:

   ```powershell
   .\build\Build-Release.ps1
   .\build\Test-Beta.ps1 -SkipInstallerChecks
   ```

6. For installer changes, additionally run `Build-Release.ps1 -BuildInstaller` and `Test-Beta.ps1 -TestStartupIntegration`.

## Device support checklist

New device support needs all of the following:

- a documented source for its USB identity or a reproducible discovery trace;
- a device definition with clear provenance and licence status;
- a read-only handshake or capability probe;
- an explicit description of wired, 2.4 GHz, and Bluetooth behaviour;
- a non-destructive test plan; and
- confirmation that unsupported transports stay gated.

## Code style

- Target .NET Framework 4.8.1 and C# 7.3 unless the maintainers approve a platform change.
- Prefer clear, defensive code over clever code around HID I/O.
- Do not add telemetry, background services, keyboard hooks, firmware flashers, or network calls without prior discussion.
- Keep UI text plain and accurate about verified versus unknown capabilities.

## Licence of contributions

By submitting a contribution, you agree that it may be distributed under this repository’s MIT License. Do not submit material that you do not have the right to contribute.
