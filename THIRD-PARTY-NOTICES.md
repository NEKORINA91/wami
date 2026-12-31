# Third-party notices

WAMI is MIT-licensed (see LICENSE). It is built with, and ships, the following open-source parts.
Thank you to everyone who made them.

| Part | Used for | License | Copyright |
|---|---|---|---|
| .NET runtime + WPF / Windows Forms (included in the self-contained installer) | Runs WAMI | MIT | © .NET Foundation and Contributors |
| Microsoft.Extensions.Hosting, Microsoft.Extensions.Hosting.WindowsServices | Runs the engine as a Windows service | MIT | © .NET Foundation and Contributors |
| Microsoft.Data.Sqlite | History database | MIT | © .NET Foundation and Contributors |
| SQLitePCLRaw (lib.e_sqlite3, bundle) | Native SQLite library for .NET | Apache License 2.0 | © Eric Sink / SourceGear |
| SQLite | The database engine itself | Public domain | D. Richard Hipp and contributors |
| Microsoft.Diagnostics.Tracing.TraceEvent | Reads Windows' network events (per-app data) | MIT | © Microsoft Corporation |
| Mochiy Pop One (font, trimmed to Latin letters) | Titles | SIL Open Font License 1.1 | Copyright 2020 The Mochiypop Project Authors (https://github.com/fontdasu/Mochiypop) |
| Zen Kaku Gothic New (font, Regular + Bold, trimmed to Latin letters) | Body text | SIL Open Font License 1.1 | Copyright 2022 The Zen Kaku Gothic Project Authors (https://github.com/googlefonts/zen-kakugothic) |

The full font license text is in `pc/src/Wami.App/Assets/Fonts/OFL.txt` (and inside the app).
The license texts of the packages come with each package on NuGet:
- MIT: https://opensource.org/license/mit
- Apache 2.0: https://www.apache.org/licenses/LICENSE-2.0

## Built with (not shipped)
- **Inno Setup** makes the installer (https://jrsoftware.org/isinfo.php, free, its own license).
- **GitHub Actions** builds releases: actions/checkout, actions/setup-dotnet, actions/upload-artifact
  (MIT, © GitHub) and softprops/action-gh-release (MIT, © Doug Tangren).

## Services WAMI talks to (only as PRIVACY.md describes)
- Cloudflare: 1.1.1.1 pings, one.one.one.one lookups (when you press Check now), speed.cloudflare.com (only when you press Start on the Speed test).
- Google: 8.8.8.8 pings, only if 1.1.1.1 doesn't answer.

No code from these services is included in WAMI.
