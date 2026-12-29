# Changelog

All notable changes to this project will be documented in this file.

## [Unreleased]

### Added
- **Smart renaming (`TODO #1`):** renames downloaded files to `YYYY-MM-DD_HH-MM-SS[_TAG].<ext>` (lowercase extension, preserving known tags such as `HDR`, `PORTRAIT`, `NIGHT`, `PANO`) using EXIF/QuickTime capture time (or filename date when it includes a time component). On name collision, deduplicates if the existing file has the exact same byte length; otherwise appends `_1`, `_2`, ... Controlled via `AppConfig.EnableSmartRenaming` (default `true`).
- **GPS & camera model logging (`TODO #3`):** `MediaMetadataHelper.ReadMetadata` extracts `Make`/`Model` and GPS coordinates in a single metadata read and appends them to `[DOWNLOAD]` / `[OVERWRITE]` console logs when present.
- **DEBUG-only tracing and metrics (`SyncTrace.cs`):** uses `[Conditional("DEBUG")]` / `#if DEBUG` and `Stopwatch` timestamps to print per-folder and total metrics (`localIndex`, MTP `seen`, Filter 1/2 skips, `GetFileInfo` count/time, download count/MB/time) in `DarkGray` during Debug builds, with zero runtime overhead in Release builds.
- **Upfront destination check (`FileSynchronizer.EnsureDestinationReady`):** verifies that the root drive of `BaseDestinationPath` exists before connecting over MTP, automatically creates the final folder if missing on an available drive, and returns a C# 15 `union DestinationCheckResult`.
- **Configuration validation (`ConfigurationLoader.Validate`):** validates required fields (`DeviceName`, `BaseDestinationPath`, `DeviceRootPath`, `ImportantFolders`) and returns a C# 15 `union ConfigLoadResult`.
- **Non-zero exit codes:** `Program.Main` now returns `Task<int>` (`0` on success, `1` on config, destination, device, or sync errors).

### Changed
- **Branding & repository alignment (`SansCloud.Media`):** renamed GitHub repository `danceoften/SansCloud` → `danceoften/SansCloud.Media`, updated banner motto (`YOUR Media. YOUR MACHINE.`) and filename (`SansCloud.svg` → `SansCloud.Media.svg`), updated `README.md` header/image link, printed motto at startup in `Program.cs`, and aligned GitHub About metadata (`Discussions: ON`, description, and topics).
- **Upgraded to .NET 11 / C# 15 (`net11.0-windows`):** updated `SansCloud.Media.csproj`, `Properties/PublishProfiles/win-x64.pubxml`, `.github/workflows/release.yml`, and `README.md`.
- Adopted targeted C# 15 features (`union` types with exhaustive `switch` expressions and collection expressions).
- **Filename timestamp timezone:** `GetTimeFromFileName` now parses Android filename dates as local time (`DateTimeStyles.AssumeLocal`) to match EXIF/QuickTime timestamps, converting to UTC when comparing against checkpoints.
- **Optimized `BuildLocalFileIndex`:** switched from `Directory.EnumerateFiles` + `new FileInfo(path).Length` to `DirectoryInfo.EnumerateFiles("*", EnumerationOptions)` so Windows reads file sizes directly during directory enumeration (`IgnoreInaccessible = true`).
- Replaced `TimeRegex` (`(\d{6})`) with zero-allocation `ReadOnlySpan<char>` parsing requiring `HHmmss` immediately after the date (supporting optional `_`/`-` and trailing milliseconds).
- Resolved `config.json` and `sync_state.json` from the same directory (checking CWD first, then `AppContext.BaseDirectory`), and removed `CopyToOutputDirectory` for `config.json` from `SansCloud.Media.csproj`.
- Case-insensitive `DeviceName` matching and proper disposal of unselected `MediaDevice` instances in `DeviceConnector.cs` and `ConfigWizard.cs`.
- Aligned default `DeviceRootPath` in `ConfigWizard.cs` to `\Internal shared storage\` (with Italian Android example note).
- Cleaned legacy executables from `bin/` (`SansCloud.exe`, `test01.exe`) and rebuilt on `net11.0-windows`.

### Fixed
- Fixed `_createdDirs` caching order so directories are recorded only *after* `Directory.CreateDirectory` succeeds, using thread-safe `ConcurrentDictionary`.
- Aborts the MTP producer loop via `CancellationTokenSource` when the writer channel or large-file streaming hits a fatal disk error (`DirectoryNotFoundException`, disk full/not ready/device removed).
- Made `StateManager.WriteState` atomic (`.tmp` → `File.Move` with overwrite and `.tmp` cleanup on failure).
- Validated that every `ImportantFolders` entry starts with `DeviceRootPath` before scanning.
- Renamed `todo.txt` to `TODO.md` and formatted it as GitHub Flavored Markdown with checklists.
- Translated `README.md`, `CHANGELOG.md`, and `todo.txt` to English only, added Windows-only prerequisite details, and added a note in `README.md` stating that parts of the project were vibecoded.

## [0.9.0-beta] - 2026-12-24

### Added
- **Repository banner & app icon:** added `SansCloud.svg` (embedded in `README.md`), `SansCloud-icon.svg` (simplified square icon source), and multi-resolution `SansCloud.ico` (16/32/48/256 px) wired into `SansCloud.exe` via `<ApplicationIcon>`.
- **EXIF / QuickTime metadata reading (`MediaMetadataHelper.cs`)** using `MetadataExtractor 2.10.0`: sets `CreationTime` and `LastWriteTime` from the original capture date (falling back to the date in the filename).
- **MIT License (`LICENSE`)** and GitHub Actions workflow (`.github/workflows/release.yml`) to build and publish the standalone `win-x64` executable automatically on `v*` tags.
- **Per-folder checkpoints (`LastSyncByFolder`)** in `sync_state.json`: each folder that completes with zero errors immediately persists its UTC timestamp; newly added folders in `config.json` automatically start from scratch (`DateTime.MinValue`).
- **First-run console wizard (`ConfigWizard.cs`):** when `config.json` is missing, guides the user through MTP device discovery, destination folder selection, and folders to synchronize.
- **Standalone Windows publish profile** (`Properties/PublishProfiles/win-x64.pubxml`) to build a self-contained single-file `win-x64` executable.
- `config.example.json` template without personal data.

### Changed
- Project, solution, and CI artifact renamed to `SansCloud` (`SansCloud.csproj`, `SansCloud.sln`, `SansCloud-win-x64`).
- `FileSynchronizer`: per-folder async pipeline using `System.Threading.Channels.Channel`, direct disk streaming for files `>= 50 MB`, atomic `.tmp` -> `File.Move` writes, guaranteed flush on USB disconnect, `[GeneratedRegex]`, per-folder local index, and created-directory cache.
- `SyncResult`: thread-safe counters (`Interlocked` / `Volatile.Read`) updated only after writes succeed.
- `StateManager` / `SyncState`: replaced global `LastSyncTimestamp` with `LastSyncByFolder`.
- `.gitignore`: excluded `config.json` and `sync_state.json` from version control.

### Fixed
- Conditioned `config.json` on `Condition="Exists('config.json')"` in `SansCloud.csproj` so clean CI/CD builds and publishes succeed without gitignored local files.
- Compare `.Date` only when a filename contains a `YYYYMMDD` date without a time component (e.g., `IMG-YYYYMMDD-WAxxxx.jpg`), preventing skipped files created later the same day after an earlier sync.
- Guaranteed `MemoryStream` disposal on `DownloadFile` errors.
- Added `lock` in `WriteColored` to prevent interleaved console colors.
