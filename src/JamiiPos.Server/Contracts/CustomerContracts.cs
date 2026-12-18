namespace JamiiPos.Server.Contracts;

/// <summary>Customer contact details available to an authenticated POS terminal.</summary>
public sealed record CustomerResponse(
    Guid CustomerId,
    string Name,
    string Phone,
    string? Address,
    bool IsActive);
