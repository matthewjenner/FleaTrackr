# FleaTrackr

Windows Avalonia (.NET 10) desktop app for tracking Escape from Tarkov flea-market data: search
items and prices, keep a watchlist with per-item refresh and price alerts, compute barter/craft
profit, and find flip/arbitrage opportunities. There is **no official EFT flea market API**
(Battlestate withholds one to deter bots), so FleaTrackr uses the community **tarkov.dev JSON
API** at `https://json.tarkov.dev` - free, no API key. (tarkov.dev's GraphQL API is in maintenance
mode; FleaTrackr moved off it in v1.1 - do not go back.) The
project template (layout, versioning, Velopack auto-update, release CI) is lifted from the user's
PlexTool/Klakr apps - keep the three broadly in step.

See `Docs/DESIGN.md` for product detail, `Docs/TECHARCH.md` for architecture, and
`Docs/workplan.md` for the living build tracker (current phase, what is done, decisions log).
This file is the quick orientation - read it first.

## Stack

- .NET 10 (LTS), C# - `global.json` locks the SDK to the 10.0 major (latestFeature, no prerelease)
- Avalonia 12 (UI) - pinned to the 12.x line (currently 12.2.1); the whole Avalonia package
  family (Desktop, Fluent, Inter, DiagnosticsSupport) must move together.
- CommunityToolkit.Mvvm (MVVM source generators)
- Velopack (in-app update check + release packaging via the `vpk` CLI in CI)
- System.Text.Json (settings / watchlist / session serialization)
- xUnit + AwesomeAssertions (tests; xunit.v3 held on 3.x - see Gotchas)

## Layout

```
Src/FleaTrackr.Core/     Pure logic, no UI/HTTP/IO. Fully unit-tested.
   Models/               GameMode, Item, PriceSnapshot, VendorPrice, ItemStack, Barter, Craft,
                         HistoricalPricePoint; ITarkovApi (network contract as an interface)
   Pricing/              PriceFormat, ProfitCalculator/TradeCost, FlipFinder/FlipOpportunity,
                         FleaFee, SweetSpot (net-maximizing list price, flat band, ladder)
   Market/               SpikeDetector/SpikeRules/SpikeSignal (items selling far above normal)
   Watchlist/            AlertRule/AlertKind, AlertEvaluator, RefreshPolicy, WatchedItemConfig
Src/FleaTrackr.App/      Avalonia app + all I/O.
   Services/             AppHost (composition root), AppPaths, AppSettings, SettingsStore,
                         AtomicJson (crash-safe temp+move writes), TarkovApiClient + DTOs +
                         TarkovDataMapper, ImageLoader, WatchlistStore, WatchlistService, RefreshScheduler,
                         SessionStore/SessionState, UpdateService, AppVersion,
                         FarmScanner (background spike watch) + FarmAlertStore
   Controls/             Sparkline (custom-drawn price history), NetCurveChart (sweet-spot curve)
   Converters/           SignToBrushConverter, AlertHighlightConverter
   ViewModels/           MainWindow + one per tab, row VMs, ViewModelBase
   Views/                MainWindow + one View per tab
Tests/FleaTrackr.Core.Tests/   xUnit (v2) for Core, against an in-memory ITarkovApi fake.
Tests/FleaTrackr.App.Tests/    Headless Avalonia (xunit v3) - VM/client/store/scheduler tests.
Docs/                    DESIGN.md, TECHARCH.md, workplan.md.
Scripts/                 run.sh (clean+build+run), bump-version.sh.
.github/workflows/       release.yml - reads Directory.Build.props, ships via Velopack.
Directory.Build.props    Single source of truth for the app version.
```

## Build & run

```bash
dotnet restore
dotnet build
dotnet run --project Src/FleaTrackr.App
dotnet test

./Scripts/run.sh            # clean + build + run (optional: Debug|Release arg)
```

## Core principle: Core stays pure, App does I/O

`FleaTrackr.Core` computes and decides but never touches the network or disk. It defines
`ITarkovApi` as an interface only; `FleaTrackr.App` provides the real `TarkovApiClient` (JSON
API over HttpClient) and executes against it. Profit math, flip ranking, alert evaluation, and
refresh scheduling logic live in Core so they are testable with an in-memory `ITarkovApi` fake and
no live API. Do not pull Avalonia, HttpClient, or filesystem calls into Core.

## The tabs (Search | Watchlist | Barters & Crafts | Flip Finder | Farm Finder | Settings)

Settings hosts the player flea level, the fee discount, default refresh cadence, default Flip
Finder min-profit, the Farm Finder multiple and notification toggle, and "open config folder".
Farm Finder's "Price it" opens an item in Search (`SearchViewModel.ShowItem`) for the sweet spot. `TabCount` in `MainWindowViewModel` must stay in
step with the tabs (it clamps the restored tab index).

