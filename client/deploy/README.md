# LevelPrint-client — uitrol

De LevelPrint-client is een klein tray-programma dat op de laptop een virtuele printer **"LevelPrint"**
installeert. Wat de gebruiker naar die printer stuurt, wordt lokaal opgevangen en met zijn
Microsoft-account (M365) naar de LevelPrint-server geüpload. De gebruiker badge't aan een printer om de
afdruk vrij te geven. In de LevelPrint-admin zet je per persoon aan/uit of die via de laptop mag printen;
staat het uit, dan print er niks.

## Eenmalig: Azure (Entra) instellen

In de app-registratie **LevelPrint** in Entra ID:

1. **Authentication → Add a platform → Mobile and desktop applications**.
2. Redirect-URI toevoegen: `http://localhost`.
3. (Optioneel) Wil je een access-token i.p.v. het id-token: **Expose an API → Add a scope**
   (bv. `Print.Submit`) en geef die scope mee als `-ApiScope "api://<clientid>/Print.Submit"`.

Noteer **Directory (tenant) ID** en **Application (client) ID** — die heb je bij de installatie nodig.
Op de server moeten `Entra:TenantId` en `Entra:ClientId` dezelfde zijn (zie start-levelprint.ps1 /
env-file). Een client-secret is voor de client **niet** nodig.

## Bouwen (op de buildmachine)

```powershell
.\publish.ps1
```

Dit maakt een zelfstandige single-file build in `.\publish` (geen .NET-runtime nodig op de laptop).
Draag de **inhoud van `publish`** samen met `install.ps1` / `uninstall.ps1` uit naar de laptop.

## Installeren (op de laptop, als administrator)

```powershell
.\install.ps1 -TenantId "<tenant-guid>" -ClientId "<client-guid>"
```

Opties: `-ServerBaseUrl` (standaard `https://levelprint.levelx.be`), `-ApiScope`, `-ListenPort`
(standaard 9101), `-PrinterName` (standaard `LevelPrint`), `-Source <publish-map>` als de scripts niet
naast de gepubliceerde bestanden staan.

Het script:
- kopieert de bestanden naar `C:\Program Files\LevelPrint Client`,
- schrijft `appsettings.json`,
- maakt de RAW TCP/IP-poort `LevelPrint_9101 -> 127.0.0.1:9101` en de printer met de inbox-driver
  *Microsoft PS Class Driver*,
- zet de agent op autostart (HKLM Run, voor elke gebruiker),
- start de agent voor de huidige gebruiker.

### Via Intune / GPO

Draai `install.ps1` als SYSTEM. De agent start dan niet meteen (er is geen gebruikerssessie), maar wel
bij de volgende aanmelding van elke gebruiker. De parameters kan je meegeven in de commandline van het
Win32-app- of script-beleid.

## MSI (alternatief voor de scripts, handig voor Intune)

In plaats van `install.ps1` kan je een klik-/stille installer bouwen. Vereist eenmalig de WiX v5-tool:

```powershell
dotnet tool install --global wix --version 5.0.2
wix extension add -g WixToolset.Util.wixext/5.0.2
```

Bouwen (publiceert de client en maakt `msi\LevelPrintClient.msi`):

```powershell
.\msi\build-msi.ps1
```

Installeren (als administrator of als SYSTEM via Intune):

```powershell
msiexec /i LevelPrintClient.msi TENANTID=<tenant-guid> CLIENTID=<client-guid> /qn
```

Extra properties: `SERVERURL`, `APISCOPE`, `LISTENPORT`, `PRINTERNAME`. De MSI plaatst de bestanden,
schrijft de config in het register, maakt dezelfde printer + RAW-poort (via een custom action) en zet
autostart. Verwijderen gaat met **Programma's en onderdelen** of `msiexec /x LevelPrintClient.msi /qn`;
dat ruimt printer en poort weer op. De lokale token-cache (`%LocalAppData%\LevelPrint`) blijft per
gebruiker staan.

## Gebruik

De gebruiker klikt één keer op het **LevelPrint**-icoon in het systeemvak → **Aanmelden bij Microsoft**.
Daarna blijft hij aangemeld. Printen = afdrukken naar de printer **LevelPrint**; de job gaat naar de
server en is op te halen door te badgen. Het tray-menu toont of printen toegestaan is.

## Verwijderen (als administrator)

```powershell
.\uninstall.ps1
```

Verwijdert printer, poort, autostart en bestanden. `-KeepUserData` behoudt de lokale wachtrij/token-cache.

## Problemen oplossen

- **Geen tray-icoon**: `appsettings.json` ingevuld? Draait `LevelPrintClient.exe`?
- **"printen staat uit"**: zet de gebruiker in de LevelPrint-admin aan ("Printen via laptop toestaan").
- **Afdruk blijft hangen**: controleer dat de laptop `ServerBaseUrl` bereikt (HTTPS). Offline jobs staan
  in `%LocalAppData%\LevelPrint\queue` en gaan vanzelf door zodra de server bereikbaar is.
- **Aanmelden lukt niet**: klopt de redirect `http://localhost` in Entra en de tenant/client-id?
