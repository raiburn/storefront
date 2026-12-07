# Lesson 1 · C# and .NET through the catalog code

You know TypeScript and Node well, so every idea here is shown next to its TS twin. Open the files as you read.

## 1. The pieces: SDK, solution, projects

| .NET | You know it as |
| --- | --- |
| **.NET SDK** (`dotnet` command) | Node + npm in one tool |
| **Solution** `Storefront.slnx` | a monorepo's root `package.json` with workspaces |
| **Project** `*.csproj` | one workspace's `package.json` |
| **NuGet package** (`dotnet add package X`) | npm package |
| `dotnet build` | `tsc` (C# is always compiled; there's no "just run the .ts") |
| `dotnet run` / `dotnet test` | `npm run dev` / `npm test` |
| `dotnet-tools.json` (local tools, like `dotnet-ef`) | `devDependencies` with a CLI |

Open `src/Storefront.Api/Storefront.Api.csproj`: `<TargetFramework>net10.0</TargetFramework>` is the runtime version, `<Nullable>enable</Nullable>` is like `strict: true`, and `<PackageReference>` lines are dependencies.

## 2. Program.cs: startup in two halves

`src/Storefront.Api/Program.cs` has no `class Program { static void Main() }`. That's **top-level statements**: the file *is* `Main`, like a Node `index.ts`.

It has two halves, and this shape is the same in every ASP.NET Core app:

1. **`builder.Services.Add…`**: register services in the **dependency injection (DI) container**.
2. **`app.Use…` / `app.Map…`**: the request pipeline, like Express middleware, in order.

### Dependency injection
`builder.Services.AddScoped<CatalogService>();` tells .NET: "when someone needs a `CatalogService`, create one per request". Then `CatalogController` just asks for it in its constructor:

```csharp
public class CatalogController(CatalogService catalog) : ControllerBase
```

Nobody writes `new CatalogService(...)`. The container builds it, and since `CatalogService` itself asks for a `StoreDbContext`, it builds that too. In Express you'd import a singleton or pass things by hand; in NestJS this is the same idea as `@Injectable()`.

Lifetimes: **Singleton** (one forever), **Scoped** (one per HTTP request; the right one for a database context), **Transient** (new every time).

### Primary constructors
`class CatalogController(CatalogService catalog)` declares the constructor in the class line (C# 12). It's the same as:

```csharp
public class CatalogController : ControllerBase
{
    private readonly CatalogService catalog;
    public CatalogController(CatalogService catalog) { this.catalog = catalog; }
}
```

TypeScript twin: `constructor(private catalog: CatalogService) {}`.

## 3. Types: classes, records, nullability

- **Entities** in `Data/Entities.cs` are `class`es: mutable objects EF Core tracks and saves.
- **DTOs** in `Catalog/CatalogDtos.cs` are `record`s:
  ```csharp
  public record VariantDto(int Id, string Sku, string Name, decimal Price, int Stock);
  ```
  One line gives you a constructor, read-only properties, value equality (two records with the same data are `==`) and a nice `ToString()`. Closest TS: `type VariantDto = Readonly<{ id: number; ... }>`.
- `string?` means "may be null", just like `string | null`. With nullable enabled, the compiler warns when you use a `string?` without checking. CI turns warnings into errors, which is why the first CI run failed: `categories` could be null in a test.
- The `!` in `(await ...)!` is the **null-forgiving operator**, the same as TS's non-null `!`.
- `required string Name` (in `Category`) means "you must set this when you create the object", like a non-optional property in a TS object literal.
- `decimal` is for money: exact base-10, so `0.1m + 0.2m == 0.3m`. Never `double` for prices. The `m` suffix makes a decimal literal (`129.00m`).

## 4. async/await and CancellationToken

C# invented async/await (2012); JS copied it. `Task<T>` is `Promise<T>`.

```csharp
public async Task<ProductDetailDto?> GetProductAsync(string slug, CancellationToken ct)
```

The `CancellationToken` is like an `AbortSignal`: if the browser closes the connection, ASP.NET Core cancels the token and the SQL query stops. The convention is to accept it in every async method and pass it to every call that takes one (`ToListAsync(ct)`). The React side does the same with `AbortController` in `CatalogPage.tsx`.

## 5. LINQ: queries that become SQL

Open `Catalog/CatalogService.cs`, `SearchProductsAsync`.

```csharp
var products = db.Products.Where(p => p.IsActive && p.Variants.Any());
if (q.InStockOnly)
    products = products.Where(p => p.Variants.Any(v => v.Stock > 0));
```

`Where`, `Select`, `OrderBy`, `Any`, `Min` look like JS array methods (`filter`, `map`, `sort`, `some`). The big difference: `db.Products` is an `IQueryable`. Nothing runs when you call `Where`. EF Core keeps the lambdas as **expression trees** (code as data), and only when you call `ToListAsync` or `CountAsync` it translates the whole chain into **one SQL query**. So the `if` above adds a `WHERE EXISTS (...)` to the SQL; it doesn't filter in memory.

That's also why we hit a 500 on day one: we sorted *after* `Select(p => new ProductSummaryDto(...))`, and EF couldn't translate "order by a property of a record I created". The fix was sorting the entities first, then projecting. Rule: filter and sort on entities, `Select` into DTOs last.

## 6. EF Core: DbContext and migrations

- `StoreDbContext` (`Data/StoreDbContext.cs`) is your database session. `DbSet<Product> Products` is a table you can query.
- `OnModelCreating` is the schema in code (like a Prisma schema): max lengths, `HasPrecision(10, 2)` for prices, unique indexes on slugs and SKUs, and **check constraints** so SQL Server itself rejects negative stock.
- `dotnet ef migrations add InitialCatalog` compared the model with the last snapshot and generated `Data/Migrations/*_InitialCatalog.cs`. Open it: `Up` creates the tables, `Down` drops them. Like `prisma migrate dev`.
- CI runs `dotnet ef migrations has-pending-model-changes`, which fails if someone changed an entity but forgot the migration.

## 7. Controllers and attributes

`Controllers/CatalogController.cs`:

```csharp
[ApiController]
[Route("api")]
public class CatalogController(...) : ControllerBase
{
    [HttpGet("products/{slug}")]
    public async Task<ActionResult<ProductDetailDto>> Product(string slug, CancellationToken ct) => ...
```

The `[...]` are **attributes**, metadata like TS decorators. `[ApiController]` turns on automatic 400 responses for bad input and binds query strings into objects: `[FromQuery] ProductQuery query` fills `ProductQuery` from `?search=…&sort=priceAsc`. `ActionResult<T>` means "either a `T` (200 with JSON) or another result like `NotFound()`".

`=>` after a method signature is an **expression-bodied member**: the method is just that one expression, like a TS arrow function without braces.

## 8. Tests: xUnit and a real SQL Server

`tests/Storefront.Api.Tests/`:
- `[Fact]` is one test (`it(...)`); `[Theory]` + `[InlineData(...)]` is a parameterized test (`it.each`).
- `ApiFactory` starts the whole API in memory (`WebApplicationFactory<Program>`, like supertest) and a real SQL Server in Docker (Testcontainers). `IClassFixture<ApiFactory>` shares one of them across a test class, like `beforeAll`.
- That's why `Program.cs` ends with `public partial class Program;`: the tests need to name the `Program` type.

## Exercise

**Add `GET /api/products?category=…` support for several categories: `?category=shirts&category=bags`.**
1. In `ProductQuery`, change `string? Category` to `string[]? Category`. (ASP.NET Core binds repeated query keys into arrays for you.)
2. In `CatalogService`, replace `p.Category.Slug == q.Category` with `q.Category.Contains(p.Category.Slug)`. EF turns `Contains` on an array into SQL `IN (...)`.
3. Add an `[InlineData("?category=shirts&category=bags", new[] { "waxed-canvas-tote", "flannel-shirt" })]` to the `Filters` test and run `dotnet test`.
4. Bonus: the React `api.ts` sends one category. What would you change there?

Ask me to check it when you're done.
