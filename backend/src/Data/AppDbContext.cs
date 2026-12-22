using Microsoft.EntityFrameworkCore;

namespace ProntoPago.Backend.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    
}
