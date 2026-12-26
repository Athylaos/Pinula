# Architecture decisions

Short records of the bigger decisions: why, what was chosen, and what it costs.

---

## ADR-001: Minimal APIs with thin endpoints and a service layer

* **Status:** Accepted
* **Context:** The first versions had EF Core queries, image processing and validation directly in the route handlers. That logic could not be tested without an HTTP context and was hard to find source of errors.
* **Decision:** Endpoints only read the request (user id, language, form data) and call a service (`I*BackendService`). All logic and database access lives in the services.
* **Consequences:**
    * **+** Services are tested directly, without HTTP. Routes stay short and readable.
    * **−** Services such as `RecipeBackendService` and `MealPlanBackendService` grow large. Uploads still reach the services as `IFormFile`, and the admin `ScriptEndpoint` uses the `DbContext` directly.
* **Alternatives:** MVC controllers would add ceremony without a benefit at this size. MediatR would split each operation into more files and add a dependency for little gain.

---

## ADR-002: PostgreSQL `jsonb` dictionaries over normalized translation tables

* **Status:** Accepted
* **Context:** Names and titles of ingredients, recipes, steps, categories, units and shop sections exist in Czech and English. Translation tables would need extra joins on almost every query and make inserts and updates more complicated.
* **Decision:** Store them as `Dictionary<string, string>` mapped to `jsonb` (`{"cs": "...", "en": "..."}`). Read the requested language, then English, then a default text.
* **Consequences:**
    * **+** No translation tables, one row per entity. Npgsql translates `Names[lang]` to SQL, so lists load only the string they show.
    * **−** SQLite in tests has no `jsonb`, so the `DbContext` stores the dictionaries as JSON text there. Searching inside translated texts cannot use a normal index, and ignoring diacritics is done in memory.

---

## ADR-003: SkiaSharp instead of ImageSharp for image processing

* **Status:** Accepted
* **Context:** The API used `SixLabors.ImageSharp`. Version 2.1.x has known vulnerabilities reported by NuGet during the build, newer versions need a license key.
* **Decision:** Use `SkiaSharp` with `SkiaSharp.NativeAssets.Linux.NoDependencies`, all in one `ImageProcessingService` (check, resize or crop, WebP, delete the old file).
* **Consequences:**
    * **+** No vulnerability warnings, no license key, works in the Linux container without extra system packages.
    * **−** SkiaSharp uses native libraries and unmanaged memory, so every bitmap, image and buffer must be disposed explicitly.

---

## ADR-004: Shared library for DTOs, error codes and API clients

