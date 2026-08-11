# Third-party notices and provenance

## Application code

The C# and XAML application code in this repository is independently maintained by EVOWORKS Control contributors and is released under the [MIT License](LICENSE).

## Windows platform components

The application uses Windows/.NET Framework components including WPF, Windows Forms, System.Management, and Win32 HID APIs. They are provided by Microsoft as part of the supported Windows/.NET development platform; no third-party NuGet package is bundled.

## VIA and QMK protocols

EVOWORKS Control interoperates with the published VIA/QMK protocol family. It does not bundle QMK Firmware, Vial, VIA application source, OpenRGB source, or their binaries. Protocol names are used descriptively. The app’s HID transport implementation was written for this project and should not be read as an affiliation with or endorsement from those projects.

## EVO80 vendor definition

`src/Evoworks.Control.App/Definitions/EVO80_0924.json` is an unmodified vendor-supplied VIA definition. Its provenance and redistribution boundary are documented in [`LICENSES/VENDOR-DEFINITION-NOTICE.md`](LICENSES/VENDOR-DEFINITION-NOTICE.md). It is excluded from the MIT licence grant for the application code.

## Build tooling

The optional installer is compiled with Inno Setup 6. Inno Setup is a build-time prerequisite and is not included in this repository or shipped by the application.
