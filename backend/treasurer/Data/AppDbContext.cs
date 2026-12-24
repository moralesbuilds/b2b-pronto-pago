using Microsoft.EntityFrameworkCore;

namespace Treasurer.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
}