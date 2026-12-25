# Architecture

How the code is organised, how a request flows through it and which rules keep the household data consistent. The data model is in [Database and storage](DATABASE_AND_STORAGE.md), the reasons behind the bigger choices in the [ADRs](ADR.md).

---

## Layers

```mermaid
flowchart TB
    subgraph WASM["Pinula.WASM"]
        Pages["Pages and components"]
    end
    subgraph Shared["Pinula.Shared"]
        Clients["Typed API clients"]
        Contracts["DTOs, GeneralResponse, ApiErrors"]
    end
    subgraph API["Pinula.API"]
        Endpoints["Endpoints"]
        Services["Backend services"]
        Db["PinulaDbContext"]
    end

    Pages --> Clients --> Endpoints --> Services --> Db
    WASM -.-> Contracts
    API -.-> Contracts
```

* **Endpoints** (`Pinula.API/Endpoints`) read the request: user id from the token, language from `Accept-Language`, form data for uploads. Then they call a service and return its result with its status code. Business logic does not live here.
* **Services** (`*BackendService`) contain the logic and the EF Core queries. They do not know about `HttpContext`, so the tests call them directly. Uploads are passed in as `IFormFile`.
* **`Pinula.Shared`** holds everything both sides need: DTOs, response types, error codes and the typed HTTP clients (`*ApiClient`). Pages talk to the API only through these clients.

Exceptions to keep in mind: `ScriptEndpoint` (admin routes for the Python tools) uses the `DbContext` directly, and `IngredientBackendService` receives `IWebHostEnvironment`.

---

## A request from start to end

```mermaid
sequenceDiagram
    participant Page as Blazor page
    participant Client as MealPlanApiClient
    participant Endpoint as Minimal API endpoint
    participant Service as MealPlanBackendService
    participant DB as PostgreSQL

    Page->>Client: CreateMealPlanAsync(dto)
    Client->>Endpoint: POST /mealplan/add (JWT, Accept-Language)
    Endpoint->>Service: CreateMealPlanAsync(groupId, dto)
    Service->>DB: lock household, validate, allocate stock, save
    Service-->>Endpoint: GeneralResponse (status, error code, id)
    Endpoint-->>Client: JSON with the same status code
    Client-->>Page: GeneralResponse, never an exception
    Page-->>Page: success, or translated error message
```

`AuthHttpMessageHandler` adds the token and language to every request. The token is kept in the browser's `localStorage`.

---

## Responses and errors

Every operation that changes data returns `GeneralResponse` or a subclass (`LoginResponse`, `ToggleBoolResponse`, `CommentPostResponse`…) with `Successful`, `StatusCode`, `Message`, `Id` and `ErrorCode`.

* **Error codes** are constants in `ApiErrors` (`Error.MealPlan.AlreadyCooked`, `Error.Inventory.NotFound`…). The same string is the key in the client's `.resx` files, so the client shows a translated message. `Message` is only for logs and developers. See [ADR-012](ADR.md#adr-012-error-codes-translated-by-the-client).
* **On the client**, `ApiRequest.SendAsync` sends the request, reads the response body even for `4xx`/`5xx`, and turns network errors into an error code too, so pages never deal with exceptions.
* **Unexpected exceptions** on the server are logged and returned as a generic `500` by `GlobalExceptionHandler`, without details.
* **Rate limiting** returns `429` with `Error.RateLimit.Exceeded` and `Retry-After`.

---

## Security

* **Authentication:** JWT (user id, email, role, security stamp), passwords hashed with BCrypt. Changing a password changes the security stamp, which invalidates all existing tokens.
* **Registration and password reset** are confirmed with a 6-digit code sent by email (Resend), valid for 15 minutes.
* **Roles and permissions:** admin routes require the `Admin` role. Users can be blocked from commenting or creating recipes.
* **Household data** (meal plans, pantry, shopping list) is always queried by the household id taken from the user's account, never from the request. Another household's record therefore looks like it does not exist (`404`).
* **Visibility:** a recipe is visible when it is approved and not deleted, to its author, to admins, and to a household that has it in its meal plan (so planned meals keep working after the recipe is deleted). Only approved, not deleted recipes can be newly planned. Deleted ingredients cannot be planned or added to the pantry; unapproved ones are visible only to their author.
* **Rate limits** per client IP: 100 requests/min in general, 10/min for login and registration, 10/min for the email check, 5 per 10 min for sending verification codes.

---

## Household consistency rules

The meal plan, pantry and shopping list of one household depend on each other. The logic lives in `StockAllocationService`, `FefoAllocator`, `MealPlanBackendService` and `InventoryBackendService`.

