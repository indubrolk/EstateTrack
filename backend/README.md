# EstateTrack .NET Backend

ASP.NET Core Web API (.NET 11 + Entity Framework Core + PostgreSQL) serving both:

- **Web Workspace API (`/api/*`)** for `apps/web` — authentication, workers, daily attendance & harvest entries, wage sheets, pay rules, and activity logs.
- **Mobile Append-Only Sync Ledger (`POST /sync`)** for `apps/mobile` — transactional, idempotent event ingestion protected by EF Core append-only enforcement and PostgreSQL `BEFORE UPDATE` / `BEFORE DELETE` triggers.

## Structure

- `EstateTrack.sln` — solution file
- `EstateTrack.Api/` — ASP.NET Core Minimal API project with EF Core + Npgsql (PostgreSQL)
  - `Data/Entities/EstateEntities.cs` — EF Core entity models (`users`, `sessions`, `workers`, `entries`, `sheets`, `settings`, `activity`, `events`)
  - `Data/EstateDbContext.cs` — EF Core `DbContext`
  - `Data/EstateDbInitializer.cs` — automatic schema/migration initialization, seed data, and PostgreSQL append-only triggers
  - `Services/WorkspaceService.cs` — web workspace business logic
  - `Services/SyncLedgerService.cs` — mobile append-only sync ledger
- `EstateTrack.Api.Tests/` — xUnit integration & ledger tests (uses EF Core InMemory so tests run with zero external dependencies)

## PostgreSQL Setup

Create a PostgreSQL database (for example `estatetrack`) and set the connection string in `EstateTrack.Api/appsettings.json` (`ConnectionStrings:DefaultConnection`) or via environment variable:

```powershell
$env:ConnectionStrings__DefaultConnection = "Host=localhost;Port=5432;Database=estatetrack;Username=postgres;Password=postgres"
```

### EF Core Migrations

If you have `dotnet-ef` installed (`dotnet tool install --global dotnet-ef`), you can generate and apply migrations from `backend/EstateTrack.Api`:

```powershell
dotnet ef migrations add InitialCreate
dotnet ef database update
```

On startup, `EstateDbInitializer` applies any pending migrations (or creates the schema automatically if no migrations exist yet), installs the PostgreSQL append-only triggers on `events`, and seeds the initial estate accounts and demo data if the database is empty.

## Running Locally

From `backend/`:

```powershell
dotnet run --project EstateTrack.Api
```

The API listens on `http://127.0.0.1:8788` by default, which matches the `/api` proxy configured in `apps/web/vite.config.js`.

### Configuration (Environment Variables or `appsettings.json`)

| Env Var | `appsettings.json` Key | Default | Description |
| --- | --- | --- | --- |
| `API_PORT` / `PORT` | *(or `ASPNETCORE_URLS`)* | `8788` | HTTP listen port on `127.0.0.1` |
| `ConnectionStrings__DefaultConnection` (or `DATABASE_URL`) | `ConnectionStrings:DefaultConnection` | `Host=localhost;Port=5432;Database=estatetrack;Username=postgres;Password=postgres` | PostgreSQL connection string |
| `ESTATE_DEMO_PIN` | `Estate:DemoPin` | `2026` | Initial seeded PIN for demo accounts |
| `ESTATE_SYNC_TOKEN` | `Estate:SyncToken` | *(empty)* | Bearer token (min 24 chars) required for `POST /sync` |

To also enable mobile sync:

```powershell
$env:ESTATE_SYNC_TOKEN = "replace-with-a-random-24-char-token"
dotnet run --project EstateTrack.Api
```

## Running Tests

```powershell
dotnet test
```
