namespace Pokerface.Models
{
    // Either the player's id or the reason for the user why joining is not possible
    public record JoinResult(Guid? PlayerId, string? Error);
}
