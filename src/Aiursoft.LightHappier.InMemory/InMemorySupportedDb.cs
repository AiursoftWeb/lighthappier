using Aiursoft.DbTools;
using Aiursoft.DbTools.InMemory;
using Aiursoft.LightHappier.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Aiursoft.LightHappier.InMemory;

public class InMemorySupportedDb : SupportedDatabaseType<LightHappierDbContext>
{
    public override string DbType => "InMemory";

    public override IServiceCollection RegisterFunction(IServiceCollection services, string connectionString)
    {
        return services.AddAiurInMemoryDb<InMemoryContext>();
    }

    public override LightHappierDbContext ContextResolver(IServiceProvider serviceProvider)
    {
        return serviceProvider.GetRequiredService<InMemoryContext>();
    }
}
