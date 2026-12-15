using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PersonalDashboard.Api.Data;

/// <summary>Design-time factory so `dotnet ef migrations` runs without a live Postgres instance or built wwwroot.</summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=personal_dashboard_design;Username=postgres;Password=postgres")
            .Options;
        return new AppDbContext(opts);
    }
}
