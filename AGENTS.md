# AGENTS.md

Guidance for AI coding agents working in this repository.

## What this is

WowStopwatcher is a personal desktop app for Windows, macOS and Linux that tracks time across multiple stopwatches with optional daily goals
(for example "English, goal 5h", plus "YouTube" and "Walking" without goals).

- **Only one regular stopwatch runs at a time.** Starting another stops the running one and logs its session.
- A stopwatch can be marked **independent**: it runs alongside the regular one and other independent ones,
  and starting or stopping it does not affect the others. At most 3 stopwatches run at once (`StopwatchEngine.MaxConcurrent`).
  Independent rows on Today have a bottom line in the stopwatch's color.
- **Goal modes** (`StopwatchDefinition.GoalPerCycle`): **each day** (default) resets the goal every local day.
  **Per cycle** ("Carry goal over") fills the goal across days as back-to-back cycles counted from the start of the day it was switched on (`GoalSinceUtc`);
  a cycle belongs to the date it started, and today's time counts toward an earlier day's open cycle until it is reached (`GoalCycleBuilder`, `StopwatchEngineSnapshot.GetGoalStatus`). A per-cycle goal can be restarted from Settings ("Start new cycle"): the open cycle ends as cancelled and a new one starts at that moment (`goal_resets`, `StopwatchEngine.StartNewGoalCycle`).
  Logged time and day bars stay calendar-based.
- **Per-language names:** a stopwatch's name is stored per app language. The first is the original (creation language, `stopwatches.name`) and is shown in languages without their own name; renaming in Settings edits the current language's name (`stopwatch_names`). Stopwatches from before this have an unknown original language: the first rename claims the original.
- Every run is stored as a session: `Date | Stopwatch Name | Start | Stop`. All statistics are derived from sessions.
- Totals (Today and each Statistics day) are wall-clock time when any stopwatch ran: overlapping time counts once.
  Per-stopwatch totals are each stopwatch's full time. In the timeline bars, overlapping time is drawn as
  stacked stripes, one per running stopwatch (`SessionSlicer`).
- **Temporary vs permanent stopwatches:** a stopwatch is temporary by default and is hidden automatically after a full local day
  without use (`TemporaryStopwatchExpiry`); a permanent one is kept. Hidden stopwatches (expired or deleted) keep their statistics
  and can be restored from Statistics (`StopwatchEngine.Restore`).
- **Data protection:** the database is encrypted unless the `FeatureEncryption` flag is off (SQLite3 Multiple Ciphers, ChaCha20, a raw random 256-bit key; `DatabaseConnections`). The key lives in the OS secret store by database id (`IDatabaseKeyStore`: Windows DPAPI files under `%LocalAppData%WowStopwatcherkeys`, macOS Keychain, Linux Secret Service through `secret-tool`).
  `<db>.key.json` next to the database holds the key wrapped by a one-time recovery code (PBKDF2-SHA256 + AES-GCM); the code opens the data on another computer or when the store has no key (Linux without a Secret Service asks at every start). The "Protect your data" window (new or plain database) shows the code and offers an optional Invoices PIN.
  Not encrypted: `templates/`, generated PDFs, `location.json`. **Invoices PIN** (its own feature, `Features/InvoicesPin/`, needs Invoicing and Encryption): 6-8 digits for a new PIN (older 4-5 digit PINs still verify), PBKDF2 hash in settings `invoicing_pin_hash` / `invoicing_pin_enabled`; lock card on Invoices; 5 wrong tries lock input for 30 s; re-locks when the window is hidden or after 5 minutes idle; Settings card "Invoices PIN" (toggle, change, forgot with the recovery code); turning it off clears the PIN. The PIN locks only the UI: anyone logged in as the user can open Today and Statistics.