**Concepts**

* All amounts are compared in grams. Each ingredient has a gram conversion for every unit it can be measured in.
* An **allocation** reserves part of a pantry item for one ingredient of a planned meal.
* Every meal ingredient has at most **one shopping list item** with the amount still missing.
* A pantry item of a specific product (for example a brand of flour) can cover a meal that needs its **base ingredient** (flour), not the other way round. The rule lives in `StockMatchingExtensions`.
* **Set aside grams** of a pantry item are grams the household keeps for itself. They are never reserved automatically, only by hand.

**What happens when…**

| Event | Result |
|---|---|
| A meal is planned or its ingredients change | Free stock is reserved, items that expire first are used first (no expiry date = last). The rest goes on the shopping list. Freed stock goes to other meals that wait for it. |
| Stock is added (manually, from the shopping list, or a quantity is increased) | It covers missing amounts of upcoming meals, the earliest meal first. Their shopping list items shrink or disappear. |
| Stock is reduced or deleted | Set aside grams are used up first. Then reservations above the new amount are released, first from past meals, then from the meals furthest away. Those meals try other stock; what is still missing goes back on the shopping list. |
| Bought items are moved to the pantry | The meal they were bought for gets only what it still needs, the rest is free for other meals. |
| A reservation is reduced or cancelled by hand | The freed stock goes to the waiting meal the user picked, the rest is set aside. The meal that lost it tries other stock; what is still missing goes on the shopping list. |
| A reservation is moved by hand | It moves to another item of the same base ingredient, also to a different brand, up to the unreserved amount there. The freed amount on the original item goes to waiting meals, the rest stays free. |
| Stock is reserved by hand for a meal being cooked | The user confirms an offer: free stock is preselected; set aside stock, other brands and stock reserved for other meals only when picked. The meal's shopping item shrinks. A meal that lost its stock tries other stock; what is still missing goes on the shopping list. |
| A meal is cooked | Reserved amounts are taken out of the pantry, empty items are removed. When something is not reserved but the pantry has it, the cooking page first offers to reserve it. A cooked meal can no longer be edited (`409`). |
| The day of an uncooked meal passes | Its reservations are released and offered to waiting meals. Its unbought shopping items are deleted, bought ones are kept and unlinked. There is no background job: it happens the next time the pantry or shopping list is shown or a meal is planned or edited. Moving the meal to today or later reserves stock again and puts what is missing back on the shopping list. |
| A meal or one of its ingredients is removed | Reservations are released. Unbought shopping items are deleted, bought ones are kept and unlinked. |

All of this runs inside one transaction with a per-household lock, so two people working on the same household at once cannot leave it in a mixed state ([ADR-011](ADR.md#adr-011-per-group-postgresql-advisory-lock-for-stock-allocation-and-meal-plan-changes)).

---

## Other rules worth knowing

* **Nutrition:** recipe calories and macros per serving are calculated when the recipe is saved, from the ingredients' values per 100 g and their gram amounts.
* **Unit conversions:** every ingredient always has `g = 1` and `kg = 1000`. `ml` and `l` are derived from each other when only one is given. The default unit must have a conversion, otherwise the ingredient is rejected.
* **Server computes grams:** the client sends quantity and unit, the server computes grams and rounds to the database precision before validating.
* **Soft delete:** recipes and comments are only marked as deleted. Ingredients are marked as deleted when a recipe, meal plan, pantry, shopping list or another ingredient (as its base) still uses them, otherwise they are removed.
* **Search:** ingredient search ignores diacritics and ranks names that start with the first search word higher. It runs in memory (see Known limitations in the README).

---

## Tests

| Kind | Where | What it gives |
|---|---|---|
| Service tests | `Pinula.API.Tests/Services` | Real services against SQLite in memory, one database per test. Foreign keys and cascades are enforced. |
| Client tests | `Pinula.API.Tests/Shared` | Each typed client is given fake HTTP responses and must return the right error code. One test checks that every `ApiErrors` code has an English and a Czech translation. |
| Integration tests | `Pinula.API.Tests/Integration` | PostgreSQL in Docker (Testcontainers) with the real migrations. Checks that the household lock waits, does not block other households and handles the cook vs. edit race. Skipped locally without Docker. |

SQLite has no `jsonb`, so `PinulaDbContext` stores translated texts as JSON text when it does not run on PostgreSQL, and the PostgreSQL advisory lock is replaced by a mock in the service tests. That is why the lock has its own integration tests.
