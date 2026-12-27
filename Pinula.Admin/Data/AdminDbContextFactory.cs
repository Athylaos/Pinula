using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

using Pinula.Admin.Services;

namespace Pinula.Admin.Data;

public class AdminDbContextFactory : IDesignTimeDbContextFactory<AdminDbContext>
{
    public AdminDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AdminDbContext>()
            .UseSqlite($"Data Source={AppFolder.GetFile("admin.db")}")
            .Options);
}