* **Status:** Accepted
* **Context:** The API and the client use the same DTOs, enums, response types and constants. Separate copies would drift apart. At first there were two clients, MAUI and Blazor WebAssembly ([ADR-013](#adr-013-blazor-webassembly-as-the-only-client-maui-dropped)), so the HTTP calls had to be shared as well.
* **Decision:** Keep them in `Pinula.Shared`, referenced by both projects, together with the typed HTTP clients (`*ApiClient`) the client uses.
* **Consequences:**
    * **+** A changed DTO breaks the build on both sides instead of failing at runtime. Error codes and their handling are written once.
    * **−** `Pinula.Shared` must not depend on ASP.NET Core or EF Core, so the clients send uploads as `Stream`, not as `IFormFile` or `IBrowserFile`.

---

## ADR-005: Service tests on SQLite in memory, the lock on real PostgreSQL

* **Status:** Accepted
* **Context:** The EF Core InMemory provider ignores foreign keys and cascades, so tests can pass with a wrong model. Running every test against PostgreSQL would be slow and would need Docker everywhere.
* **Decision:** Service tests use SQLite in memory, a new database per test, created with `EnsureCreated()`. Behaviour that only PostgreSQL has (the advisory lock) is tested separately against PostgreSQL in Docker (Testcontainers), with the real migrations.
* **Consequences:**
    * **+** Fast tests that enforce foreign keys and cascades, no setup needed. The PostgreSQL tests also check that the migrations run on an empty database.
    * **−** SQLite differs from PostgreSQL (`jsonb`, case sensitivity, advisory locks), so a query can behave differently in production. The PostgreSQL tests need Docker; without it they are skipped locally, in CI they must run.

---

## ADR-006: SQL projections for lists, Mapster for details

* **Status:** Accepted
* **Context:** Mapping loaded entities with a mapper is easy but loads columns and related data the list does not need. Hand-written SQL projections load only what is needed but are hard to write for deep object graphs.
* **Decision:** Lists, search and the category tree use `Expression<Func<TEntity, TDto>>` projections (`Pinula.API/Projections`) or inline `.Select(...)`. Detail views with nested data (recipe detail, meal plans, pantry) load entities and map them with Mapster, passing the language and image URL through `AdaptWithLangAndBaseUrl`.
* **Consequences:**
    * **+** Busy list endpoints run one lean query. Detail mappings stay readable.
    * **−** Two mapping styles to know, and forgetting the Mapster parameters gives empty texts or URLs.

---

## ADR-007: Responses as `GeneralResponse` instead of exceptions

* **Status:** Accepted
* **Context:** Expected failures (not found, invalid input, no permission) used to come back in different shapes. The client had to guess how to read each one, or catch exceptions.
* **Decision:** Every operation that changes data returns `GeneralResponse` or a subclass with `Successful`, `StatusCode`, `Message`, `ErrorCode` and `Id`. Endpoints return it with its status code (`Results.Json(result, statusCode: result.StatusCode)`). Exceptions are only for unexpected errors and end in a generic `500`.
* **Consequences:**
    * **+** One shape for every response, the client never needs try/catch around expected failures.
    * **−** Services must build the error response themselves for every failure, and it is easy to forget a status code or error code. Read-only endpoints still return plain DTOs or `404`.

---

## ADR-008: JWT in `localStorage` with a security stamp

* **Status:** Accepted
* **Context:** The Blazor client and the API run on different domains. Cookie authentication across them would need extra CORS and CSRF handling, and ASP.NET Core Identity would add many tables the app does not need.
* **Decision:** The API issues a JWT (user id, email, role, security stamp). The client stores it in `localStorage` and `AuthHttpMessageHandler` adds it to every request together with the language. On every request the API compares the stamp in the token with the one in the database; changing the password generates a new stamp.
* **Consequences:**
    * **+** No server sessions, no cross-domain cookies. Changing a password signs the user out everywhere.
    * **−** JavaScript can read `localStorage`, so an XSS bug could steal the token. One extra database query per authenticated request. No refresh tokens: a token is valid for 30 days unless the stamp changes.
* **Revisit when:** the client and API move under one domain (cookies would become simple), or shorter sessions are needed.

---

## ADR-009: Python scripts for AI data enrichment

* **Status:** Accepted
* **Context:** Translations, nutrition values and images for the ingredient catalogue come from AI models. Generating them is slow, limited by API quotas and done in batches, not during user requests. Image generation needs a GPU.
* **Decision:** Run it as Python scripts on a developer machine (`tools/data-generator`): Gemini for data, Stable Diffusion XL for images. They send the results to admin-only API endpoints (`ScriptEndpoint`).
* **Consequences:**
    * **+** The API stays small and has no AI dependencies. All writes still go through the API, including image processing.
    * **−** The Pydantic schemas must be kept in sync with the C# DTOs by hand.

---

## ADR-010: Account existence is observable (accepted risk, mitigated by rate limiting)

* **Status:** Accepted
* **Context:** Registration and password reset tell the user right away whether an email is registered (`GET /users/checkEmail` returns `200` for a free email and `404` for a taken one). Users can fix a typo immediately, but anyone can also check whether an email has an account.
* **Decision:** Keep the check and limit how fast it can be used, per client IP:
    * `/users/checkEmail`: 10 requests per minute
    * `/users/sendVerificationCode`: 5 requests per 10 minutes, plus 60 seconds between codes for one email
    * rejected requests get `429` with `Error.RateLimit.Exceeded` and `Retry-After`
* **Consequences:**
    * **+** Fast, specific feedback before the user waits for an email.
    * **−** Limits are per IP, so slow checking from many addresses is still possible. Registration also reveals a taken email (`Error.Auth.EmailAlreadyRegistered`). Emails are sent during the request, so response times can still differ between existing and unknown accounts.
* **Alternatives:** A neutral response ("if the account exists, we sent a code") is worse for typos and would still leak through timing. A CAPTCHA adds a third-party dependency and friction for everyone, without any observed abuse.
* **Revisit when:** emails are sent from a queue, or logs show abuse of these endpoints.

---

## ADR-011: Per-group PostgreSQL advisory lock for stock, allocation and meal plan changes

* **Status:** Accepted
* **Context:** The pantry, reservations and shopping list of one household depend on each other. Two requests at the same time (one person cooks while another edits the plan) can both read the old state and write conflicting results, for example stock reserved twice or a cooked meal getting new reservations.
* **Decision:** Every operation that changes or deletes existing stock, reservations, shopping items or meal plans runs through `ExecuteLockedAsync`: it opens a `ReadCommitted` transaction, takes `pg_advisory_xact_lock(hashtextextended(groupId, 0))` before reading anything, runs the operation and commits. The lock is released at commit or rollback.
* **Consequences:**
    * **+** "Check, then write" is safe without retry logic. The rule is simple: lock first, then read. Households do not block each other.
    * **−** Locked operations cannot call each other (the second transaction would fail). PostgreSQL only: the service tests replace the lock with a mock, the real behaviour is covered by integration tests against PostgreSQL (`Pinula.API.Tests/Integration`). A slow operation makes the whole household wait.
* **Alternatives:** Optimistic concurrency needs conflict handling and retries everywhere and does not cover rows being created or deleted. Row locks (`SELECT ... FOR UPDATE`) only protect rows that already exist. `Serializable` isolation needs retries on failure. A global lock would make all households wait for each other.
* **Revisit when:** the API uses `EnableRetryOnFailure`, or lock waits show up in response times.

---

## ADR-012: Error codes translated by the client

* **Status:** Accepted
* **Context:** The UI is in Czech and English, but the API returned English messages. The client showed them as they were, or showed a generic error, and could not react to a specific failure.
* **Decision:** Every expected failure has a code in `ApiErrors` (`Pinula.Shared`), for example `Error.MealPlan.AlreadyCooked`. The code is also the key of the translated message in the client's `.resx` files. The client sends every changing request through `ApiRequest.SendAsync`, which reads the code (and optional arguments such as how many seconds to wait, `ErrorArgs`) from the response body and turns network errors into a code as well. `Message` stays in English for logs.
* **Consequences:**
    * **+** Translated, specific messages, and the client can react to a code instead of comparing text. A test reads all codes by reflection and fails when a translation is missing in either language.
    * **−** Adding a failure means a constant and two translations. The codes are part of the API contract and should not be renamed.

---

## ADR-013: Blazor WebAssembly as the only client (MAUI dropped)

* **Status:** Accepted
* **Context:** Pinula started as a mobile app in .NET MAUI. With MAUI controls it was hard to build a design that would look like a modern app. In April 2026 a Blazor WebAssembly client was added, where the UI is plain HTML and CSS. For a while both clients were kept in the solution over the same API and the same typed clients in `Pinula.Shared`, but new features were built only in the web client and the MAUI app fell behind early.
* **Decision:** Keep only the Blazor WebAssembly client and remove the MAUI project (October 2026).
* **Consequences:**
    * **+** One UI to build, test and deploy, with full control over the design. The web client runs on any device with a browser, including phones, without an app store.
    * **−** There is no native mobile app. The MAUI version had no native features that the web lacks, so nothing was lost, but adding them later (offline mode, notifications) would mean building a mobile client again.
    * The typed API clients live in `Pinula.Shared` because both clients used them; the web client still benefits from that split ([ADR-004](#adr-004-shared-library-for-dtos-error-codes-and-api-clients)).
* **Alternatives:** Keep both clients: every feature twice, for one developer. Keep only MAUI: the design limits stay, and users must install an app.
* **Revisit when:** a feature needs native device access. For the admin tool see [ADR-014](#adr-014-desktop-admin-app-in-avalonia-ui).

---

## ADR-014: Desktop admin app in Avalonia UI

* **Status:** Accepted
* **Context:** Hundreds of imported recipes wait for a photo and approval. The photos are generated by an AI model on the admin's own machine, ahead of time, so the queue, prompts and rejected images are only working data of one person. Keeping them on the server would add tables and storage that the app itself never uses.
* **Decision:** A separate desktop app (`Pinula.Admin`) in Avalonia UI over the existing API. Working data stays on the admin's machine, only finished results go to the API. It uses the DTOs and typed clients from `Pinula.Shared` ([ADR-004](#adr-004-shared-library-for-dtos-error-codes-and-api-clients)).
* **Consequences:**
    * **+** No admin-only tables on the server. The app can generate images in the background and talk to local tools directly.
    * **−** A second UI technology to maintain. The working data exists only on one machine.
* **Alternatives:** Admin pages in the Blazor client with a worker service: the queue would have to live on the server. .NET MAUI does not support Linux, which the admin's machine runs.
* **Revisit when:** more than one person needs to review content.
