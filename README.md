# ScanJet 5200C Revival

Give your old **HP ScanJet 5200C** a second life on 64-bit Windows 10 and 11. HP stopped making drivers
for it long ago; this free app talks to the scanner directly, so you need no HP software, VueScan or
other driver.

**[⬇ Download the latest version](https://github.com/Tsjakka/ScanJet-5200C-Revival/releases/latest)**
(download the `ScanJet5200CRevival-…-win-x64.zip` file under *Assets*)

## Getting started

1. Extract the zip, open the `Driver` folder and double-click **Install driver.cmd**. Allow administrator
   rights when Windows asks. You only do this once per PC.
2. Connect the scanner and switch it on.
3. Start **ScanJet5200CRevival.exe**. It needs no installation; you can put it anywhere.
4. Click **Preview**, drag on the preview to choose an area, then click **Scan**.
5. Save the result as PNG, JPEG, TIFF or BMP, or copy it to the clipboard.

You can scan in color, grayscale, black & white or halftone, from 75 to 1200 dpi, with adjustable
brightness and contrast.

**Good to know**

- The app isn't code-signed, so Windows may show *Windows protected your PC* the first time: click
  **More info**, then **Run anyway**.
- The first scan after switching the scanner on takes about 20 seconds while the lamp warms up.
- If the scanner stops responding, switch it off and on again.
- To remove the driver, double-click **Uninstall driver.cmd** in the same folder.

Not affiliated with or endorsed by HP. Free and open source under the [MIT License](LICENSE).

---

## For developers

A .NET 10 WinForms app that talks to the scanner (USB `03F0:0401`) in HP's SCL (Scanner Control Language).
No WIA/TWAIN driver is needed; the scanner's USB connection only has to be bound to Windows' own
`usbscan.sys`, which the driver package in `driver/` does.

| Folder | What it is |
|---|---|
| `src/ScanJet.Core` | USB access (`UsbScanDevice`), the SCL protocol and scanning (`ScanJetScanner`), PNG writer |
| `src/ScanJet.App` | `ScanJet5200CRevival.exe`, the WinForms app: preview, drag-select area, scan, save PNG/JPEG/TIFF/BMP, copy |
| `src/ScanJet.Cli` | `scanjet` diagnostic tool: `list`, `probe`, `reset`, `raw`, `scan` |
| `driver` | INF-only driver package that binds the scanner to `usbscan.sys` |

### Driver package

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

### Hardware findings (verified on a real 5200C)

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
