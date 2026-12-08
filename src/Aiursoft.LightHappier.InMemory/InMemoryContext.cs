using Aiursoft.LightHappier.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.LightHappier.InMemory;

public class InMemoryContext(DbContextOptions<InMemoryContext> options) : LightHappierDbContext(options)
{
    public override Task MigrateAsync(CancellationToken cancellationToken)
    {
        return Database.EnsureCreatedAsync(cancellationToken);
    }

    public override Task<bool> CanConnectAsync()
    {
        return Task.FromResult(true);
    }
}
