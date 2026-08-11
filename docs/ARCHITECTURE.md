# Architecture

The beta is a native WPF application targeting .NET Framework 4.8. It uses the Windows framework already present on supported Windows installations, has no resident background service, and produces a small portable executable. The installed build adds one current-user Run entry and begins in the tray; the portable build does not. The installed close behaviour is user-selectable (minimize to tray or exit); portable copies always exit normally.

```
WPF presentation
        |
Application state and profile automation
        |
Device registry -> read-only PnP detector -> verified wired HID/VIA transport
```

`DeviceDetector` only queries Windows Plug and Play metadata. It never opens a HID endpoint. `DeviceRegistry` maps device identities to model capabilities. `ViaProtocol` separately opens only the verified direct-wired EVO80 Raw HID endpoint (`36B0:300E`, usage page `0xFF60`, usage `0x0061`) after an automatic read-only version check succeeds.

The detector collapses HID collections from a USB composite keyboard into one device card, preferring the physical composite-device identity over its keyboard, consumer-control, and vendor-defined child interfaces.

## Connection policy

| Transport | Beta behaviour |
| --- | --- |
| Wired USB | Performs an automatic read-only VIA version check; enables verified keymap, lighting, and local snapshot profiles only after success. |
| 2.4 GHz receiver | Detects the receiver correctly and exposes only non-configuring controls until its separate forwarding protocol is verified. |
| Bluetooth | Detects a Bluetooth candidate and exposes only non-configuring controls. |
| Unknown USB | Clearly asks for physical verification rather than guessing. |

## Performance policy

- One PnP enumeration on startup, immediately after Windows arrival/removal notifications (debounced), and every twelve seconds while the app is open.
- Snapshots are compared before the UI is updated.
- Foreground-process checks run only when application switching is enabled.
- No kernel driver, HID filter, key hook, scheduled task, or Windows service. The installed build uses one current-user Run entry to start in the tray at sign-in.
- `App.xaml.cs` owns the central WPF, AppDomain, and Task exception boundaries. Recoverable UI/task failures are recorded to local-only logs; terminal background failures are recorded before the runtime exits.
- Logs are retained under `%LOCALAPPDATA%\EVOWORKS Control\Logs`, bounded to the most recent 19 historical session files, and intentionally omit HID reports, key events, and profile contents.
