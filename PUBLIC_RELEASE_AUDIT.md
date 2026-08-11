# Public-release audit — 2026-08-11

## Scope

This audit covers the files copied into this public snapshot. It does not publish the original repository’s `.git` directory or development history.

## Included

- WPF/.NET Framework 4.8.1 source, assets, device definitions, build scripts, installer script, and technical documentation.
- The unmodified EVO80 vendor VIA definition with explicit provenance and a separate notice.
- Community health files, issue/PR templates, build CI, CodeQL, and GitHub Actions Dependabot configuration.

## Ignored or excluded from the initial public commit

- Generated executables, ZIPs, setup files, PDBs, `bin/`, `obj/`, and `artifacts/` are ignored by `.gitignore` (and may exist locally after validation).
- The unused WiX installer experiment (`installer/EvoworksControl.wxs`); Inno Setup is the supported installer path.
- Existing development history, local app settings/profiles/logs, IDE state, and temporary files.
- Personal development screenshots and any unverified vendor firmware or utilities.

## Secret and privacy scan

A local text scan covered common token, API key, password, bearer-token, local-IP, localhost, and absolute-user-path patterns across the public source, scripts, docs, and installer files.

Result: **no credentials, API tokens, private IPs, local host addresses, or personal hardcoded paths found.**

Expected non-secret local-path references remain only where required for Windows installation, build-tool discovery, or `%LOCALAPPDATA%` profile/log storage. The fixed `36B0:300E` and `36B0:3002` values are hardware identifiers required to distinguish the wired EVO80 from its receiver.

## Dependency and licence review

- No NuGet packages or vendored third-party application libraries are present.
- Windows/.NET components are platform dependencies.
- QMK and VIA are protocol/reference dependencies; their code is not bundled.
- Inno Setup is an optional external build tool.
- The vendor definition has no stated licence in the downloaded file and is documented separately rather than relicensed.

## Release judgement

The snapshot is suitable for a public source repository provided that the owner accepts the MIT licence and enables GitHub’s private vulnerability reporting after publication. It contains the `0.1.0-beta.3` tray-lifecycle fix, validated with isolated installed-startup/single-instance checks. Hardware capability claims remain deliberately conservative: only the direct wired EVO80 VIA route is verified.