The shell is a `DockPanel`: update banner docked top, an app header with the **PVP/PVE economy
toggle** (bound to `AppHost.GameMode` - changing it re-queries the active tab), then a `TabControl`.
New tab = wiring points: a `ViewModel`, a `View` (+`.axaml.cs`), a property on
`MainWindowViewModel`, and a `<TabItem>` in `MainWindow.axaml`.

## API integration (tarkov.dev JSON API)

- Base `https://json.tarkov.dev/`, plain GETs, no auth; `https://json.tarkov.dev/endpoints` lists
  them. Paths are per game mode: `{regular|pve}/items`, `/traders`, `/barters`, `/crafts`,
  `/hideout`, `/prices/{itemId}` (see `GameMode.ToApiValue`).
- Endpoints return **whole datasets**, not query results. `TarkovApiClient` keeps an in-memory
  snapshot per mode and answers search, id lookups, watchlist batches, and Flip Finder pages
  locally. It revalidates the item list at most every 15s (and the slow datasets every 10 min)
  with `If-None-Match`, so an unchanged refresh is an empty 304. The full item list is ~17 MB of
  JSON, ~1.4 MB brotli on the wire - keep `AutomaticDecompression` on.
- **Names are translation keys** (e.g. `"<id> Name"`), resolved via the sibling `<endpoint>_en`
  file. Trader, station, and item references are ids. `TarkovDataMapper` resolves both.
- There are **no "Flea Market" vendor entries** in the JSON API; `TarkovDataMapper` synthesizes
  them exactly as the GraphQL API did (from `the-hideout/tarkov-api` `datasources/items.mjs`):
  when the item is not tagged `noFlea` and has a `lastLowPrice`, flea **sell** = `lastLowPrice`
  and flea **buy** = `avg24hPrice` (else `lastLowPrice`). Trader offers come from
  `sellToTrader`/`buyFromTrader`. Use `priceRUB` to compare.
- `/prices/{id}` returns the item's whole history (Unix-ms timestamps); trim to the chart window
  locally. A 404 means no history.
- Retry 429s / 5xx with exponential backoff; surface the API's own error text otherwise.

## Non-blocking refresh (core UX requirement)

Each watchlist item refreshes on its **own adjustable cadence** via `RefreshScheduler`
(`PeriodicTimer` + `Task`, off the UI thread); results marshal back with
`Dispatcher.UIThread.Post(...)` before raising `PropertyChanged`. A fast 30s item must never block
a slow one or the rest of the app. `RefreshPolicy` (Core, pure) decides when an item is due and
batches due items; `AlertEvaluator` (Core, pure) turns each snapshot into triggered alerts.

## Persistence & crash-safe state (hard requirement)

All under `%APPDATA%\FleaTrackr\`, every write via `AtomicJson` (temp file + move) so a crash
mid-write never corrupts a file:
- `settings.json` (`SettingsStore`) - game mode default, refresh/alert defaults.
- `watchlist.json` (`WatchlistStore`) - pinned items + per-item interval + alert rules.
- `session.json` (`SessionStore`) - UI state for restore-on-reopen: active tab, window
  geometry, PVP/PVE mode, last search + selection. **Written debounced on change, not only on
  close**, so a hard crash still restores the last state. A missing/invalid file falls back to
  defaults and is never fatal.
- `farm-alerts.json` (`FarmAlertStore`) - Farm Finder spikes already notified ("mode:id" ->
  last seen), so a restart does not repeat a notification for a spike still running.
- No secrets/DPAPI store - FleaTrackr holds no credentials.

## Conventions

- **MVVM**: ViewModels never reference Views. Use CommunityToolkit.Mvvm `[ObservableProperty]` /
  `[RelayCommand]` source generators, not hand-rolled `INotifyPropertyChanged`.
- **ASCII punctuation only** in all UI text, code, comments, and docs. No em-dashes, en-dashes,
  or unicode ellipsis - write "-" and "...". The user notices AI-artifact punctuation.
- **US English spelling** everywhere (code, UI strings, comments, docs): color, behavior,
  canceled, labeled. Enforced by `UsEnglishConventionTests` (Core.Tests), shared verbatim with
  Updatr/Klakr - append words to its list, never rewrite it.
- **Compiled bindings** on (`AvaloniaUseCompiledBindingsByDefault`); give each `x:DataType`.
- **Threading**: API calls and timers run off the UI thread; marshal back via `Dispatcher.UIThread`
  before raising `PropertyChanged`.
- **Naming**: ViewModels end in `ViewModel`. Views end in `Window` or `View`.
- **Tooltips/hints**: give every input, meaningful label, column header, and action button a
  `ToolTip.Tip` explaining what it is and does, in plain language (assume no Tarkov jargon - e.g.
  "character (PMC) level", not "flea level"). New UI should follow suit.
- **Tests**: put decision logic in Core and unit-test it there (pure, no network); test App-side
  behavior against the in-memory `ITarkovApi` fake or a stub `HttpMessageHandler`, never the live
  API. View models take injectable seams (`ITarkovApi`, `Func<GameMode>`, `Func<AppSettings>`,
  `TimeProvider`) so tests need no `AppHost`. In App tests (xunit v3) pass
  `TestContext.Current.CancellationToken` to async calls to satisfy the xUnit1051 analyzer.
- **Keep the build at 0 warnings.** Warnings are treated as breakage, not noise.

## Releasing / versioning (identical to PlexTool)

- Version lives in `Directory.Build.props` as a single `<VersionPrefix>`.
- `./Scripts/bump-version.sh` (default Patch; pass `Minor`/`Major`) bumps it. Do this whenever a
  feature or behavior change is complete and will ship, ideally in the same commit. Do NOT bump for
  docs, comments, or refactors with no user-visible effect.
- Push to `main`: `.github/workflows/release.yml` reads the version, skips if the `vX.Y.Z`
  release already exists, else tests + publishes win-x64 self-contained + `vpk pack --packId
  FleaTrackr --mainExe FleaTrackr.App.exe` + creates the GitHub release. CI never commits.
- The repo MUST be public for the in-app update check (unauthenticated `GithubSource`) to work.
- **Workflow action pins must stay on a supported Node runtime.** Before adding or bumping any
  `uses:` in `.github/workflows/`, verify the current stable major rather than trusting memory -
  check the tag's `action.yml` (`runs.using`) or `gh api repos/<owner>/<repo>/releases/latest`.
  Majors pinned to Node 20 are deprecated and warn in CI. Current pins: `actions/checkout@v7` and
  `actions/setup-dotnet@v6` (both Node 24, verified 2026-10-31).
- The user handles all git adds/commits. `origin` is
  `https://github.com/matthewjenner/FleaTrackr.git`.

