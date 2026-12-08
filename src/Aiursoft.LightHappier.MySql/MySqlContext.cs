using System.Diagnostics.CodeAnalysis;
using Aiursoft.LightHappier.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.LightHappier.MySql;

[ExcludeFromCodeCoverage]

public class MySqlContext(DbContextOptions<MySqlContext> options) : LightHappierDbContext(options);
