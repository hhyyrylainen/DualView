using System.ComponentModel.DataAnnotations;

namespace Backend.Models;

/// <summary>
///   The password for using the web interface from other devices. There is at most one of these. This is separate from
///   the app settings as those are sent to clients.
/// </summary>
public class WebLogin
{
    public const int SingletonId = 1;

    [Key]
    public int Id { get; set; } = SingletonId;

    [MaxLength(500)]
    public required string PasswordHash { get; set; }

    /// <summary>
    ///   Random value that is also stored in login cookies. Changing this makes all existing cookies invalid.
    /// </summary>
    [MaxLength(100)]
    public required string SecurityStamp { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
