using System.ComponentModel.DataAnnotations;

namespace DualView.Shared.Requests;

public class WebLoginRequest
{
    [Required]
    [MaxLength(500)]
    public string Password { get; set; } = string.Empty;
}

public class SetWebPasswordRequest
{
    public const int MinimumPasswordLength = 10;

    [Required]
    [MinLength(MinimumPasswordLength)]
    [MaxLength(500)]
    public string Password { get; set; } = string.Empty;
}
