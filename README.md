# LevelPrint Client

A small Windows tray app that lets people print from their laptop to the follow-me printers of a
[LevelPrint](https://levelprint.levelx.be) print server, using their Microsoft 365 account.

How it works:

1. The installer adds a printer **"LevelPrint"** (inbox colour driver *MS Publisher Color Printer*; falls back to the black-and-white *Microsoft PS Class Driver* if missing) with a RAW TCP/IP
   port to `127.0.0.1:9101`.
2. The tray app listens on that local port, catches the print job and uploads it over HTTPS to the
   LevelPrint server, together with a Microsoft sign-in token (MSAL, public client, signed in once).
3. The server checks whether this person may print from a laptop and holds the job until they badge at
   a printer. The app also sends a heartbeat so admins can see which laptops are online.

No admin rights are needed after installation; the app starts with Windows.

## Download

Signed MSI: see [Releases](../../releases). Silent install: `msiexec /i LevelPrintClient.msi /qn`.

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org). See the [Code signing policy](CODE_SIGNING_POLICY.md)
and the [Privacy policy](PRIVACY.md).

## Build

Requirements: .NET 8 SDK, WiX 5 (`dotnet tool install --global wix --version 5.0.2` +
`wix extension add -g WixToolset.Util.wixext/5.0.2 WixToolset.UI.wixext/5.0.2`).

```powershell
./client/deploy/msi/build-msi.ps1          # publish + MSI (unsigned)
./client/deploy/msi/write-version-json.ps1 -Msi ./client/deploy/msi/LevelPrintClient.msi
```

Releases are built and signed only by the GitHub Actions workflow in
[.github/workflows/build.yml](.github/workflows/build.yml): push a tag `v<version>` that matches
`client/deploy/version.txt`.

## Configuration

The MSI properties `SERVERURL`, `TENANTID`, `CLIENTID`, `APISCOPE`, `LISTENPORT` and `PRINTERNAME`
are written to `HKLM\SOFTWARE\LevelPrint` and `appsettings.json`. The defaults point to the Level X
server and Entra app registration (public identifiers, no secrets).

## License

[MIT](LICENSE)