## Gotchas

- **AwesomeAssertions, not FluentAssertions**: FluentAssertions 8.x moved to a paid commercial
  license, so tests use AwesomeAssertions (Apache-2.0 fork of FA 7, same `.Should()` API,
  `using AwesomeAssertions;`), matching Updatr. Do not reintroduce FluentAssertions.
- **xunit.v3 held on 3.x**: Avalonia.Headless.XUnit 12.2.1 is still built against xunit.v3 3.2.2 and
  fails discovery (`MissingMethodException` in `AvaloniaFactDiscoverer`) on xunit.v3 4.x. Bump
  only once an Avalonia.Headless.XUnit release targets xunit 4.
- **Be a good API citizen**: never re-download a dataset without `If-None-Match`, and never
  fetch per item what the snapshot already holds. A watchlist of many fast-refresh items still
  costs one conditional request per refresh, not one per item. The Farm Finder is the one
  per-item fetcher: ~340 price histories, refreshed at most every 2h, spaced 300ms apart.
- **Farm Finder thresholds are backtested, not guessed.** Defaults (2.5x the 30-day median of the
  *lowest* listing, confirmed by 2 readings, items with >= 10 typical offers) come from replaying
  October 2026 across all 336 items; plain 2x flagged 2-3 noisy items a day. Spike tests replay
  real histories in `Tests/FleaTrackr.Core.Tests/Fixtures`. Re-run a backtest before changing them.
  `FarmScanner.Start()` is called by `App`, never by `AppHost`, so tests never hit the live API.
- **Flea price is not a vendor entry in the data**: read it from `Item.FleaSell`/`FleaBuy`, which
  the mapper synthesizes (see API integration). Do not read `lastLowPrice` directly for "flea sell".
- **Flea fee rates are live game data - never hard-code them.** `ITarkovApi.GetFleaFeeRatesAsync`
  serves `fleaMarket.sellOfferFeeRate`/`sellRequirementFeeRate` (game `RagFair.communityItemTax`
  / `communityRequirementTax`), 0.05 each in October 2026 (older builds: 0.03). `FleaFee` is the
  one fee implementation; `SweetSpot`, `FlipFinder`, and `ProfitCalculator` all go through it.
  Verified against in-game listing fees (1.2, 2026-10-31): formula, live rates, nearest-rouble
  rounding, and packs (the price box takes the pack total; fee rounded once). The Intelligence
  Center / Hideout Management discount is NOT yet verified. `InGameFeeObservationTests` holds the
  observed fees - they are ground truth; add to them, never "fix" them to match code. SPT data
  predates 1.0 and SPT is shut down - do not treat it as current.
- **Prices can be null** (item not currently on flea, or fresh wipe) - handle nulls in the UI.
- **Avalonia 12 API differences** (bite when following older samples): `TextBox.Watermark` is
  obsolete - use `PlaceholderText`; `IsVisible` does NOT coerce an int (e.g. a collection `Count`)
  to bool - expose an explicit bool property instead.
- **Kill any stray `FleaTrackr.App.exe` before rebuilding.** A still-running instance locks the
  output DLL and the build fails with MSB3021/MSB3027.
- **Window geometry is never persisted while minimized.** Windows reports a minimized window's
  position as (-32000,-32000); saving that restores the window off-screen. `MainWindow` skips
  persisting in the minimized state and ignores a restored position that is not on any connected
  screen (also covers a disconnected monitor).
