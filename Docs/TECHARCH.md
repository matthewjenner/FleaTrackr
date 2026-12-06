# FleaTrackr - Technical Architecture

## Shape

Two source projects mirroring the PlexTool/Klakr split:

- **FleaTrackr.Core** - pure, deterministic, fully unit-tested. Holds domain models, the network
  contract `ITarkovApi` (interface only), and all decision logic: profit math (`ProfitCalculator`),
  flip ranking (`FlipFinder`), alert evaluation (`AlertEvaluator`), and refresh scheduling policy
  (`RefreshPolicy`). No Avalonia, no HttpClient, no filesystem.
- **FleaTrackr.App** - the Avalonia UI plus all I/O: `TarkovApiClient` (the real `ITarkovApi` over
  HttpClient + the tarkov.dev JSON API), the JSON stores, the refresh scheduler, alert surfacing, and Velopack.

This keeps every non-trivial rule testable against an in-memory `ITarkovApi` fake with no live API.

## API layer (P1, moved to the JSON API in v1.1)

`TarkovApiClient` reads the tarkov.dev **JSON API** (`https://json.tarkov.dev`) with plain GETs over
a single pooled, decompressing `HttpClient`. (It originally posted GraphQL to
`api.tarkov.dev/graphql`; tarkov.dev put that API in maintenance mode, it suffered outages, and the
JSON API is its replacement.) The JSON API serves whole datasets per game mode, so the client keeps
an in-memory snapshot per mode:

- **Market snapshot** from `{mode}/items` + `items_en` (names are translation keys) + `traders` +
  `traders_en`. Search (case-insensitive substring of name/short name, as GraphQL did), id
  lookups, watchlist batches, and Flip Finder pages are answered from it.
- **Trades snapshot** from `barters`, `crafts`, `hideout` + `hideout_en`, indexed by produced and
  consumed item, with stack items resolved against the market snapshot (so they carry prices).
- **HistoricalPricePoint** from `{mode}/prices/{id}` (whole history, trimmed locally; 404 = none).

`TarkovDataMapper` maps DTOs to Core models and synthesizes the "Flea Market" vendor offers the
JSON API lacks, by the same rule tarkov-api used: flea sell = `lastLowPrice`, flea buy =
`avg24hPrice` else `lastLowPrice`, skipped for `noFlea` items.

Resilience and politeness: each URL is cached with its ETag and revalidated with `If-None-Match`
(item list at most every 15s, slow datasets every 10 min), so an unchanged refresh is an empty 304.
Concurrent callers share one load. 429 / 5xx -> exponential backoff retry; other failures surface
the API's own error message.

## Farm Finder (v1.2)

`FarmScanner` (App) runs a background loop: every 10 minutes it takes the barter and food/drink
items that can go on the flea (~340) from the market snapshot, refreshes any price history older
than 2 hours (`/{mode}/prices/{id}`, 300ms apart), and asks `SpikeDetector` (Core, pure) for a
verdict per item, using the snapshot's lowest listing as the live reading. Quest demand comes
from `/{mode}/tasks` hand-in/find objectives. New spikes raise `SpikeDetected` once; `FarmAlertStore`
remembers them across restarts, and a spike only ends after 12 hours unflagged, so a price
hovering near the line does not re-notify. `App` turns `SpikeDetected` into the same toast + tray
tooltip as watchlist alerts.

`SpikeDetector`: normal = median of daily-median lowest prices over days 3-32 back (daily medians
make it independent of the history's sampling rate, which is daily before October 2026 and
2-hourly after); flag when the latest readings are >= multiple x normal for `ConfirmReadings` in a
row and the item usually has >= `MinTypicalOffers` listings. The spike's start tolerates a lone low
reading. Trend: Cooling at <= 75% of peak, Rising at >= 110% of six hours ago, else Holding.

## Non-blocking refresh (P3)

`RefreshScheduler` (App) owns one lightweight `PeriodicTimer`-driven loop per watchlist item, all
off the UI thread. On tick it asks `RefreshPolicy` (Core, pure) which items are due, coalesces
them into one batched lookup, then marshals results back via `Dispatcher.UIThread.Post(...)`
before raising `PropertyChanged`. `AlertEvaluator` (Core, pure) converts each new snapshot into
zero or more triggered alerts; `AlertService` (App) surfaces them (in-app highlight/banner in v1).

## Persistence & crash-safe state

Three plain-JSON stores under `%APPDATA%\FleaTrackr\`, all writing via `AtomicJson` (serialize to
`*.tmp`, then `File.Move` overwrite - atomic on one volume):

- `settings.json` (`SettingsStore`) - non-secret defaults.
- `watchlist.json` (`WatchlistStore`) - pinned items, per-item intervals, alert rules.
- `session.json` (`SessionStore`) - UI state (active tab, window geometry, game mode, last search +
  selection). Writes are **debounced (~1s after the last change)** rather than only on close, so a
  hard crash still leaves the last committed state on disk. Startup rehydrates from it; a
  missing/invalid file falls back to defaults and is logged, never fatal.

No secrets store: the API is unauthenticated, so nothing sensitive is ever persisted.

## UI

MVVM via CommunityToolkit.Mvvm source generators, compiled bindings on. Shell = `DockPanel`
(update banner, app header with the PVP/PVE toggle bound to `AppHost.GameMode`, `TabControl`).
`AppHost` is the composition root; ViewModels take it and never touch stores or the API client
directly beyond what `AppHost` exposes.

## Build, test, release

.NET 10, `Directory.Build.props` single `<VersionPrefix>`. `dotnet test` runs xUnit v2 (Core) and
headless Avalonia xunit v3 (App). CI (`release.yml`, P6) reads the version on push to `main`,
publishes win-x64 self-contained, packs with Velopack (`vpk`), and cuts a GitHub release, skipping
if the tag already exists. The in-app updater uses an unauthenticated Velopack `GithubSource`, so
the repo must be public.
