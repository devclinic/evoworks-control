## Summary

Explain the user-facing change and why it is safe.

## Validation

- [ ] `Build-Release.ps1` succeeds.
- [ ] `Test-Beta.ps1 -SkipInstallerChecks` succeeds.
- [ ] Hardware behaviour was checked, or no hardware write path changed.
- [ ] New device IDs/protocol commands have documented provenance.
- [ ] No logs, firmware dumps, secrets, binaries, or personal data are included.

## Safety boundary

Describe any effect on detection, HID reads, HID writes, profiles, RGB, or wireless support. If this makes a new hardware write possible, include read-back and rollback behaviour.
