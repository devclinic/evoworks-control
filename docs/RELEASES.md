# Release policy

## Version format

`MAJOR.MINOR.PATCH`

- **Major**: a release that changes compatibility or storage formats.
- **Minor**: a capability or device-support release.
- **Patch**: a compatible fix or presentation improvement.

The beta begins at `0.1.0-beta.1`. Every distributable must be built from a tagged Git commit. Do not commit the generated executable, ZIP, MSI, or intermediate `artifacts/` directory. `0.1.0-beta.1` adds installed-only sign-in startup, immediate tray minimization, and single-instance activation while retaining the verified wired EVO80 protocol boundary. `0.1.0-beta.2` adds an installed-only Close behaviour preference, local crash/diagnostic-log viewer, and central UI/background exception reporting. `0.1.0-beta.3` moves the tray companion to explicit WPF shutdown ownership, preventing an unshown tray window from being treated as an application shutdown condition.

## Release checklist

1. Review `git status`, commit source changes on a dedicated branch, and open a pull request.
2. Build the Release configuration.
3. Run `build\Test-Beta.ps1 -TestStartupIntegration`; add `-RequireWiredEvo80` when the direct wired EVO80 is attached.
4. Build the setup executable and test install, in-place update, and uninstall in a disposable environment. Confirm uninstall removes `%LOCALAPPDATA%\EVOWORKS Control`.
5. Tag the exact commit, for example `v0.1.0-beta.3`.
6. Keep the generated `EvoworksControl-Beta.exe`, `EvoworksControl-Beta-portable.zip`, and setup executable in the repository root for handoff, but outside Git.