- Screens: **Today** (timeline, stopwatch rows, total, Stop all, goals), **Statistics** (a calendar panel on the left (year and month arrows and buttons, day grid with tracked days marked; days without time cannot be opened) and the content on the right in three views: **Month** (the default: the month's day cards, as below), **Day** (one always-expanded day card) and **Year** (a row per month with a bar split per stopwatch, lengths relative to the busiest month; a click opens the month). In Year and Month views the arrows load the previous or next period (year arrows in Month view keep the month; `>` is disabled for the future; `StatisticsPeriod`); in Day view they only flip the calendar. Day cards: one timeline per day with a Combine toggle that groups the day's time into one block per stopwatch in order of first use, splitting overlaps so each stopwatch shows its full time (animated; the shared scale fits these longer bars),
  expandable per-stopwatch totals (share bars; time past the goal is drawn darker; per-cycle goals show a mark on the cycle's start day, with a note such as "×2", "reached Mon 20:00" or "3h 00m so far") with a hover **Restore** button on hidden stopwatches, select/clear days), **Settings** (language picker, autostart, goal notification toggle, stopwatches: name, color
  (16 presets or a custom color), goal, carry goal over, start new cycle, independent, permanent, shortcut, order, delete; version and update check; an available update can be installed in place: it downloads the platform asset, verifies its `.sha256`, replaces the app and restarts with `--after-update`, and running stopwatches keep running). **Settings › Data** changes the database folder (a folder without a database: the data is copied there; a folder with one: use it or replace it with the current data) and exports or imports one backup: export is a password-protected `.wsbackup` (`BackupEnvelope`: PBKDF2 + AES-GCM over a zip with the encrypted database, its key file and `templates/`); import accepts a `.wsbackup` (asks the password, staged in `import-staging/`) or an old plain `.zip`; switching to another encrypted database may ask for its recovery code; Export, Import and Change folder ask for the Invoices PIN when one is set (`ISensitiveActionGuard`); a folder change or import is applied at the next start after a restart, and running stopwatches keep running except when switching to or importing another database).
- **Invoices** (first in the navigation; the app still opens on Today): companies as tabs, each with billed stopwatches (a stopwatch belongs to one company), hourly rate and currency, a DOCX template with `{{alias}}` markers, a file name pattern, an optional date format (`Company.DateFormat`, a .NET custom format for the date built-ins; empty uses the app language's short date), and placeholders (static text, a JavaScript snippet run by Jint, sandboxed, or automatic for a built-in; a built-in used in the template can be overridden by a static or script row, affecting document text and file name only, not the totals). One invoice per company per calendar month, generated as PDF (DOCX filled with the OpenXML SDK, converted by Microsoft Word or LibreOffice — one must be installed). **Invoice days run from the company's "Day starts at" time (default midnight) to the same time the next day; it is only a company setting** (`InvoiceDayRanges`); tracked time is clipped to these ranges, while Today, Statistics, goals and expiry stay calendar-based. **Only allocated time is billed**: a line with a note, or one marked **Logged** (a per-line checkbox in Invoice details: the time was saved to an external time tracker; kept on split and adjust, set on merge when any merged line has it, locked once sent); time without a note is unallocated. Invoice lines never change sessions: days nobody edited follow tracked time; an edited day keeps its stored lines and shows drift; Mark as sent freezes lines, rate, currency and placeholder values and assigns the invoice number (the counter is set in company settings); statuses go Draft → Pending → Sent → Paid: Mark as paid (only from Sent) stores the paid date (`invoices.paid_utc`), a paid invoice is frozen like a sent one (`InvoiceStatus.IsFrozen`) and can only go back to Sent (Mark as unpaid, `InvoicingService.MarkPaid`, `MarkUnpaid`) (`InvoiceLineBuilder`, `InvoiceReconciler`, `InvoiceBilling`, `InvoicingService`). A month can have **reported hours** (Invoice details or the Invoices list) that replace the noted lines' total in hours, amount and the PDF totals, with the difference vs tracked shown; the line table still lists the noted lines. **Services:** each company has its own list of services (Company settings) and a default service name; every service name, the default included, is static text (its `{{alias}}` markers are replaced like the file name pattern, unknown ones stay as typed) or a script like a placeholder, edited in the same script popup (`CompanyService.Kind`, `Company.DefaultServiceKind`, `ServiceNameResolver`; a script error in a name the invoice uses blocks generation like a placeholder error); each line in Invoice details can have a service (`InvoiceLine.ServiceId`), and billed time without one counts under the default name. A template row with `{{service.name}}`, `{{service.time}}`, `{{service.hours}}` or `{{service.amount}}` repeats once per service with its summed billed time, `{{line.service}}` gives a line's service name, and with reported hours the difference goes to the default row (`InvoiceServiceRows`); each month keeps its own copy of the services and default name (`invoices.services_json`, `InvoiceServicesCopy`), saved when the PDF is generated or the month is marked as sent: later renames or deletions do not change that month, services added later are added to the copy, a sent month's copy never changes automatically, and a month without a copy (never generated, or sent before this) uses the live list. The **Services** card in Invoice details edits the month's services and default name (text or script) for that month only; it is read-only when the invoice is sent (`InvoicingService.RenameMonthService`, `SetMonthDefaultServiceName`; they create the copy when missing and return false on a sent month). Invoice details: split, merge (also across neighbouring days onto a chosen day; the moved time is remembered on the merged line and does not count as drift), adjust time, notes, custom time lines (added by hand, shown as "Custom", no stopwatch, not counted in drift; can be deleted but not merged). Statistics rows of billed stopwatches have an **Invoice** button (time and notes for that stopwatch and day, `StopwatchDayAllocation`), contributed through `IStatisticsStopwatchAction`. A **This month** card on the Invoices page sums the current month across companies in USD (rates from open.er-api.com, cached for an hour; the breakdown stays in each company's currency). Amounts can be hidden (`****`, setting `invoicing_hide_amounts`, on by default). Templates are copied to `templates/` next to the database. A company can have a **Sent invoices folder** (`Company.SentFolder`, `companies.sent_folder`): Mark as sent moves the PDF there and Mark as pending moves it back to the output folder; when a file with that name already exists the user chooses Replace or Save as "name (2).pdf" (Cancel leaves the PDF in place), and a failed move still changes the status and shows a warning (`InvoicingService.MarkSent`, `MarkPending`, `ResolveFileClash`, `UniqueFileName`, `IDialogService.ShowChoice`). When the stored PDF is missing, the invoice row menu has **Find file…** to pick it again (only the path changes, also for sent and paid invoices; `InvoicingService.SetFilePath`).
- **Sleep and power loss:** `StopwatchEngine` keeps a heartbeat (`last_alive_utc`, written on state changes and every 30 s while something runs). If the app was silent for more than 2 minutes (sleep, hibernate, battery died), running stopwatches are stopped at the last-alive time instead of counting the gap, and `StopwatchInterruptionService` (ticks the engine every 5 s) asks whether to resume them. No setting, no OS power events.
- **System tray**: icon with a menu listing stopwatches with live times, running ones highlighted, switch on click,
  Stop all (stops every running stopwatch), Open, Quit. Double-clicking the tray icon stops the current regular
  stopwatch and starts the next regular one in order (independent ones are skipped).
- **Goal-reached popup**: a small non-activating window in the taskbar-side corner of the primary screen (auto-closes after 8 s, click opens the app).
  Shown only when a stopwatch crosses its daily goal while the app runs (`GoalTracker`), not for goals already reached at start.
  Settings switch "Notify when a goal is reached" (setting `notify_goal_reached`, on by default).
- Global keyboard shortcuts (for example `Ctrl+F1`) start or stop a stopwatch while the app is in the background.
  A new stopwatch gets the first free default shortcut (`Ctrl+F1`..`F12`, then `Ctrl+Shift+`, `Ctrl+Alt+`, `Ctrl+Alt+Shift+`; `DefaultShortcuts`).
  On Linux they work on X11 only (not pure Wayland); the tray needs a StatusNotifierItem host (GNOME: AppIndicator extension).
- Autostart: Windows HKCU Run key; macOS `~/Library/LaunchAgents/com.split3ie.wowstopwatcher.plist`;
  Linux `~/.config/autostart/wowstopwatcher.desktop`.

Sources of truth:

- Requirements: `D:\Personal\obsidian\01-Projects\OwnStopwatchTracker\Summary.md` (outside the repo, owner's notes).
- Visual design: claude.ai Design canvas "WowStopwatcher" (artboards `Main`, `Settings`, `Statistics`, `Tray`).
  Colors, spacing, radii and copy in the app follow that design.

## Stack

- .NET 10, C# (nullable enabled, implicit usings).
- UI: Avalonia 12 with the Fluent theme, MVVM via CommunityToolkit.Mvvm (source generators).
- Storage: SQLite through `Microsoft.Data.Sqlite.Core` with `SQLite3MC.PCLRaw.bundle` (SQLite3 Multiple Ciphers, encrypted database; no ORM). Database file: `wowstopwatcher.db` in the database folder. The default folder is `WowStopwatcher` under `Environment.SpecialFolder.ApplicationData`
  (Windows: `%AppData%\WowStopwatcher`); it also holds `location.json`, which stores a different folder chosen in Settings › Data and an optional pending step (`DatabaseLocation`).
- Tests: xUnit.
- Platforms: Windows, macOS and Linux. Platform-specific code stays behind small services in the App project.
- Invoicing packages (only with FeatureInvoicing): DocumentFormat.OpenXml, Jint, PDFtoImage (PDFium), AvaloniaEdit, AvaloniaEdit.TextMate. PDF conversion uses Microsoft Word (Windows) or LibreOffice found on the machine.

## Layout

```
src/
  WowStopwatcher.slnx
  Directory.Build.props    Shared build settings and <Version>.
  Features.props (App)     Build flags `FeatureX` (see Architecture).
  WowStopwatcher.Core/     Domain models, stopwatch engine (`StopwatchEngine` behind `IStopwatchState`, `IStopwatchControl`,
                           `IStopwatchMaintenance`; expiry strategy `IStopwatchExpiryPolicy`), goal tracking, time formatting,
                           timeline and statistics math. No UI, no I/O.
  WowStopwatcher.Data/     SQLite repositories and schema migrations. Depends on Core.
  WowStopwatcher.App/      Avalonia app. Depends on Core and Data.
    Composition/           Dependency injection setup: `AppComposition`, `IFeatureModule`, `FeatureModules`, `IAppService`.
    Shell/                 Shell abstractions (window, lifetime, dispatcher, dialogs, version, `ShellOptions`, view locator,
                           settings contribution interfaces, `IShortcutService`) and their default implementations.
    Navigation/            `PageDescriptor`, `PageKeys`, `INavigationService`, `INavigationAware`.
    Features/<Name>/       Feature modules: Autostart, GoalNotifications, Hotkeys, Invoicing, InvoicesPin, Settings, Statistics, Today, Tray, UpdateCheck.
    ViewModels/, Views/, Controls/, Layout/, Theme/, Services/   Always-present UI (main window, timeline, dialogs) and helpers.
  tests/
    WowStopwatcher.Core.Tests/
    WowStopwatcher.Data.Tests/
    WowStopwatcher.App.Tests/   Composition and navigation tests.
  tools/
    WowStopwatcher.BuildTool/  Source of the GUI to pick features and publish win/linux/macOS binaries (not in the solution; see src/tools/README.md).
tools/                         Only the published `WowStopwatcher.BuildTool.exe` (framework-dependent, needs .NET 10).
```

## Architecture

- The App uses `Microsoft.Extensions.DependencyInjection`. `AppComposition.Build` registers Core, storage and the shell,
  then calls `Register` on every module in `FeatureModules.All`, and builds the provider with `ValidateOnBuild`.
- A **feature** is a folder `src/WowStopwatcher.App/Features/<Name>/` with a `<Name>Module : IFeatureModule`. The module registers
  everything the feature contributes: pages (`PageDescriptor` + `ViewMapping`), settings items (`ISettingsGeneralItem`,
  `ISettingsFooterItem` + their `ViewMapping`), and background services (`IAppService`).
- `IAppService.Start` is called after the main window is created, in registration order; services are disposed in reverse order.
- **Build flags** are in `src/WowStopwatcher.App/Features.props`; all default to true and a flag that is true defines `FEATURE_<NAME>`.
  They come in four groups:
  - Pages: `FeatureToday`, `FeatureStatistics`, `FeatureSettings`, `FeatureInvoicing`. **At least one page must be on**: a target fails the build with
    "At least one page must be enabled: FeatureToday, FeatureStatistics, FeatureSettings or FeatureInvoicing." The app opens on Today (`PageDescriptor.IsPreferredStart`), or on the page with the lowest `Order` when Today is off.
  - Stopwatches (capability flags): `FeatureIndependent`, `FeatureGoals`, `FeaturePermanent`.
  - System: `FeatureTray`, `FeatureHotkeys`, `FeatureGoalNotifications`, `FeatureAutostart`, `FeatureUpdateCheck`.
  - Security: `FeatureEncryption` (capability flag), `FeatureInvoicesPin` (folder flag).
- **Folder flags vs capability flags:** a page or system flag that is false removes the feature folder `Features/<Name>/` from the build
  (Compile, AvaloniaXaml, AvaloniaResource). A capability flag has no folder: it only defines `FEATURE_<NAME>`. `FeatureModules.Capabilities`
  (a `StopwatchCapabilities`) is built from the three stopwatch defines and `FeatureModules.Security` (a `SecurityCapabilities`) from `FEATURE_ENCRYPTION`; both are registered as singletons.
- **Flag dependencies** (forced in `Features.props` before the defines): `FeatureGoals=false` forces `FeatureGoalNotifications=false`;
  `FeatureSettings=false` forces `FeatureAutostart=false` and `FeatureUpdateCheck=false` (their UI lives on the Settings page);
  `FeatureInvoicing=false` or `FeatureEncryption=false` forces `FeatureInvoicesPin=false` (the forgot-PIN flow uses the recovery code).
- **Capability decorator:** `AddStorage` registers `SqliteStopwatchRepository` wrapped in `CapabilityFilteredStopwatchRepository`; the engine and
  all other code get the filtered one. Reads return disabled fields neutral (no goal, not independent, not permanent); updates keep the stored values,
  so turning a flag back on restores them. UI for a disabled capability is hidden by injecting `StopwatchCapabilities`, never with `#if`.
- **Adding a feature:** create the folder and module; add the flag (in its group), the define and, for a folder flag, the folder removal to `Features.props`;
  add one `#if FEATURE_<NAME>` entry (and its `using`) in `Composition/FeatureModules.cs`; register its pages, settings items,
  views and background services in the module. Check the minimal CI steps (see Commands), then update and rebuild the
  build tool (see "Build tool" below).
- **Rules:** `FeatureModules.cs` is the only file with `#if FEATURE_*`. Nothing outside a feature folder references a type
  inside it. Features talk to the rest of the app through Core and Shell/Navigation interfaces.
- **Optional capabilities use a null object:** the shell registers a default that does nothing, and the feature replaces it.
  Example: `IShortcutService` defaults to `NullShortcutService` (`IsAvailable` is false, so Settings hides the shortcut fields);
  `HotkeysModule` registers the real one. Likewise `IStartupPinSetup`, `ISensitiveActionGuard` and `IPageLock` default to `NullStartupPinSetup`, `NullSensitiveActionGuard` and `NullPageLock` (no PIN step, no PIN prompts, no page lock); `InvoicesPinModule` replaces them (and sets `ShellOptions.StartupPinStep`). Invoicing only uses `IPageLock`.
  `ShellOptions` is one shared instance; modules change it with `services.ConfigureShell(...)` (Tray sets `CloseHidesWindow`, InvoicesPin sets `StartupPinStep`).
- **Behavior with a feature off:** Today off: no Today page, the app opens on the first remaining page in order; Settings off: no Settings page,
  no link to it from Today, and no Autostart or UpdateCheck; Goals off: no goal field on Settings cards, no Goals card on Today, no goal pins,
  shading or notifications; Independent off: no independent toggle, every stopwatch is a normal one; Permanent off: no permanent toggle,
  every stopwatch is temporary and auto-hides after a full unused day (the stored flag is kept). Tray off: `ShellOptions.CloseHidesWindow` stays false, so closing the main window quits the app
  (the Tray module sets it to true); Hotkeys off: no shortcut fields in Settings; Statistics off: no Statistics page in the navigation;
  GoalNotifications, Autostart, UpdateCheck off: their Settings card/button and background work are absent.
  Invoicing off: no Invoices page (and, since InvoicesPin needs it, no Invoices PIN), no Invoice button in Statistics, and its packages (DocumentFormat.OpenXml, Jint, PDFtoImage, AvaloniaEdit, AvaloniaEdit.TextMate) are not referenced;
  Encryption off: the database stays plain as before (no key store, no Protect data or recovery windows, no encryption step); an encrypted database shows `DatabaseErrorWindow` and is not changed; Settings › Data exports a plain `.zip` and refuses `.wsbackup` files and other encrypted databases; InvoicesPin is off too.
  InvoicesPin off: no PIN step in Protect data, no Invoices lock, no PIN card in Settings, no PIN check in Settings › Data.
  Autostart also registers nothing on an unsupported system, when the process path is unknown, or when the app runs from a Debug build output (`bin\Debug`).

## Commands

```
dotnet build src/WowStopwatcher.slnx
dotnet test src/WowStopwatcher.slnx
dotnet run --project src/WowStopwatcher.App
dotnet build src/WowStopwatcher.slnx -p:FeatureTray=false      # one feature off; same for dotnet test / publish
dotnet build src/WowStopwatcher.slnx <every flag false except FeatureToday>   # minimal build; at least one page must stay on
```

CI builds and tests on Windows, Linux and macOS, then builds and tests again with every flag off except `FeatureToday`, and once more with every flag off except `FeatureSettings`.

The build must finish with no errors and no new warnings. Run the tests after any change to Core or Data.

## Build tool

`tools/WowStopwatcher.BuildTool.exe` is a GUI the owner uses to pick features (grouped like `Features.props`) and publish the app for
win-x64, linux-x64, osx-arm64 and osx-x64. Source: `src/tools/WowStopwatcher.BuildTool/` (not in the solution); details in `src/tools/README.md`.
The tool also has a Database page to open a database and change its schema version; the key store and schema steps it uses live in Data (`SchemaMigrations`, `DatabaseMaintenance`).

**The tool must always match the app.** After any change that adds, removes or renames a feature flag, changes a flag's group or
dependencies (`Features.props`), or changes the tool itself:

1. Update `src/tools/WowStopwatcher.BuildTool/Build/FeatureCatalog.cs`: one entry per flag with its group, description and required flags.
   A removed flag is removed from the catalog. A new group needs a `FeatureGroup` (it becomes a new navigation page automatically).
2. Build it: `dotnet build src/tools/WowStopwatcher.BuildTool` (no errors, no new warnings).
3. Publish it into `tools/` (PowerShell, from the repository root):
   `dotnet publish src/tools/WowStopwatcher.BuildTool -c Release -o artifacts/tool-publish; Copy-Item artifacts/tool-publish/WowStopwatcher.BuildTool.exe tools/ -Force; Remove-Item artifacts/tool-publish -Recurse`
   `tools/` contains only `WowStopwatcher.BuildTool.exe`; nothing else goes there.
4. Commit the updated exe together with the feature change.

If the exe is locked because the tool is running, ask the owner to close it; do not kill the process.

## Releases

- Version lives in `src/Directory.Build.props` (`<Version>`); the release workflow overrides it from the tag.
- `dotnet publish src/WowStopwatcher.App -c Release` produces a self-contained single-file `WowStopwatcher.exe` (win-x64 by default);
  pass `-r linux-x64`, `-r osx-arm64` or `-r osx-x64` for other platforms (single file `WowStopwatcher`).
  The publish-only settings are in the App csproj under `_IsPublishing`; `build` and `run` are unaffected.
- `.github/workflows/ci.yml` builds and tests on windows/ubuntu/macos on push/PR to `develop` and `main`.
- `.github/workflows/release.yml` runs on a `vX.Y.Z` tag push, or manually (Run workflow) with a patch/minor/major
  bump or an exact version, in which case it creates the tag itself. Either way it: resolves the version, tests, builds packages in a matrix, and creates the GitHub Release once.
  Assets, each with a `.sha256`: `WowStopwatcher-X.Y.Z-win-x64.zip` (exe + LICENSE), `-linux-x64.tar.gz` (binary + LICENSE),
  `-osx-arm64.zip` and `-osx-x64.zip` (ad-hoc signed `WowStopwatcher.app`, Info.plist template in `build/macos/`; icon `build/macos/WowStopwatcher.icns`, generated from `app.ico`).
  A tag with a hyphen becomes a pre-release.
- The release workflow passes `-p:OfficialBuild=true`; builds without it show "local build" instead of the version in Settings.
- Agents never create tags or releases; the owner does.

## Conventions

- Keep logic in Core so it can be unit tested. View models call Core; views only bind.
- Startup order (`DatabaseUnlock`): recover an interrupted encryption, find the key (key file, then the key store), then `DatabaseStartup` checks `location.json` and runs its pending step (move, replace or import; `DatabaseTransfer.ApplyPending`) with the key before the database is opened. Then: no database or a plain one shows "Protect your data" (a plain database is backed up, encrypted with `DatabaseEncryption`, verified, and all plain copies including old `-vN` backups are deleted); an encrypted one opens silently with the stored key or asks for the recovery code. A damaged `location.json` or a configured folder that is missing shows `DatabaseErrorWindow` with recovery choices (try again, choose folder, use the default location); the app never creates a database at a configured path by itself. The result of a pending step is shown once in the confirmation dialog.
- The database is inspected read-only at startup; a newer schema, a damaged file or an open failure shows `DatabaseErrorWindow` and the app does not write to the file (the window can also start with fresh data: `DatabaseTransfer.MoveAsideForFreshStart` moves the database, its -wal/-shm and key file to `backups/<name>-before-fresh-<stamp>.db`, kept and not auto-deleted, and restarts). Before migrating an existing database to a newer schema, a verified backup goes to `backups/<name>-v<old>.db` next to it (encrypted, with its key file) (never overwritten; deleted at startup 7 days after they were made by `DatabaseBackupCleaner`, which only deletes files matching the backup name pattern); if the backup fails, nothing is migrated.
- Services resolved before the database is unlocked (`DatabaseUnlock` and its dependencies) must not depend on `SqliteDatabase` or anything built from it (repositories, settings, feature services); `CompositionTests.Startup_services_resolve_without_building_the_database` guards this.
- Dependencies come through the container (constructor injection); depend on interfaces from Core or Shell. Do not add `#if` outside `FeatureModules.cs`.
- Time comes from `TimeProvider` (injected), never `DateTime.Now` directly, so tests can control the clock.
- Store timestamps as UTC; group sessions into days by **local** date of the session start.
- A running stopwatch is a session with no stop time. On normal quit, running sessions are stopped and saved.
  After a crash, an open session is resumed on the next start only if the app was last alive less than 2 minutes before (`last_alive_utc`); otherwise it is stopped at the last-alive time and the user is asked to resume.
- Deleting a stopwatch is a soft delete (also used when a temporary stopwatch expires): its past sessions stay in statistics with their name and color.
- Goal changes are stored in `goal_changes` (previous goal + time); each Statistics day uses the goal in effect at the end of that day, and days without history use the current goal.
  Per-cycle goals apply a goal change to the open cycle at once; if its progress already meets the new goal, it is reached at the change.
- Design tokens (colors, radii, fonts) live in one resource dictionary in the App project. Do not hard-code
  colors in views; reference the tokens.
- Fonts: Inter (via `Avalonia.Fonts.Inter`) for text; `Cascadia Mono, Consolas` for times and numbers.
- One public type per file, file name matches the type. Follow existing patterns before adding new ones.
- Do not add packages unless needed; prefer the BCL.

## Localization

- All user-facing text goes through `Loc` (`Loc.T("key")`, `Loc.T("key", ("name", value))`, `Loc.Plural("key", count)`) or `{loc:T key}` in XAML
  (`xmlns:loc="using:WowStopwatcher.App.Localization"`). Keys live in `src/WowStopwatcher.Core/Localization/Translations/en.json` (base and fallback);
  other languages are `<code>.json` files in the same folder, embedded by wildcard. Placeholders are named (`{name}`); plurals are objects of CLDR categories (`PluralRules`).
- Dates use `Loc.Culture` for day and month names; placeholder numbers are invariant.
- `Loc` is a static accessor, an exception to constructor injection: XAML markup extensions cannot use the container, and the language is fixed for the life of the process.
- Setting key `language` (missing or `system` follows the system language). It is read once at startup (`StartupLanguage`); a change applies after a restart (`IAppLifetime.Restart`).
- Contributor guide: `src/WowStopwatcher.Core/Localization/Translations/README.md`. Tests check every translation file.

## Rules for agents

- Make the smallest change that does the task. Do not refactor unrelated code.
- Do not guess APIs. Avalonia 12 changed several APIs from 11; verify against the package or compile before relying on one.
- Do not commit, push, or create branches unless the owner asks.
- Never delete or overwrite the owner's data (the SQLite database, settings) during development or tests;
  tests use temporary databases.
- Report what you changed, how you verified it, and anything left open.
