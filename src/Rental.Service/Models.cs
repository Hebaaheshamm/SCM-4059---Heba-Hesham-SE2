namespace Scm4059.Rental.Service;

public sealed record CreateRentalRequest(string? ResourceId, string? EquipmentName, string? Renter,
    int Quantity, int RentalDays);

public sealed record RentalTransaction(string Id, string ResourceId, string EquipmentName,
    string Renter, int Quantity, int RentalDays, int Credits, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
