using System.ComponentModel.DataAnnotations;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.Server.Contracts;

/// <summary>Credentials used to sign in to a cashier terminal.</summary>
public sealed record LoginRequest
{
    /// <summary>The cashier's display name.</summary>
    [Required, MaxLength(200)]
    public required string DisplayName { get; init; }

    /// <summary>The cashier's PIN.</summary>
    [Required, MinLength(4), MaxLength(8)]
    public required string Pin { get; init; }
}

/// <summary>Cashier identity and temporary terminal access token.</summary>
public sealed record LoginSessionResponse(PosUser User, string AccessToken);

/// <summary>Indicates whether the central till has any active users.</summary>
public sealed record SetupStatusResponse(bool HasUsers);

/// <summary>Current manager-approval discount threshold.</summary>
public sealed record DiscountThresholdResponse(long ThresholdKes);

/// <summary>Current stock quantity for a product.</summary>
public sealed record StockQuantityResponse(int Quantity);

/// <summary>Health state for a POS server.</summary>
public sealed record HealthResponse(string Status, DateTimeOffset CheckedUtc);
