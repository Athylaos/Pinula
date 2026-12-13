# Pinula ![Build & Test Status](https://github.com/Athylaos/Pinula/actions/workflows/test.yml/badge.svg)

Pinula is a web app for households that cook together. It keeps recipes, plans meals for the week, tracks what is in the pantry and builds the shopping list from what the planned meals are missing.

It is a personal project, built and run as a hosted service on my own infrastructure. It is written in .NET 10: an ASP.NET Core Minimal API, a Blazor WebAssembly client and PostgreSQL.

https://pinula.app

![Meal planner](docs/images/meal-planner.webp)
![Meal planner](docs/images/meal-planner-edit-meal.webp)

---

## Features

* **Recipes:** create recipes with steps, ingredients and categories, rate and comment them, save favourites. Calories and macros per serving are calculated from the ingredients.
* **Ingredients and units:** a shared ingredient catalogue with nutrition values per 100 g. Every unit (piece, cup, litre…) has a conversion to grams, so quantities can always be compared and added up.
* **Households:** users create a household or join one with an invite code. The meal plan, pantry and shopping list belong to the household, not to one person.
* **Meal planning:** plan a recipe for a day and meal, adjust the ingredients, pick who eats. Planning reserves food from the pantry (items that expire first are used first) and puts whatever is missing on the shopping list.
* **Pantry and shopping list:** bought items move to the pantry with an expiry date. New, freed or reduced stock is reassigned to planned meals automatically. Marking a meal as cooked takes the reserved food out of the pantry.
* **Czech and English:** the UI, error messages and content (recipe titles, ingredient names…) are available in both languages.
* **Administration:** approve recipes, comments and ingredients, manage units and categories, limit what a user may do.

|                                                   |                                                  |
|---------------------------------------------------|--------------------------------------------------|
| ![Recipe detail](docs/images/recipe-detail-1.webp) | ![Pantry](docs/images/pantry.webp)                |
| ![Recipe detail](docs/images/recipe-detail-2.webp) | ![Shopping list](docs/images/shopping-list.webp)  |
| ![Profile](docs/images/profile.webp)               | ![Cooking mode](docs/images/cook.webp)            |
| ![Category](docs/images/category.webp)             | ![Main recipe page](docs/images/recipe-main.webp) |

---

## Architecture

```mermaid
flowchart LR
    Browser["Pinula.WASM<br/>Blazor WebAssembly"]
    CF["Cloudflare Tunnel"]
    API["Pinula.API<br/>Minimal API + services"]
    DB[("PostgreSQL 16")]
    Disk["Image storage<br/>(WebP on disk)"]
    Ext["DeepL, Resend"]
    OFF["Open Food Facts"]

    Browser <-->|HTTPS, JWT| CF <--> API
    API <-->|EF Core| DB
    API <--> Disk
    API --> Ext
    Browser --> OFF
```

| Project | Purpose |
|---|---|
| `Pinula.API` | HTTP endpoints, business logic in services, EF Core, image processing |
| `Pinula.Shared` | DTOs, error codes and typed HTTP clients shared by the API and the client |
| `Pinula.WASM` | Blazor WebAssembly client |
| `Pinula.API.Tests` | Unit tests (SQLite in memory) and integration tests (PostgreSQL in Docker) |
| `tools/data-generator` | Python scripts that enrich ingredient data and generate ingredient images |

Things that may be interesting to look at:

* **Pantry allocation** (`StockAllocationService`, `FefoAllocator`): how planned meals, stock and the shopping list stay consistent when any of them changes.
* **Concurrency:** changes to one household's pantry and plan are serialized with a PostgreSQL advisory lock, verified by integration tests against a real database ([ADR-011](docs/ADR.md#adr-011-per-group-postgresql-advisory-lock-for-stock-allocation-and-meal-plan-changes)).
* **Errors:** the API returns error codes that the client translates; a test checks every code has a translation ([ADR-012](docs/ADR.md#adr-012-error-codes-translated-by-the-client)).
* **Access control:** household data is always filtered by the household from the user's token, so another household's data returns `404`.

More detail:

* [Architecture](docs/ARCHITECTURE.md): layers, request flow, errors, domain rules, tests
* [Database and storage](docs/DATABASE_AND_STORAGE.md): data model, translations, units, images
* [Deployment](docs/DEPLOYMENT.md): environments, Docker Compose, Cloudflare Tunnel, CI
* [Architecture decisions](docs/ADR.md)

---

## Running locally

Pinula is a hosted service rather than a self-hosted app, so there is no one-command setup. For development you need:

* .NET 10 SDK
* a PostgreSQL 16 database
* API keys for Resend (verification emails, needed to register) and DeepL (translations)

1. Copy `Pinula.API/appsettings.example.json` to `appsettings.json` (and the `Development` variant) and fill in the connection string, `Jwt:Key` (at least 32 characters), `Resend` and `DeepL` keys and `Cors:AllowedOrigins`. The API does not start when a required value is missing.
2. Set the API address in `Pinula.WASM/wwwroot/appsettings.Development.json` (`Api:BaseUrl`).
3. Create the schema. Migrations are not applied on startup (see [Deployment](docs/DEPLOYMENT.md#database-migrations)):
   ```bash
   dotnet ef database update --project Pinula.API
   ```
4. Run the API and the client:
   ```bash
   dotnet run --project Pinula.API
   dotnet run --project Pinula.WASM
   ```

## Tests

```bash
dotnet test
```

* **Unit tests** run the real services against SQLite in memory, so foreign keys and cascades behave like in a real database.
* **Integration tests** (`Category=Integration`) start PostgreSQL in Docker with Testcontainers and check the group lock. Without Docker they are skipped locally; in CI they always run.
* **Client tests** check that every typed HTTP client turns an error response into the right error code.

GitHub Actions builds the solution and runs all tests on every push and pull request to `main`.

---

## Known limitations

* **Ingredient search** loads all visible ingredients and filters them in memory (to ignore Czech diacritics). Fine for the current catalogue, not for a large one. Recipe search does not ignore diacritics yet.
* **Authentication** uses one long-lived JWT (30 days by default) without refresh tokens. Tokens are invalidated when the user's password changes.
* **Migrations** are applied by hand, and local development uses the shared staging database.
* **Images** are stored on the disk of a single host.
* **Rate limiting** reads the client IP from the Cloudflare header, which assumes the API is only reachable through the tunnel.
* **Shopping list:** toggling "purchased" is a toggle, not "set to", so a double click can undo itself. When a meal needs more than an item that is already bought, the item grows and is unticked.
* **Units:** when an ingredient's `ml` conversion changes, its `l` conversion is not recalculated (and the other way round).
* **No monitoring** beyond logs and a `/healthz` endpoint.
* **Unit names** have no plural forms yet, so quantities can read "3 piece".

## License

[MIT](LICENSE)
