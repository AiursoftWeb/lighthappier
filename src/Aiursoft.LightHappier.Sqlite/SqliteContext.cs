using System.Diagnostics.CodeAnalysis;
using Aiursoft.LightHappier.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.LightHappier.Sqlite;

[ExcludeFromCodeCoverage]

public class SqliteContext(DbContextOptions<SqliteContext> options) : LightHappierDbContext(options)
{
    public override Task<bool> CanConnectAsync()
    {
        return Task.FromResult(true);
    }
}
