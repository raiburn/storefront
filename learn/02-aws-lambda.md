# Lesson 2 · Running ASP.NET Core on AWS Lambda

> **History.** Storefront now deploys to Azure App Service (lesson 10), and the Lambda code was removed on 2026-12-09. The ideas below (configuration from the environment, no local state, migrations outside the app) are exactly what made that move small.

## The idea
A normal ASP.NET Core app is a long-running web server (**Kestrel**) listening on a port. Lambda has no port: AWS calls a function once per event and may freeze or throw away the instance between calls.

`Amazon.Lambda.AspNetCoreServer.Hosting` bridges the two. In `Program.cs`:

```csharp
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
```

- On your PC (or in tests) it checks for the Lambda environment variables, finds none, and does nothing. Kestrel runs as usual.
- On Lambda, it replaces Kestrel with a Lambda handler. Each API Gateway event is turned into an `HttpContext`, run through the *same* pipeline (controllers, CORS, error handling), and the response is turned back into an API Gateway response.

So there's one codebase and one set of tests, with no Lambda-specific controllers. The Node twin is `@vendia/serverless-express` or Hono's `handle()` wrapping an Express/Hono app.

## Configuration on Lambda
ASP.NET Core reads configuration from several sources in order, and later ones win: `appsettings.json` → `appsettings.{Environment}.json` → user-secrets (Development only) → **environment variables**.

Environment variables use `__` (two underscores) for nesting, because `:` isn't allowed in variable names:

| Env var | Config key | Read by |
| --- | --- | --- |
| `ConnectionStrings__Store` | `ConnectionStrings:Store` | `GetConnectionString("Store")` |
| `Cors__Origins__0` | `Cors:Origins[0]` | `GetSection("Cors:Origins").Get<string[]>()` |

`deploy/aws/template.yaml` sets them, pulling the connection string from Secrets Manager at deploy time. The code never knows it's on AWS.

## What changes in how you write code
- **No local disk** you can count on (only a small `/tmp`). Uploaded images go to S3.
- **No work after the response.** Lambda freezes the instance as soon as the response is sent, so a "fire and forget" `Task.Run` may never finish. Use a queue (SQS) instead.
- **No state in memory** between requests (a static cart, an in-memory cache you rely on). Requests can land on different instances.
- **Cold starts**: the first request on a new instance starts .NET. `arm64` and enough memory (1024 MB in the template) help. Migrations must never run at startup, which is why `Program.cs` only migrates in Development.
- **Database connections**: many Lambda instances can each open connections, and idle ones get dropped. `EnableRetryOnFailure()` retries those transient errors. The catch: with retries on, a manual transaction must run inside `db.Database.CreateExecutionStrategy().ExecuteAsync(...)`, so the whole transaction is retried, not half of it. We'll use that in the almacén transfers.

## Exercise
Answer in chat, no code: the almacén feature will need to email staff when stock gets low. Why shouldn't the API send that email inside the request that records the salida, and what would you use on AWS instead?
