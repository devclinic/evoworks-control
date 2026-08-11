# Changelog

This project follows [Semantic Versioning](https://semver.org/). Beta releases may change behaviour while hardware support is still being validated.

## 0.1.0-beta.3 - 2026-08-11

- Moved tray lifecycle control to explicit WPF shutdown ownership so an unshown tray window cannot be interpreted as an application shutdown.
- Made the installed-startup/single-instance integration test isolated from any real companion already running on the developer PC.

## 0.1.0-beta.2 - 2026-08-11

- Added installed close-behaviour settings and local crash/diagnostic logs.
- Hardened tray lifecycle, recurring discovery, automatic VIA verification, and task exception reporting.
- Added installer startup, update, uninstall, shortcut, and single-instance checks.

## 0.1.0-beta.1 - 2026-08-10

- Added EVO80 wired VIA keymap, supported direct RGB controls, local profiles, and tray companion behaviour.
- Correctly separated direct wired EVO80 (`36B0:300E`) from its 2.4 GHz receiver (`36B0:3002`).
