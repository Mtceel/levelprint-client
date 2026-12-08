# Privacy policy

The LevelPrint Client only communicates with:

1. **Microsoft sign-in** (`login.microsoftonline.com`), when the user signs in with their Microsoft 365
   account. Tokens are stored encrypted in the user's profile (`%LocalAppData%\LevelPrint\cache`).
2. **The LevelPrint server** set by the person installing the program (property `SERVERURL`,
   default `https://levelprint.levelx.be`). It sends:
   - the documents the user prints to the "LevelPrint" printer, with the user's sign-in token;
   - every minute a heartbeat: an anonymous device id (SHA-256 hash of the Windows machine GUID),
     computer name, Windows user name, Windows version, client version and the number of waiting
     print jobs, so administrators can see which laptops are online;
   - the update check for a newer client version (by the scheduled task, as SYSTEM).

Print jobs that cannot be sent yet stay in `%LocalAppData%\LevelPrint\queue` on the laptop until they
are uploaded.

No other data is collected and nothing is sent to any other networked system. The data on the
LevelPrint server is handled by the organisation that runs that server (for the default server: Level X).
