namespace Backend.Models;

public class Unit
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? AccountId { get; set; }
    public Account? Account { get; set; }

    // Organization that owns the unit. Null means Nimatic inventory or
    // a legacy assignment that must be reviewed before granting access.
    public Guid? DealerId { get; set; }
    public Dealer? Dealer { get; set; }

    // Optional customer within the owning dealer.
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    // Responsibility is independent of dealer/customer ownership.
    public Guid? SalespersonAccountId { get; set; }
    public Account? SalespersonAccount { get; set; }

    public string MacAddress { get; set; } = string.Empty;
    public string? UnitName { get; set; }
    public string? Location { get; set; }
    public string? TankContent { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Measurement> Measurements { get; set; } = new();
    public UnitDeviceState? DeviceState { get; set; }
}
