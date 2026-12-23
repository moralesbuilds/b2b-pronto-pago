namespace ProntoPago.Backend.Entities;

public class User
{
    public long Id { get; set; }

    /// <summary>
    /// Codigo del proveedor (p. ej. "S-001"). Solo aplica a usuarios con rol <see cref="UserRole.SUPPLIER"/>.
    /// </summary>
    public string? Provider { get; set; }

    public required string Name { get; set; }

    public required string Username { get; set; }

    public UserRole Role { get; set; }
}

public enum UserRole
{
    SUPPLIER,
    OPERATOR,
}
