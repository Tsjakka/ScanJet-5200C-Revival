# ScanJet 5200C Revival

A .NET 10 scanning app for the HP ScanJet 5200C (USB `03F0:0401`) that talks to the scanner directly in HP's
SCL (Scanner Control Language). No WIA/TWAIN driver is needed; the scanner's USB connection only has to be
bound to Windows' own `usbscan.sys`, which the driver package in `driver/` does.

| Folder | What it is |
|---|---|
| `src/ScanJet.Core` | USB access (`UsbScanDevice`), the SCL protocol and scanning (`ScanJetScanner`), PNG writer |
| `src/ScanJet.App` | `ScanJet5200CRevival.exe`, the WinForms app: preview, drag-select area, scan, save PNG/JPEG/TIFF/BMP, copy |
| `src/ScanJet.Cli` | `scanjet` diagnostic tool: `list`, `probe`, `reset`, `raw`, `scan` |
| `driver` | INF-only driver package that binds the scanner to `usbscan.sys` |

## Driver package

Double-click `driver\Install driver.cmd` (it asks for administrator rights), then connect the scanner.
`Uninstall driver.cmd` removes it again.

The package contains no driver code: `ScanJet5200C.inf` just tells Windows to use its inbox `usbscan.sys`
(via `sti.inf`). 64-bit Windows only installs signed packages, so `install-driver.ps1` signs the catalog on the
target PC: it creates a one-off self-signed certificate, trusts it in the machine's Root and Trusted Publishers
stores, signs `ScanJet5200C.cat`, and **deletes the private key**, so that certificate can never sign anything
else. Then it installs the package with `pnputil` and assigns it to a connected scanner.

After changing the INF, run `driver\build-catalog.ps1` (needs `makecat.exe` from the Windows SDK) to rebuild
the catalog, and bump `DriverVer`.

```powershell
dotnet run --project src/ScanJet.App
dotnet run --project src/ScanJet.Cli -- scan -o page.png --mode color --dpi 300
```

Every scan logs its SCL traffic to `%LOCALAPPDATA%\ScanJet5200C\scan.log`.

## Hardware findings (verified on a real 5200C)

- Model inquiry `ESC*s31E` answers `7190A`. Glass is 2550 × 3508 units of 1/300 in (8.5 × 11.69 in); 12–1600 dpi.
- **Color scans must not reach the bottom of the glass.** A color window ending at the end of travel makes the
  firmware hang (no data, then bulk OUT refused until power-cycle) — the head needs room to align the R/G/B
  sensor rows. Color scans therefore stop 20 units (1.7 mm) short; verified at 50, 300 and 600 dpi.
- Color needs the RGB matrix (`ESC*u0T`); the power-on default is 2 (pass-through), which went together with hangs.
- Gray and color need inverse image on (`ESC*a1I`), otherwise the data is a negative. Lineart: 1 = black.
- Color data is interleaved RGB per pixel, 8 bits per channel; no header, `bytes/line × lines` from
  `ESC*s1025E` / `ESC*s1026E`.
- Selecting a dither pattern (`ESC*a<n>J`) hangs the firmware. The scanner's default halftone pattern is very
  coarse, so halftone scans are made in gray and dithered on the PC instead (error diffusion, newspaper dots, or
  a Bayer grid; `Halftoner.cs`).
- Image data is read in 4 KB USB reads. Cancelling a scan with `ESC E` mid-stream is safe.
- If the scanner ever stops answering (`Scanner write timed out`), switch it off and on again.

Protocol details came from the SANE `hp` backend source (read for reference only; no code copied).

## License

MIT; see [LICENSE](LICENSE).

This is an independent community project. It is not made, endorsed or supported by HP Inc.
HP and ScanJet are trademarks of HP Inc. and are used here only to name the hardware this software works with.
