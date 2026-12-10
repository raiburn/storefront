#:package Microsoft.Data.SqlClient@6.1.7
#:package System.Security.Cryptography.Pkcs@10.0.13
#:property TreatWarningsAsErrors=true
// A .NET 10 file-based app: `dotnet run grant-app.cs -- "<connection string>" <app name>`, no project needed.
// CI runs it after the migrations. It gives the web app's managed identity a database user that can read and write
// rows but not change the schema. Running it again changes nothing.
using Microsoft.Data.SqlClient;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: dotnet run grant-app.cs -- \"<connection string>\" <web app name>");
    return 1;
}
var (connectionString, appName) = (args[0], args[1]);

await using var db = new SqlConnection(connectionString);
await db.OpenAsync();

// CREATE USER can't take a parameter, so the name is quoted on the server with QUOTENAME: no SQL injection
await using var grant = new SqlCommand("""
    DECLARE @user nvarchar(258) = QUOTENAME(@name);
    IF DATABASE_PRINCIPAL_ID(@name) IS NULL
        EXEC (N'CREATE USER ' + @user + N' FROM EXTERNAL PROVIDER');
    EXEC (N'ALTER ROLE db_datareader ADD MEMBER ' + @user);
    EXEC (N'ALTER ROLE db_datawriter ADD MEMBER ' + @user);
    """, db);
grant.Parameters.AddWithValue("@name", appName);
await grant.ExecuteNonQueryAsync();

Console.WriteLine($"{appName} can read and write the database.");
return 0;
