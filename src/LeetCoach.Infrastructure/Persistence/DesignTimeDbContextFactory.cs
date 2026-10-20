using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LeetCoach.Infrastructure.Persistence;

/// <summary>Lets <c>dotnet ef migrations</c> build the model without starting the web app.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<LeetCoachDbContext>
{
    public LeetCoachDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<LeetCoachDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
