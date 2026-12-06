# FleaTrackr - Workplan (living build tracker)

The single source of truth for build progress: current phase, what is done, what is next, and the
decisions log. Update it as each phase lands.

## Current status

- **Phase:** All phases (P0-P6) complete + Tier 1 and Tier 2 polish done. 59 tests (32 Core,
  27 App), all green, 0 warnings. App launches clean.
- **Tier 1:** net-of-fee profit (`FleaFee`), Settings tab, flea-level awareness.
- **Tier 2:** richer price chart + 7/30/90-day range; Search/Flip sorting + Flip direction filter;
  Flip min-profit session restore; barter/craft "used in" + per-input breakdown (one combined
  `GetItemTradesAsync` query); system-tray + close-to-tray + in-window alert notifications.
  Boundary: true OS toasts when fully hidden are deferred (need packaged-install context).
- **Version:** `Directory.Build.props` is at 1.0.0 (unreleased). Tiers 1-2 are folded into 1.0.0;
  run `Scripts/bump-version.sh Minor` to cut them as a separate release.
- **Remaining before first release:** the GitHub repo must be **public** and have at least one
  release for the in-app updater to work; push to `main` triggers `release.yml` (after a version
  bump). Remaining polish is tracked in `polish-backlog.md` (Tier 3).

> Durable conventions and gotchas (Avalonia 12 API differences, the build file-lock, window-geometry
> handling, CI action pinning) live in `CLAUDE.md`, not here - this file is a phase tracker.

## Phases

- [x] **P0 - Repo + skeleton.** `git init` + `origin` remote, `.gitignore`, `FleaTrackr.slnx`,
  4 projects (App, Core, Core.Tests, App.Tests), `Directory.Build.props` versioning,
  `AtomicJson` + `SettingsStore`/`AppSettings`/`AppPaths`/`AppVersion`, `AppHost` with the PVP/PVE
  game-mode state, and a runnable Avalonia shell (`MainWindow` with the economy toggle, update
  banner, and five stubbed tabs). Scripts `run.sh` + `bump-version.sh`. Headless shell test.
- [x] **P1 - API layer.** `ITarkovApi` + models (`Item`, `PriceSnapshot`, `VendorPrice`, `ItemStack`,
  `Barter`, `Craft`, `HistoricalPricePoint`) in Core; `TarkovApiClient` (GraphQL over HttpClient,
  typed `gameMode` variable, 429/5xx exponential backoff, short-TTL `ItemCache`) + wire DTOs in App,
  wired into `AppHost.Api`. Tests: `FakeTarkovApi` in-memory fake, Item/PriceSnapshot price logic
  (Core), and offline client mapping/mode/retry via a stub HttpMessageHandler (App).
- [x] **P2 - Search tab.** Debounced search box -> results list (name, flea sell, colored 48h
  change) -> detail pane (icon via `ImageLoader`, 7-day `Sparkline`, full price breakdown, min flea
  level, wiki link). Economy toggle re-queries + repriced detail. `PriceFormat` (Core),
  `SignToBrushConverter`, `ItemRowViewModel`. Tests drive the VM through the real client + stub HTTP.
  (Add-to-Watchlist button deferred to P3, where the watchlist model lands.)
- [x] **P3 - Watchlist + non-blocking refresh + alerts + session restore.** Core: `AlertRule`/
  `AlertKind`, edge-triggered `AlertEvaluator`, pure `RefreshPolicy`, `WatchedItemConfig`,
  `TriggeredAlert`. App: `RefreshScheduler` (one background loop, batched due-item fetches off the
  UI thread, `TickAsync` testable), `WatchlistService` (persist + scheduler + events),
  `WatchlistStore`, `SessionStore` (debounced, atomic, crash-safe) + `SessionState`. UI: Watchlist
  tab (per-row live price/trend, editable cadence dropdown, inline alert editor, alert feed),
  Add-to-Watchlist on Search, window-geometry + tab + query/selection + mode restore wired through
  `MainWindow`. Tests: RefreshPolicy, AlertEvaluator, RefreshScheduler ticks, WatchlistService
  persistence, SessionStore/WatchlistStore round-trips.
