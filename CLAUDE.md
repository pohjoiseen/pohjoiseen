# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository layout

Three .NET 10 projects in a single solution (`Pohjoiseen.sln`), plus their TypeScript client apps:

- **Holvi/** — shared library: EF Core SQLite `HolviDbContext`, EF migrations, `PictureStorage` (S3/DigitalOcean Spaces), `PictureUpload`, `PictureImage` (resizing with libvips via NetVips, linux-x64 native package only; EXIF with MetadataExtractor), and the domain models (`Article`, `Book`, `Post`, `Picture`, `PictureSet`, `Tag`, `Redirect`). All DB migrations live here; both apps consume its `AddHolviServices`.
- **Fennica3/** — public blog at fennica.pohjoiseen.fi. ASP.NET MVC + Razor. The `ContentFormatter` class is the critical piece: it renders Markdown/HTML and resolves internal `post:XXX` / `picture:XXX` links and picture markup (figure/figcaption, srcset). Client assets under `Fennica3/Client/` (TypeScript, Bun, Leaflet + Glider for the map and galleries — no JS framework).
- **KoTi/** — private backoffice (blog editor). ASP.NET MVC + Razor + Htmx + Web Components. Imports Fennica3 as a project reference **and registers it as an MVC ApplicationPart** (see `KoTi/Program.cs`) so KoTi can serve Fennica3 previews directly. Frontend:
  - `KoTi/Frontend/` (Bun, TypeScript, Htmx, vanilla Web Components, Leaflet, Monaco) — the server-rendered UI. Built to `KoTi/wwwroot/frontend/` (git-ignored). Entry point: `koti.ts` registers all custom elements.
  - `KoTi/Controllers/API/` holds the few JSON endpoints the frontend still calls directly (`Common/api.ts`: get picture/post/article by id, ensure web sizes of a picture); everything else is server-rendered under `Controllers/App/`. `KoTi/LiveJournal/` converts a post for crossposting to LiveJournal (preview pane "LJ crosspost" dialog): ContentFormatter output (galleries passed through under renamed markers) postprocessed by the pure `LJHtmlConverter`, kept out of ContentFormatter itself. `SuggestionsApiController` and the content list endpoints are for AI-assisted editing from outside (see "Suggestions" below). The old React app (`KoTi/ClientApp/`) and its API were removed in 3.4; picture details editing, moving pictures between folders, deletion and tags were only in that UI and are not reimplemented yet (see `TODO.md`, git history before 3.4 has the old code).

## Fennica3 ↔ KoTi relationship

KoTi fully embeds Fennica3 for previews: in `KoTi/Program.cs`, `typeof(Fennica3.Fennica3).Assembly` is added as an `AssemblyPart`, and Fennica3's static files are served via a `CompositeFileProvider` pointing at `../Fennica3/wwwroot`. The `FennicaExtensions.AddFennicaServices` localization provider detects when the active controller is *not* from the Fennica3 assembly and forces `en-US` — this is intentional so KoTi's own pages don't get Fennica3's Russian/English/Finnish locale routing.

## Database

Single SQLite file `pohjoiseen.db` at repo root (git-ignored). In production there are two copies: a "live" copy for Fennica3 and a "draft" copy for KoTi. Configured via `Holvi:DatabaseFile` in each app's appsettings.

All EF migrations live in `Holvi/Migrations/`. Apply migrations either via `dotnet ef database update` from the `Holvi/` directory (pointing at the correct DB file), or — in production, where the .NET SDK isn't installed — by running the KoTi executable with the `migrate` argument (handled in `KoTi/Program.cs`).

Full-text search is an FTS5 table `Search` (not an EF entity) kept up to date by SQLite triggers on Posts, Articles, Books and PictureSets (see `20261001120000_SearchRebuild`). **EF rebuilds SQLite tables for some schema changes (e.g. AddForeignKey/DropForeignKey, altering columns), and a rebuild silently drops all triggers on that table** — any such migration must recreate the triggers. `UpdatedAt` is stamped (UTC) in `HolviDbContext.SaveChanges`, not by triggers, for this reason.

## Build & run

The projects target **.NET 10** and use `LangVersion=default`.

- Build everything: `dotnet build Pohjoiseen.sln`
- Run the public blog: `dotnet run --project Fennica3`
- Run the backoffice: `dotnet run --project KoTi`
- Apply migrations in production: `KoTi migrate` (built executable; see `Program.cs`)

Client builds use **Bun** (required). Each client has its own:

- `cd Fennica3/Client && bun install && bun run build` (or `bun run watch` for dev). `bun run typecheck` runs `tsc --noEmit`. Build output: `Fennica3/wwwroot/{js,css}/`.
- `cd KoTi/Frontend && bun install && bun run build` (or `bun run watch`). Output: `KoTi/wwwroot/frontend/`.

Both client builds are wired into MSBuild via `PublishRunBun` targets in the `.csproj` files, so `dotnet publish` runs `bun install && bun run build` automatically. For Fennica3 the target runs `BeforeTargets="GenerateBuildCompressedStaticWebAssets"` (so compressed assets include the freshly built JS/CSS — do not move it back to `AfterTargets`).

## Appsettings convention

Each app loads `{ProjectName}.appsettings.json` **and** `{ProjectName}.appsettings.{Environment}.json` explicitly (see `Program.cs`). `*appsettings.Development.json` is git-ignored. After build, MSBuild targets in `KoTi.csproj` delete any `appsettings*.json` copied into the output dir and re-copy the project's files — don't rely on the default ASP.NET appsettings-copy behavior.

Secrets (S3 access key etc.) are expected via .NET user secrets or the environment-specific appsettings file, not committed.

## Content model quirks

- Posts store `CoatsOfArms` and `Geo` (with nested `Links`) as JSON-mapped owned entities (see `HolviDbContext.OnModelCreating`).
- Fennica3 supports multiple languages (`ru`, `en`, `fi`) via the `language` route parameter; Russian is the primary/default and the only one with meaningful content today.
- KoTi's `AbstractContentController<TEntity, TViewModel, TFormViewComponent>` is the base for all content edit flows (Posts, Articles, Books) with stock `Edit`/`Save`/`CopyToLanguage` actions.
- Posts, Articles and Books have optimistic locking: `Version` (EF concurrency token) goes to the edit form as a hidden field and is checked and incremented only by the edit page save (`ContentVersioning.SaveVersionedAsync`); a mismatch gives 409 with the form re-rendered as submitted. Other writes (e.g. reordering posts in a book) deliberately don't touch it.
- Saving a post from the edit page with a changed URL (name, date, book; `PostViewModelFactory.SaveAsync` compares `Helpers.PostLink` before and after): if the post was not a draft, the response carries a dialog out of band (`Views/Posts/_UrlChanged.cshtml` into `#save-dialog-container`, opened by `data-open-on-load`) offering a redirect from the old URL (`Posts/{id}/{language}/Redirect`, creates `post:ID` redirect). Redirects from the new URL to the post itself are removed in the same save, they would loop.
- Backlinks (`KoTi/Backlinks/BacklinkService.cs`): what links to a post/article/book with `post:XXX`/`article:XXX`/`book:XXX` pseudo-links, found by searching texts and descriptions of posts, articles and books, links of geo points and redirects (no stored link table). Dialog `Views/AbstractContent/_Backlinks.cshtml` in `#backlinks-container`: Backlinks button on edit pages, and by itself (only if there are any) after a save which made a published one a draft (out of band, `_Save.cshtml`) and after deleting (`AbstractContentController.Deleted`, then to the list on closing). A new place where such links can be written must be added to the service.
- Suggestions (`Holvi/Models/Suggestion.cs`, `KoTi/Suggestions/`, see `KoTi/README.md`): suggested edits to `ContentMD` of a post/article/book, "replace this exact text with that one", applicable only while the old text occurs exactly once. Created from outside through `api/Suggestions` (validated against current content), shown on the edit page (`<koti-suggestions>`, Suggestions tab); accepting only edits the Monaco buffer, and the ids go with the form save (`AcceptedSuggestionIds`) to be marked accepted in the same `SaveChanges` as the content. The API must never get a way to change content or accept suggestions. Target is not a foreign key (three tables), so Delete actions remove suggestions explicitly.
- History (`Holvi/Models/Revision.cs`, `KoTi/Revisions/RevisionRecorder.cs`): gzipped snapshots of `ContentMD`, recorded inside `ContentVersioning.SaveVersionedAsync` (same `SaveChanges` as the content). Deliberately not one per save: unchanged text records nothing, saves within an hour of the latest revision's start overwrite it, revisions older than 30 days are thinned to the last of each day, `Keep` ones (pre-history original, text at each publish) are never touched. History tab on the edit page (`<koti-history>`: Monaco diff against the editor, restore into the editor).
- Reviewing posts with AI (proofreading, fact-checking, as suggestions) is a project skill: `.claude/skills/review-post/` with `koti.py`, a command-line client for the KoTi API.
- Fennica3 is deployed behind an nginx cache that holds pages until the DB is redeployed, so the app doesn't implement HTTP caching of its own.

## Conventions

- Tests: `dotnet test --project Tests` (xUnit v3, in-process apps on a seeded temporary DB, plus Playwright browser tests; see `Tests/README.md`). Add or update tests with changes, especially to `ContentFormatter`. After formatter changes, also run the real-data check against a DB copy (`POHJOISEEN_TEST_DB`, see `Tests/README.md`).
- No linter config. Type-check the Fennica3 client with `bun run typecheck` before shipping client changes.
- Commit messages in this repo are freeform and typically prefixed with the project they touch (`Fennica3:`, `KoTi:`). Multiple unrelated changes in one commit is the norm here — see recent git log.
- Code is sparsely commented; the README files in each project directory are the primary prose documentation.
