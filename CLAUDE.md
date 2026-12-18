# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

ReliefConnect is a full-stack web application connecting relief aid to people in need. Built with:
- **Backend**: ASP.NET Core 10.0 (C#) with Clean Architecture
- **Frontend**: React 19 + TypeScript + Vite
- **Database**: PostgreSQL with PostGIS (via Supabase)
- **Real-time**: SignalR for SOS alerts
- **Package Manager**: pnpm (v10.32.1)

## Development Commands

### Quick Start
```bash
# Start both frontend and backend (opens 2 PowerShell windows)
./run-all.ps1

# Install dependencies first time
./run-all.ps1 -Install
```

### Backend (ASP.NET Core)
```bash
cd src/ReliefConnect.API

# Run development server (http://localhost:5164)
dotnet run

# Build
dotnet build

# Restore packages
dotnet restore

# Run tests
cd ../ReliefConnect.Tests
dotnet test

# Run a single test
dotnet test --filter "TestMethodName"

# Database migrations
dotnet ef migrations add <MigrationName> --project ../ReliefConnect.Infrastructure --startup-project .
dotnet ef database update --project ../ReliefConnect.Infrastructure --startup-project .
```

### Frontend (React + Vite)
```bash
cd client

# Run development server (http://localhost:5173)
pnpm dev

# Build for production
pnpm build

# Lint
pnpm lint

# Preview production build
pnpm preview
```

### E2E Testing (Playwright)
```bash
# Run all E2E tests
npx playwright test

# Run tests in UI mode
npx playwright test --ui

# Run specific test file
npx playwright test tests/map.spec.ts

# Show test report
npx playwright show-report
```

## Architecture

### Backend: Clean Architecture (3 Layers)

**ReliefConnect.Core** (Domain Layer)
- Entities: `ApplicationUser`, `Ping` (SOS requests), `Post`, `Supply`, `Zone`
- Interfaces: Repository and service contracts
- DTOs: Data transfer objects
- Enums: `UserRole`, `PingStatus`, etc.

**ReliefConnect.Infrastructure** (Data Layer)
- `AppDbContext`: EF Core DbContext with PostgreSQL + PostGIS
- Repositories: `PingRepository`, `PostRepository`
- Services: `GeminiService` (AI chatbot), `SmtpEmailService`
- Migrations: EF Core database migrations

**ReliefConnect.API** (Presentation Layer)
- Controllers: `AuthController`, `AdminController`, `MapController`, `PostController`, `ChatbotController`, `SupplyController`, `ZoneController`
- Hubs: `SOSAlertHub` (SignalR for real-time SOS notifications)
- Middleware: Global exception handler
- Authentication: JWT Bearer tokens with ASP.NET Core Identity
- Authorization Policies: `RequireAdmin`, `RequireVolunteer`, `RequirePersonInNeed`, `RequireSponsor`, `RequireVerified`

### Frontend: React Component Architecture

**Pages** (`client/src/pages/`)
- `LandingPage`, `LoginPage`, `RegisterPage`, `DashboardPage`, `MapPage`, `SocialPage`, `ChatbotPage`, `AdminPage`, `ProfilePage`

**Components** (`client/src/components/`)
- `auth/`: Authentication forms
- `layout/`: Layout components (Header, Sidebar, etc.)
- `map/`: Leaflet map components with marker clustering
- `panels/`: Side panels (PingDetailPanel, FilterBar, etc.)
- `ui/`: Reusable UI components

**State Management**
- Zustand stores (`client/src/stores/`)
- React Query for server state (`@tanstack/react-query`)
- Context API (`client/src/contexts/`)

**Services**
- `api.ts`: Axios-based API client with interceptors

**Internationalization**
- i18n setup in `client/src/i18n/`

## Key Technical Details

### Authentication Flow
- JWT tokens issued by `AuthController`
- Login/register/Google auth now set an `auth_token` HttpOnly cookie; logout clears the cookie and blacklists the token server-side
- Frontend uses `withCredentials` requests and reloads session state from `/api/auth/me` instead of persisting bearer tokens in localStorage
- SignalR hubs authenticate through the auth cookie, so the client no longer injects `?access_token=...` for notification/direct-message connections

### Real-time Features
- SignalR hub at `/hubs/sos-alerts`
- SignalR hubs at `/hubs/direct-messages` and `/hubs/notifications` push unread counters in real time
- Frontend connects via `@microsoft/signalr`
- Broadcasts new SOS requests to connected clients

### Map Integration
- Leaflet with marker clustering (`leaflet.markercluster`)
- PostGIS for geospatial queries in PostgreSQL
- Coordinates stored as `Point` geometry type
- SOS creation now snapshots required contact name and phone, plus an optional condition image URL
- Ping detail responses redact phone and email for unauthenticated viewers, logged-in guests, and `PersonInNeed`
- OSRM routing with up to 2 alternative routes (click-to-select)

### Chatbot (Gemini AI)
- Google Gemini 2.5 Flash via `generativelanguage.googleapis.com`
- Multimodal: supports image upload (JPEG/PNG/WebP, max 4 MB)
- 24-hour localStorage cache with expired-image placeholder UI
- Image MIME type validated via RegularExpression on DTO + base64 decoded & size-checked in controller

## Performance Optimizations

**Implemented (Updated 2026-03-18):**
- ✅ AsNoTracking() on all read-only queries (20-30% faster)
- ✅ Fixed N+1 queries in PostRepository pagination (3 queries → 1)
- ✅ Spatial index on Ping coordinates with PostGIS ST_DWithin
- ✅ Descending index on Post.CreatedAt for cursor pagination
- ✅ All foreign key indexes (Post.AuthorId, Comment.PostId, Comment.UserId, Reaction.UserId)
- ✅ Hangfire background jobs for email sending
- ✅ Output caching on admin stats (5 minutes)
- ✅ GeminiService HTTP timeout (10 seconds)
- ✅ Marker clustering on frontend (Leaflet.markercluster)
- ✅ React Query gcTime and optimized refetch behavior
- ✅ Vendor chunk splitting in Vite (react-vendor, map-vendor)
- ✅ API client timeout (10 seconds)
- ✅ Optimized marker filtering with Set lookup
- ✅ Response compression (Brotli + Gzip)

**Performance Results:**
- Backend response time: <1s (previously 4s+)
- Frontend build time: 576ms
- 75-80% improvement in API response times

**Not Yet Implemented:**
- Redis caching for distributed scenarios
- Database connection pooling tuning

### Development Port Management
- Backend auto-kills zombie processes on port 5164 (Windows only)
- Frontend supports multiple ports (5173-5175) for Vite auto-increment

## Database Setup

**Manual Steps Required:**
1. Enable PostGIS extension on Supabase: `CREATE EXTENSION IF NOT EXISTS postgis;`
2. Run `migration.sql` in Supabase SQL Editor (creates 16 tables with spatial indexes)
3. Verify spatial index on Ping coordinates: `CREATE INDEX idx_ping_coordinates ON "Pings" USING GIST (ST_MakePoint("Longitude", "Latitude"));`

## Configuration

### Backend (`src/ReliefConnect.API/appsettings.json`)
- `ConnectionStrings:DefaultConnection`: PostgreSQL connection string
- `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience`: JWT configuration (use 256-bit key minimum)
- `Frontend:Urls`: CORS allowed origins
- `ReverseProxy:KnownProxies`, `ReverseProxy:KnownNetworks`, `ReverseProxy:ForwardLimit`: trusted proxy boundaries for forwarded headers and IP-based rate limiting
- `Smtp:*`: Email service configuration
- `Gemini:ApiKey`: Google Gemini API key for chatbot
- `Gemini:Model`: Gemini model (use "gemini-2.5-flash" , "gemini-3-flash")

**Security Note:** `appsettings.json` contains only placeholder values. Use `appsettings.Development.json` (gitignored) for local dev secrets. In production, use Azure App Settings or environment variables.

### Frontend (`client/vite.config.ts`)
- Default Vite configuration with React plugin

## Deployment (Azure)

### Architecture
- **Backend**: Azure App Service (Linux) — ASP.NET Core 10.0
- **Frontend**: Azure Static Web Apps — React SPA with `staticwebapp.config.json`
- **Database**: Supabase PostgreSQL (external)
- **Storage**: Supabase Storage (avatars + post images)

### Required Azure App Settings (Environment Variables)
```
ConnectionStrings__DefaultConnection=Host=...;Port=5432;Database=postgres;...
Jwt__Key=<256-bit-minimum-secret>
Google__ClientId=<google-oauth-client-id>
Smtp__User=<email>
Smtp__Password=<app-password>
Gemini__ApiKey=<gemini-api-key>
Frontend__Urls__0=https://<your-static-web-app>.azurestaticapps.net
ReverseProxy__KnownProxies__0=<trusted-proxy-ip>
ReverseProxy__KnownNetworks__0=<trusted-proxy-cidr>
```

### Health Check
- `GET /health` — returns `{ status: "healthy", timestamp: "..." }`

### Background Services
- `TokenCleanupService`: Cleans expired blacklisted tokens every hour
- `PingFlagMonitorService`: Monitors SOS ping flags
- `SoftDeleteCleanupService`: Hard-deletes soft-deleted content after retention period
- Hangfire: PostgreSQL-backed job storage (survives restarts)

## Testing
- **Unit Tests**: `src/ReliefConnect.Tests` - Run with `dotnet test`
- **E2E Tests**: Playwright suite with 22 tests covering auth, map, SOS, social, chatbot flows
- **Test Status**: 12 UI tests passing (as of 2026-03-17)

## Security Improvements (Updated 2026-04-21)

**Fixed Vulnerabilities:**
1. ✅ **Token Blacklist** - Implemented logout endpoint that invalidates JWT tokens
2. ✅ **JWT Secret Validation** - Rejects keys shorter than 256 bits on startup
3. ✅ **Distributed Rate Limiting** - Auth/upload/chatbot throttles now use PostgreSQL-backed counters, so limits hold across multiple app instances
4. ✅ **Trusted Proxy Handling** - Forwarded headers are only honored from configured proxies/networks before IP-based abuse checks run
5. ✅ **Auth Token Storage** - Frontend moved from localStorage bearer tokens to an HttpOnly auth cookie flow
6. ✅ **CSP Hardening** - Removed inline script execution and tightened browser isolation directives
7. ✅ **API Key Security** - Gemini API key moved from query string to header
8. ✅ **XSS Prevention** - HtmlSanitizer for posts and comments
9. ✅ **Timing Attack Prevention** - Using CryptographicOperations.FixedTimeEquals()
10. ✅ **Image Upload Validation** - MIME type regex whitelist on DTO, base64 decode + 4MB binary size check in controller
11. ✅ **Image Consistency Check** - ImageBase64 and ImageMimeType must both be present or both absent
12. ✅ **Secrets Sanitized** - All secrets removed from appsettings.json, use env vars or appsettings.Development.json for local dev
13. ✅ **Token Blacklist Persistent** - Moved from in-memory ConcurrentDictionary to PostgreSQL (BlacklistedTokens table)
14. ✅ **Hangfire PostgreSQL** - Replaced MemoryStorage with PostgreSql storage (survives restarts)
15. ✅ **Startup Validation** - ConnectionString and JWT key validated at startup (fail-fast)

**Security Score:** 9/10

**Remaining Concerns:**
- No token rotation mechanism
- Trusted proxy allowlists must be configured in production, or IP-based limits will collapse to the last proxy hop
- OSRM routing sends coordinates to public server (consider backend proxy for privacy)
- Chatbot image cache in localStorage (no encryption)
- See `docs/SECURITY_AUDIT_REPORT.md` for full details

## Adding New Features

### Adding a New Entity
1. Create entity in `ReliefConnect.Core/Entities/`
2. Add DbSet to `AppDbContext` in Infrastructure
3. Create migration: `dotnet ef migrations add AddEntity`
4. Update database: `dotnet ef database update`

### Adding a New API Endpoint
1. Create/update controller in `ReliefConnect.API/Controllers/`
2. Add repository interface in `ReliefConnect.Core/Interfaces/`
3. Implement repository in `ReliefConnect.Infrastructure/Repositories/`
4. Register in DI container in `Program.cs`

### Adding a New Frontend Page
1. Create page component in `client/src/pages/`
2. Add route in `client/src/App.tsx`
3. Create necessary components in `client/src/components/`
4. Add API calls in `client/src/services/api.ts`