- [x] **P4 - Barters & Crafts.** Core `ProfitCalculator` + `TradeCost` (input = cheapest acquisition
  across flea/traders, output = flea sell then best trader; null if any leg unpriced). Tab: item
  picker -> profit-ranked barter and craft lists (`TradeRowViewModel` with cost/value/profit/ROI,
  crafts add duration + profit/hour). Tests: ProfitCalculator (Core), trade load + ranking (App).
- [x] **P5 - Flip Finder.** Core `FlipFinder` + `FlipOpportunity` (trader-buy < flea-sell, and flea
  < trader-sell), ranked by profit with a min-profit floor. API `GetItemsPageAsync` (paged). Tab: a
  bounded (`MaxItems` 2000, `PageSize` 200), cancellable, progress-reporting scan with a min-profit
  input; results table (item, direction, buy, sell, profit, ROI) flags flea-sale rows as gross of
  the market fee. Tests: FlipFinder ranking/min (Core), scan + ranking (App).
- [x] **P6 - Polish.** Real app icon (built from the user's PNG via ImageMagick, multi-resolution).
  Velopack `UpdateService` (hourly GitHub poll, skip/dismiss/install) wired into `AppHost` +
  the main-window banner (Install/Skip/Later). `.github/workflows/release.yml` (version-gated,
  Velopack `vpk pack`, idempotent). README written; CLAUDE.md finalized.

- [x] **v1.1 - Sweet-spot listing price.** Core `SweetSpot` (pure): `FeeUnits`/`NetUnits`/
  `PeakRatio` in base-value units (ternary search, bound widened only for >90% discounts; null at
  100%), `Calculate` -> `SweetSpotResult` (peak, 2% flat band by bisection, min(ceiling, peak)
  recommendation + `RecommendationReason`, considered-price shortfall, stack totals, ladder),
  `Curve` samples. App: `SweetSpotViewModel` section in the Search detail pane, `NetCurveChart`
  control, `FeeDiscountPreset` dropdown in Settings over the existing `FleaFeeReductionPercent`.
  Tests: reference values, discount monotonicity, ceiling logic (Core); prefill/parse/warning (App).

- [x] **v1.1 - Move off GraphQL to the tarkov.dev JSON API.** GraphQL (`api.tarkov.dev/graphql`) was
  returning 422 "GraphQL server unavailable" while the site worked; tarkov.dev now labels it a
  legacy API in maintenance mode and points to `json.tarkov.dev`. `TarkovApiClient` rewritten over
  per-mode dataset snapshots (ETag-revalidated, shared load), `TarkovDataMapper` added (names via
  `_en` translation files, flea offers synthesized by tarkov-api's own rule), `ItemCache` removed.
  `ITarkovApi` unchanged, so no VM/Core changes. Tests: client rewritten against a path-routed
  HTTP stub (mapping, noFlea, search, PVE paths, ETag revalidation, trades, history window,
  error text, 429 retry).

- [x] **v1.1 - Real flea fee.** The sweet-spot formula supplied with the feature request had no
  real source (hard-coded 0.03 rates). Fee rates now come live from the game config
  (`GetFleaFeeRatesAsync`; 0.05 / 0.05 in October 2026), `FleaFee` is the single fee
  implementation (stack rounded once, discount before rounding), `SweetSpot` delegates to it, and
  Flip Finder / Barters pass the live rates. Discount presets follow the published rule
  30% x (1 + Hideout Management / 100): None / 30% / 45.3% / custom. At live rates the sweet spot
  is ~51.5x base value (was ~108x at 0.03).

- [x] **v1.2 - Farm Finder.** Core `SpikeDetector` (+ rules/signal/trend) with tests replaying real
  October histories (WD-40, PAID, a figurine) from `Fixtures/`. App `FarmScanner` (background
  loop, paced history refresh, live check, quest demand, notify-once with 12h hysteresis via
  `FarmAlertStore`), `ITarkovApi.GetQuestDemandAsync`, `Item.Types`, nullable history offer
  counts. New Farm Finder tab (rows, status/progress, "Price it" -> Search), Settings multiple +
  notification toggle, toast like watchlist alerts. Tests: detector (real + synthetic), scanner,
  VM, shell.

## Decisions log

- **No official EFT API exists** -> use the community tarkov.dev GraphQL API
  (`https://api.tarkov.dev/graphql`), unauthenticated, ~60 req/min soft limit, Cloudflare-cached,
  PVP/PVE via `gameMode` ("regular"/"pve").
- **No secrets store / DPAPI** (unlike PlexTool): the API needs no credentials, so FleaTrackr
  persists only plain JSON. All three stores write via `AtomicJson` (temp + move) for crash safety.
- **Avalonia pinned to 12.0.5** (latest stable, verified July 2026); whole Avalonia family moves
  together. **FluentAssertions pinned 7.x** (8.x is a paid license).
- **2026-10-31 dependency refresh**: Avalonia 12.0.5 -> 12.1.4, Velopack/vpk 1.2.0 -> 1.2.161,
  Test SDK 18.11.0, xunit.runner.visualstudio 4.0.1, coverlet 10.1.0. FluentAssertions 7.2.2
  replaced by **AwesomeAssertions 9.6.0** (Apache-2.0 fork, as in Updatr). **xunit.v3 held at
  3.2.2**: Avalonia.Headless.XUnit 12.1.4 breaks on xunit.v3 4.x. Core.Tests stay on xunit v2
  2.9.3 (latest v2).
- **2026-12-06 dependency refresh**: `global.json` added (SDK 10.0.100, rollForward
  latestFeature, no prerelease) so the repo stays on the .NET 10 LTS; CI `setup-dotnet` reads it.
  Avalonia 12.1.4 -> 12.2.1, Test SDK 18.12.0, xunit.runner.visualstudio 4.0.2, coverlet 10.1.1.
  xunit.v3 still held at 3.2.2: Avalonia.Headless.XUnit 12.2.1 still depends on xunit.v3 3.2.2.
- **2026-10-31 sweet spot**: the discount setting reuses `FleaFeeReductionPercent` (already
  persisted and used by Flip Finder / Barters) rather than adding a second one; presets None / 30%
  (Intelligence Center 3) / 45% (+ high Hideout Management) / custom. `FleaFee` is left as-is so
  existing profit numbers do not move; a test pins the two to the same fee.
- **Game mode** is session state on `AppHost` (toggle without rewriting settings each flip), with
  the persisted default in `AppSettings.GameMode`.
- **Placeholder icon** copied from PlexTool for P0; replaced with a FleaTrackr icon in P6.
- **2026-10-31 JSON API**: snapshot rather than per-request calls because the JSON API only serves
  whole datasets; search runs locally (sub-millisecond after the first ~0.5s load). Flea offers
  reproduce GraphQL's semantics exactly so alerts, flips, and profit numbers do not shift.
- **2026-10-31 flea fee provenance**: rates = live game config via tarkov.dev's data manager
  (`communityItemTax / 100`), confirmed in its source. Formula shape = tarkov.dev's calculator,
  which matches SPT's server reimplementation; SPT predates 1.0, so neither is confirmed for 1.2.
  Rounding differs between them (tarkov.dev: ceil before discount; SPT: round after) - we round
  after, an unverified choice worth at most a rouble or two. Verify against in-game fees.
- **2026-10-31 in-game verification**: the user read fees from the 1.2 listing window (no
  discount). Bolts and Pliers at, below, and far above base value, and a 3-Dry-fuel pack, all
  match `FleaFee` exactly. 11,209 for a raw 11,209.33 rules out tarkov.dev's round-up, so fees
  round to nearest. The listing box takes the pack total. Recorded in
  `InGameFeeObservationTests`. Still unverified: the hideout discount rule.
- **2026-11-02 Farm Finder thresholds** (backtest of all 336 flea-tradeable barter/provisions
  items, October 2026): plain 2x flagged 131 items on daily prices / 282 on single readings.
  Using the lowest listing (not the average), 2 confirming readings, and >= 10 typical offers,
  2x still flagged ~67 items Oct 1-28; 2.5x flagged 27 (about one a day, several of them early
  movers for the same quest) and caught WD-40 ~2h after its Oct 29 onset and PAID at its next
  reading after a 14h data gap. The Oct 29-31 cluster was the Fuel Shortage quest's hand-in list
  (soap, shampoo, rat poison, WD-40, PAID, bleach...) - real demand, not noise. Default 2.5x,
  user-adjustable.
- **2026-11-02 spike hysteresis**: WD-40 dipped below 2.5x for single readings on Nov 2, which
  restarted the spike and would have re-notified. The spike start now skips a lone low reading,
  and a notified spike only ends after 12h unflagged.
