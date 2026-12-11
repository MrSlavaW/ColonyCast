# ColonyCast — capability audit & global rework roadmap

Snapshot date: 2026-12-11. Basis: live catalogue in the dev server DB
(channel 98028587, core-only RimWorld 1.7) + source scan of `Source/ColonyCast`.

## 1. What exists today

### Mod (RimWorld side)
- 1161 registered commands: 44 hand-written `Action` subclasses + generators
  (ThingDef items/weapons/apparel/animals by subcategory, weather,
  game conditions, inspirations, mental breaks, hediffs, tame/untame animals).
- Poller: GET command/list every 30 s → execute on game tick; per-action
  exception isolation; unknown-hash drop.
- Settings: secret, server URL, silver rate, store item price/cooldown editor.

### Server (EBS)
- Mod contract (auth/JWT, catalogue, queue, options, loyalty config) — SQLite persisted.
- Extension API: JWT verify, pairing secrets, polls, loyalty balances with lazy
  accrual, store purchases with local/global cooldowns.
- Dev endpoints (`/dev/*`) for local testing.

### Extension (viewer/broadcaster surfaces)
- Panel (below player), Overlay (star toggle + anchored window), Config
  (pairing secret), Live Config (poll creation from mod catalogue).
- Poll voting (1 vote per viewer, changeable), store search/category chips,
  affordable-only filter, quantity stepper, purchase cooldown UI.
- Updates via polling (panel/overlay every 5–15 s). No PubSub yet.

## 2. Catalogue audit (1161 commands, by category)

| Category | Count | Zero-cost | Notes |
|---|---:|---:|---|
| Item | 210 | 0 | priced by market value |
| Furniture | 179 | 0 | priced |
| Apparel | 111 | 0 | priced |
| Untame Animals | 107 | 0 | priced |
| Tame Animals | 107 | 0 | priced |
| Meat | 87 | 0 | cheap (1–40) |
| Consumables | 87 | 0 | cheap (1–40) |
| Ranged Weapons | 46 | 0 | priced |
| Game Condition | 38 | 38 | poll-oriented, free |
| Mental Break | 33 | 33 | poll-oriented, free |
| Event | 31 | 31 | poll-oriented, free |
| Leather | 27 | 0 | cheap |
| Weather | 24 | 24 | poll-oriented, free |
| Melee Weapons | 23 | 0 | priced |
| Health effect | 14 | 14 | poll-oriented, free |
| Drugs | 14 | 0 | priced |
| Colonist State | 8 | 0 | priced (300) |
| Metals | 7 | 0 | cheap |
| Orbital | 4 | 4 | poll-oriented, free |
| Colonists | 4 | 0 | 1000–4000, aspirational |

Total zero-cost: **144**, all in poll-oriented categories.

## 3. Problems found (input to rework)

1. **Free store exploits**: poll-oriented effects (144) are buyable in the store
   for 0 silver, bounded only by cooldowns. No per-command store/poll flags exist.
2. **Silver economy defaults**: new channels start at 10 silver / 2 min
   (300/hour) while colonists cost 1000–4000 — first colonist ≈ 3–13 hours.
   Sane default needs revisiting (proposal: 50–100 / 2 min).
3. **No enable/disable curation**: streamer cannot hide a command from polls
   or store; price editing only via the cramped in-mod editor window.
4. **No descriptions/icons in store payload**: catalogue stores descriptions,
   but `/twitch/store` returns only name/category/cost.
5. **Action robustness unknown**: 34 `Find.CurrentMap` usages and 47
   Rand/random usages across actions/managers — every-action behaviour on a
   clean game (and MP desync risk from local Rand) is not yet verified by a
   full-matrix test. Known upstream issue: drop pods damaging roofs (#47).
6. **Localization**: mod UI strings and hand-written action names/descriptions
   are English-only; def-generated names follow the game language.
7. **No realtime push**: poll/balance updates are polled (5–15 s).
8. **No viewer identity**: balances keyed by opaque ID; game notifications show
   `U…` instead of Twitch usernames (Identity Link not enabled yet).
9. **No tests in repo**: smoke scripts live outside the repo (temp scripts).

## 4. Rework workstreams

### W1 — Catalogue curation (mod + server)
- Add store/poll enabled flags per command (defaults by category:
  Event/Weather/Game Condition/Mental Break/Health effect/Orbital = poll-only;
  priced categories = store+poll).
- Server filters `/twitch/store` accordingly; `/twitch/commands` (polls) keeps
  poll-enabled set. Streamer overrides via mod Items editor later (W5).
- Decide new-channel silver rate default; keep streamer-editable in mod.
- Acceptance: store contains no zero-cost poll effects; poll catalogue unchanged;
  existing DB channels migrate by category defaults.

### W2 — PubSub realtime (extension + server)
- EBS publishes poll create/vote/close and store purchases over Twitch PubSub
  (1 msg/s/channel budget: coalesce vote updates).
- Panel/overlay subscribe via `Twitch.ext.listen('broadcast', …)`, keep polling
  as fallback.
- Acceptance: vote in one window updates others in <1 s.

### W3 — Identity Link + usernames
- User enables Request Identity Link in console capabilities.
- Server keys balances by user_id when present (merge from opaque), resolves
  display names via Helix (app token signed with extension secret), caches in DB.
- Game notifications use resolved names (`boughtBy`).
- Acceptance: purchase notification shows Twitch username.

### W4 — Action safety & QA on clean game
- Automated every-action smoke in RimWorld quicktest (inject via dev queue in
  batches, collect log errors per action; core-only first).
- Fix failures; drop-pod roof-safe spawning; audit Rand usage for MP sync.
- Acceptance: full 1161-action run with zero unhandled errors (or explicit
  allow-list with reasons).

### W5 — Mod UX & localization
- Settings window: connection card, pairing guidance, test-connection button.
- Items editor: search, category filter, bulk enable/disable, price presets.
- RU localization for mod UI strings (Keyed en/ru); action display names stay
  def-driven.
- Acceptance: streamer can pair and curate store without reading docs.

### W6 — Release engineering
- Repo tests (server smoke + unit), prod deployment on Oracle micro
  (systemd, Caddy TLS, DuckDNS, prod config without dev endpoints, DB backups).
- Extension assets (icon PNGs, screenshots), Privacy/Terms pages, review
  submission; Workshop item; SemVer/release packaging.
- Acceptance: public install path works from a clean machine.

## 5. Explicitly out of scope for now

- Channel Points module (far future; needs Affiliate test channel).
- Bits purchases in extension.
- Chat-command triggers.
- Non-core modpack compatibility (after W4 on clean game).
