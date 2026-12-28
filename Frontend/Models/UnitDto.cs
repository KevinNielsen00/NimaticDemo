namespace Frontend.Models
{
    public class UnitDto
    {
        public Guid Id { get; set; }
        public string MacAddress { get; set; } = "";
        public string UnitName { get; set; } = "";
        public string Location { get; set; } = "";
        public string? TankContent { get; set; }
        public Guid? AccountId { get; set; }
        public Guid? DealerId { get; set; }
        public Guid? CustomerId { get; set; }
        public Guid? SalespersonAccountId { get; set; }
        public string? DealerName { get; set; }
        public string? CustomerName { get; set; }
        public string? SalespersonName { get; set; }
        public string? OwnershipStatus { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
