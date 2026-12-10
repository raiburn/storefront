# Data: Deploy to Azure

No schema change. The same migrations target Azure SQL Database, which is the same engine and supports everything we use: sequences, `rowversion`, filtered indexes, check constraints and the `Latin1_General_100_CI_AI` collation.

What changes is **how** migrations reach the database: an EF **migration bundle** built in CI and run before the new code is deployed. It was checked locally against the dev database in Production mode; it applied nothing (already current) and exited 0.

A new database user for the web app's managed identity, with `db_datareader` and `db_datawriter` only, is created by `deploy/azure/grant-app.cs` (outside the migrations, because the user's name differs per environment).
