# EVO80 research snapshot - 10 August 2026

## Verified hardware facts

The EVO80 is marketed as a tri-mode QMK/VIA keyboard. The official guidance directs VIA configuration over USB, which matches the results on the development PC: direct wired USB is the supported configuration route for this beta.

| Identity | Observed role | Configuration status |
| --- | --- | --- |
| `VID 36B0 / PID 300E` | Direct wired EVO80 USB composite device | Verified VIA transport; protocol version 12 |
| `VID 36B0 / PID 3002` | EVO80 2.4 GHz receiver | Detected, but configuration is gated pending a verified receiver protocol |

The wired device exposes the QMK Raw HID/VIA interface at usage page `0xFF60`, usage `0x0061`, with 33-byte reports. A separate `0xFF00` vendor-defined interface exists and must not be treated as the VIA endpoint. The wired handshake, keymap read, and direct lighting-state read have been exercised against the connected EVO80. The app triggers the version handshake automatically after a direct-wired arrival; it remains a read-only request and cannot change the keyboard.

The published EVO80 QMK branch also reveals a matrix-brightness encoding detail: the wire response is normalized to `0-255`, while the EVO80 matrix control itself uses `0-180`. The app converts that response before populating the slider and verifies each saved result by reading it back. This prevents a read-and-save cycle from altering brightness.

## Official VIA definition

[`EVO80_0924.json`](../src/Evoworks.Control.App/Definitions/EVO80_0924.json) is based on the [officially hosted EVO80 definition](https://cdn.shopify.com/s/files/1/0835/9706/6540/files/EVO80_0924.JSON?v=1727727415), linked from the EVO80 retail listing. The downloaded upstream file SHA-256 is `A97D6669147FD9A3A68D20A0E8245AC34E3103AE1E31E9023C34F8FE87F7B2C0`.

It defines a VIA V3 device with a 6x16 matrix and direct custom-menu controls for two global lighting channels:

- Matrix: effect, brightness, speed, hue, saturation.
- Logo: effect, brightness, speed, hue, saturation.

This proves global Matrix/Logo effect control over the wired VIA transport. It does not define an arbitrary host-streamed per-key colour protocol, so the app must not promise a Razer-style per-key painting feature unless a separate verified protocol is found.

## Beta capabilities and boundaries

The wired protocol layer implements VIA keymap access and direct RGB settings. These capabilities are shown only after the wired `300E` VIA handshake succeeds. It does not use macros as a lighting workaround. The app reads the device's dynamic layer count (verified as four on the connected EVO80) and uses it to capture local keymap-and-lighting profiles. A profile is intentionally a PC-side snapshot: the verified stock firmware exposes one active VIA configuration, not documented native profile slots. Capture is read-only; apply compares each stored assignment, writes only differences, and then verifies the result.

Battery is present in the EVO80 firmware as the `QK_BAT` keyboard action, which renders a battery indication on the keyboard itself. The bundled VIA definition does not bind a host-readable battery custom menu, and the detected 2.4 GHz receiver does not answer the verified VIA channel. The app therefore surfaces the connection-aware battery state honestly and offers the key action, but does not claim an unverified percentage or charging status.

The following remain intentionally unavailable in the beta:

- 2.4 GHz configuration, including receiver forwarding;
- Bluetooth configuration;
- firmware flashing or bootloader operations;
- numerical battery telemetry until its transport is identified;
- unverified per-key RGB streaming.

No driver, firmware, keyboard hook, or background service is installed. A top-level WPF window receives Windows `WM_DEVICECHANGE` arrival/removal events and schedules a short deferred PnP scan, keeping device detection responsive without performing HID I/O in the Windows event callback.

## Sources

- [EVO80 product page](https://www.qwertykeys.com/products/evo80)
- [Qwertykeys firmware/support page](https://www.qwertykeys.com/en-ca/pages/fw)
- [VIA custom UI documentation](https://caniusevia.com/docs/custom_ui/)
- [VIA protocol specification](https://caniusevia.com/docs/specification/)
- [QMK Raw HID documentation](https://docs.qmk.fm/features/rawhid)
- [Windows WM_DEVICECHANGE documentation](https://learn.microsoft.com/en-us/windows/win32/devio/wm-devicechange)
- [WPF animation overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/animation-overview)
