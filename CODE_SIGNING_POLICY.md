# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

## What is signed

Only release artifacts built from this repository by the GitHub Actions workflow
[`.github/workflows/build.yml`](.github/workflows/build.yml) are signed:

- `LevelPrintClient.exe` and the installer scripts `ca-install.ps1`, `ca-uninstall.ps1`, `update-check.ps1`
- the installer `LevelPrintClient.msi`

Nothing is signed from a developer machine. Every release signing request is approved manually in
SignPath by an approver.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [@mtceel](https://github.com/mtceel) |
| Approvers | [@mtceel](https://github.com/mtceel) |

All team members use multi-factor authentication for GitHub and SignPath.

## Privacy policy

See [PRIVACY.md](PRIVACY.md). In short: the program only talks to the LevelPrint server configured
during installation (and to Microsoft sign-in), and only to do what the user asks: print.
