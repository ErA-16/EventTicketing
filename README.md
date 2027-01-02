# 🎟️ EventTicketing

**A ticketing platform built around one promise: never sell a ticket that doesn't exist.**

ASP.NET Core 10 · PostgreSQL · React 19 · Built for events in Lagos

🌐 [Live app](https://eventticketing-65x.pages.dev/)

<!-- Add a hero screenshot here: ![EventTicketing home](assets/home.png) -->

---

## Why I built this

Anyone who has watched a popular Lagos event go on sale knows the scene: tickets drop at noon, the site crawls, people pay and get nothing, and the organiser spends the night sorting out refunds.

I wanted to build the system that handles that moment properly. Not a CRUD app with a "tickets" table, but something where thousands of people can reach for the last few tickets at once and nobody pays for a ticket that doesn't exist.

Before I wrote any code I wrote a brief: who uses it, what each person can and cannot do, what the numbers look like at peak, and where it could break. The code followed the brief, not the other way around.

---

## What it does

**🎫 Attendees** browse events (no account needed), see live remaining stock, hold a ticket for 10 minutes, pay from a wallet, and keep their ticket with a unique code.

**🎪 Organisers** create events with ticket tiers and early-bird pricing, upload a cover image, submit for approval, then publish when ready, and check tickets in at the gate.

**🛡️ Admins** approve or reject events (with a reason), suspend events or organisers, and manage users. Exactly one account is the **main admin**: it cannot be demoted, receives platform commission, and is the only admin who can change the commission rate (10%–50%). Other admins act as moderators with read-only settings access.

**Publish flow (Option B):** admin approval is required, but approval does not auto-publish. The organiser publishes when ready. If an event is suspended and later unsuspended, it returns to Approved and the organiser publishes again. Once an event's start time has passed, it can no longer be suspended, unsuspended, or published.

### The life of a ticket

```mermaid
stateDiagram-v2
    [*] --> Held: Reserve (10 min hold)
    Held --> Paid: Pay from wallet
    Held --> Cancelled: Attendee cancels
    Held --> Expired: Time runs out
    Paid --> CheckedIn: Scanned once at the gate
```

---

## The hard parts, and how I handled them

### 🔒 Never oversell
Remaining stock is calculated, not stored as a counter I'd have to trust:

`remaining = quantity − paid − unexpired holds`

Reserving locks the ticket type's row, counts, and inserts, all in one transaction. In a k6 load test, 200 people going for one ticket produced exactly 1 success and 199 conflicts.

### 💸 Paying twice charges once
Payment requires an `Idempotency-Key`. Retry with the same key and you get the same ticket back. A failed payment doesn't burn the key, so a user can top up and try again.

### ⏱️ Holds expire on their own
A background job flips expired holds every minute. But stock maths ignores expired holds anyway, so correctness never depends on the job running. If the server sleeps for an hour, nobody sees wrong stock or stuck holds when it wakes up.

### 🔁 One scan per ticket
Check-in is a single conditional update (`WHERE CheckedInAt IS NULL`). Ten simultaneous scans of one code: one success.

### 🔑 Sessions that fail safely
Short-lived access tokens (15 min) plus rotating refresh tokens with an 8-hour idle limit and a 7-day absolute cap. Each refresh token works once: using it returns a new access token and a new refresh token and immediately revokes the old one (no grace window). Replaying a revoked refresh token revokes the whole session family. Suspending an organiser blocks their existing access tokens and refuses token refresh.

- **Two copies of the refresh token, two jobs:** the browser keeps the raw token in per-tab `sessionStorage` (`eventticketing.session.v1`) so it can present it again on refresh in that tab. Postgres stores only its SHA-256 hash in `RefreshTokens`, so a database leak does not hand out usable tokens.
- **How tokens are sent:** access tokens go in the `Authorization: Bearer <token>` header. Refresh and logout send the refresh token in the JSON body of `POST /api/v1/auth/refresh` and `POST /api/v1/auth/logout`.
- **Frontend contract:** refresh returns `{ token, refreshToken, expiresIn }`. The frontend stores the new `refreshToken` in `sessionStorage` and memory (isolated per tab), shares one in-flight refresh across concurrent requests in the tab, and clears the session (treating it as expired) if refresh fails or returns a malformed body.
- **Known trade-offs:** `sessionStorage` is readable by JavaScript, so XSS could steal tokens. Each tab has its own session, so different users can stay logged in simultaneously in separate tabs of one browser, and closing a tab ends that tab's login. Two tabs logged in as the **same** user and refreshing at the exact same moment are not coordinated, so the second counts as token reuse and signs that family out. Moving the refresh token to an `HttpOnly` cookie (browser-wide, so it trades away per-tab multi-account support) and adding active-session/device metadata are separate future hardening steps.

### 🚫 Suspension without rewriting data
Suspending an organiser sets one flag. Public queries hide their events. Nothing is looped and rewritten, and unsuspending is instant. Public list and detail also only show events with a future `StartsAt` (past events are hidden history, so their old `/events/{id}` link returns `404`). Admin and organiser screens only link to "Public page" / "View live" while an event is published **and** still in the future.

### 💼 Ticket money split and wallet rules
Every paid ticket moves money inside the **same database transaction** that debits the attendee and issues the ticket:

1. **Attendee** wallet is debited the full ticket price (`Purchase`).
2. **Main admin** wallet is credited the platform commission (`PlatformCommission`).
3. **Organizer** wallet is credited the net remainder (`TicketSale`).

- **Split math:** `commission = round(price × percent / 100, 2 decimals, AwayFromZero)` and `organizerNet = price − commission`, so the three legs always sum to zero and never lose a kobo to rounding. Zero-value legs are skipped (e.g. free tickets write no commission/sale rows). Credits run in a fixed order (organizer, then main admin) to avoid lock-order deadlocks.
- **Rate changes:** stored in a `PlatformSettings` singleton row (seeded at **10%**, allowed **10–50%** with up to 2 decimals). `GET /api/v1/admin/settings` returns `{ commissionPercent, isMainAdmin }` to any Admin; `PUT /api/v1/admin/settings/commission` is main-admin only and writes an `UpdateCommission` audit log row. A rate change affects **future** ticket payments only — paid sales and idempotent replays are never recalculated.
- **Funding and read-only roles:** `GET /api/v1/wallet` works for every role. `POST /api/v1/wallet/fund` is restricted to pure **Attendee** accounts at both the controller (`[Authorize(Roles = "Attendee")]`) and the service (rejects anyone who also holds `Organizer` or `Admin`, covering promoted admins whose old roles weren't removed). Organizer and Admin wallets are read-only in the UI and show `TicketSale` / `PlatformCommission` ledger entries.
- **Main admin invariants:** `AspNetUsers.IsMainAdmin` has a partial unique index (`WHERE "IsMainAdmin" = true`) so at most one account can hold it; migration backfills the original bootstrap admin. Demoting the main admin returns `409`, and `AdminUsers` UI shows a "Main admin" badge with demotion disabled.

---

## Decisions worth explaining

| Decision | Why |
| |---|---|
| | Stock is never cached | The event page is cached, then live stock is laid on top. A stale count can never cause an oversell. |
| | Modular monolith, not microservices | One person, one deployable. The layers keep it easy to split later. |
| | Roles live in Identity's tables | One source of truth instead of a role column that can disagree. |
| | Images in R2, not the database | The database keeps only the object key. Small database, cheap images. |
| | No refunds in the MVP | Refunds are a whole feature of their own. Out on purpose. |
| | Rate limits from day one | Login, sign-up, reserve, pay, wallet and check-in are all limited. |

---

## Architecture

```mermaid
flowchart LR
    Web["React 19 frontend"] -->|"REST /api/v1"| API["ASP.NET Core API"]
    API --> DB[("PostgreSQL<br/>events, ticket types, holds, orders, wallets")]
    API -. optional cache .-> Redis[("Redis")]
    API --> R2["Cloudflare R2<br/>event images"]
    API --> Job["Background job<br/>expires holds every minute"]
    Job --> DB
```

```text
EventTicketing.Domain          entities, enums, rules (depends on nothing)
        |
EventTicketing.Application     interfaces, DTOs, mapping, cache keys
        |
EventTicketing.Infrastructure  EF Core, Identity, Redis, R2, background jobs
        |
EventTicketing.Api             controllers, auth, rate limits, error shape
```

Dependencies only point inward. Every handled error comes back as `{ code, message, details }`, and stack traces never leave the server.

---

## Tech stack

| | |
|---|---|
| **API** | ASP.NET Core 10, EF Core 10, Npgsql, Mapperly, Asp.Versioning |
| **Auth** | ASP.NET Core Identity (GUID keys), JWT, rotating refresh tokens |
| **Data** | PostgreSQL (Neon), Redis (optional, safe fallback), Cloudflare R2 |
| **Frontend** | React 19, Vite, TypeScript, React Router 7, plain CSS |
| **Tests** | xUnit v3 integration + unit tests, Vitest, Playwright, k6 load tests |
| **Packaging** | Docker multi-stage build |
| **Hosting** | Render (API), Cloudflare Pages (frontend) |

---

## Run it locally

**You'll need:** .NET 10 SDK, Node.js 20+, PostgreSQL (or a Neon database). Redis and an R2 bucket are optional.

```powershell
# Backend
dotnet restore EventTicketing.slnx
dotnet build EventTicketing.slnx

# Secrets (run from the API project folder)
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<postgres-connection-string>"
dotnet user-secrets set "Jwt:Key" "<at-least-32-random-characters>"
dotnet user-secrets set "Seed:AdminEmail" "<admin-email>"
dotnet user-secrets set "Seed:AdminPassword" "<strong-password>"

# Database (Program.cs does not auto-apply migrations at startup)
$env:ASPNETCORE_ENVIRONMENT="Development"
dotnet ef database update --project EventTicketing.Infrastructure --startup-project EventTicketing.Api

# Run
dotnet run --project EventTicketing.Api/EventTicketing.Api.csproj --launch-profile http
```

```powershell
# Frontend
cd frontend
npm install
Copy-Item .env.example .env   # points at http://127.0.0.1:5276/api/v1
npm run dev
```

Seeding is opt-in and guarded:

| Variable | Default | Purpose |
|---|---|---|
| `Seed:AdminSeedEnabled` | `false` | One-time admin bootstrap; consumes an `AdminBootstrap` audit marker when no admin exists. |
| `Seed:AdminBootstrapOnlyWhenNoAdmin` | `true` | Blocks bootstrap once the marker exists. Never set to `false` in production. |
| `Seed:AdminEmail` / `Seed:AdminPassword` | — | Only needed to create the initial admin account. The password may remain if `Seed:AdminSeedEnabled=false`; deleting it is optional hygiene. |
| `Seed:DemoSeedEnabled` | `false` | Enables demo seeding at startup + hourly top-up. |
| `Seed:DemoOrganizerEmail` | — | Fixed demo organizer email. |
| `Seed:DemoOrganizerPassword` | — | Only needed to create a missing demo organizer. Remove after the organizer exists. |
| `Seed:DemoTopUpSpacingMonths` | `4` | Months between rolling demo events (`>= 1`); keeps at least 3 future published demo events. |

In Production, `ForwardedHeaders:KnownProxies` or `ForwardedHeaders:KnownIPNetworks` must be configured and `ForwardedHeaders:TrustAll=true` is rejected. Behind Render + Cloudflare, trust loopback, Render's internal `10.0.0.0/8` network, and Cloudflare's published IP ranges, with `ForwardedHeaders:ForwardLimit=3`, so forged `X-Forwarded-For` values are ignored.

---

## Verification

| Check | How to run | What it covers |
| --- | --- | --- |
| Backend | Build `EventTicketing.slnx`, then run `EventTicketing.Tests/bin/Debug/net10.0/EventTicketing.Tests.exe` (xUnit v3 executable; run sequentially against one DB) | Integration, concurrency, startup and unit tests against real PostgreSQL: auth, event lifecycle transitions and admin action audits, workflows, stock races, wallet races, attendee-only funding, main-admin commission settings and ticket money splits |
| Frontend | `npm test`, `npm run lint`, `npm run build` (in `frontend/`) | 61 Vitest tests (including JWT role precedence, wallet role states/labels, main-admin settings form, main-admin demotion guard, past-event public-page link rules, and per-tab `sessionStorage` auth isolation), oxlint and `tsc -b` + Vite build |
| Concurrency tests | [`ConcurrencyIntegrationTests.cs`](EventTicketing.Tests/Concurrency/ConcurrencyIntegrationTests.cs) | The last ticket under concurrent buyers is sold exactly once; the same idempotency key under concurrent buyers replays one ticket; two events on one wallet charge at most once |

**Load (k6) results:**

- 1 ticket, 200 concurrent buyers: **1 success, 199 conflicts, 0 oversold.**
- 5 requests with the same idempotency key: **1 ticket.**
- 2 purchases against a wallet that can afford 1: **no negative balance.**

---

## Honest limitations

- Wallet funding is still a **demo feature** (no real payment provider yet, and the `/wallet/fund` endpoint is not yet gated behind the demo-mode flag — do that before enabling real Dodo payments). Attendee-only funding, organizer net credits and main-admin commission are enforced now.
- Platform commission currently accumulates in the **main admin's personal wallet** (there is no separate platform treasury account yet). Withdrawals, manual transfers and refunds are not available; Dodo (sandbox first, webhook-verified and idempotent) will handle real money capture, top-ups and refunds later while the ledger stays in Postgres and no bank details are stored.
- Refresh tokens are stored in per-tab `sessionStorage`, so different users can use different tabs of one browser; simultaneous refreshes in two tabs logged in as the **same** user are still not coordinated (HttpOnly cookie storage is planned hardening, but would be browser-wide).
- No password reset or email delivery yet (Clerk planned later).
- Demo/seed data is guarded by explicit env flags: one-time admin bootstrap (`AdminBootstrap` audit marker), no silent role promotion, and a rolling demo calendar that keeps at least 3 future published events without mutating existing ones.

---

## What's next

- [x] Safe admin bootstrap + admin role management (no silent seeding)
- [x] Wallet rules hardening (attendee-only funding, organizer net ticket-sale credits, main-admin commission split + settings UI)
- [x] Refresh-token rotation contract fix (API + frontend, strict one-time use)
- [ ] HttpOnly cookie refresh-token storage (weigh against per-tab multi-account behavior) and active-session/device metadata
- [ ] Real payment provider (Dodo)
- [ ] Password reset and email/auth (Clerk)
- [ ] Refunds
- [ ] QR codes for tickets
- [ ] Separate gate-staff role

---

## About

Built by **Taiwo** ([@ErA-16](https://github.com/ErA-16)), a Mathematics student in Lagos teaching himself backend engineering.
