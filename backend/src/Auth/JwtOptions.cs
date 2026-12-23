using System.ComponentModel.DataAnnotations;
using System.Text;

namespace ProntoPago.Backend.Auth;

/// <summary>
/// Configuracion de los tokens JWT. Se lee de la seccion "Jwt" (variables de entorno Jwt__Secret, Jwt__Issuer, Jwt__Audience).
/// </summary>
public class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>
    /// HS256 requiere una clave de al menos 256 bits (32 bytes).
    /// </summary>
    public const int MinSecretBytes = 32;

    /// <summary>
    /// Clave simetrica con la que se firman y validan los tokens.
    /// </summary>
    [Required]
    public string Secret { get; set; } = string.Empty;

    /// <summary>
    /// Quien emite el token (claim "iss").
    /// </summary>
    [Required]
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// Para quien se emite el token (claim "aud").
    /// </summary>
    [Required]
    public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// Vigencia del token.
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);

    public bool HasValidSecret() => Encoding.UTF8.GetByteCount(Secret) >= MinSecretBytes;
}
