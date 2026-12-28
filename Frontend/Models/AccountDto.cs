namespace Frontend.Models
{
    public class AccountDto
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = "";
        public string Name { get; set; } = "";
        public AccountRole Role { get; set; }
        public Guid? DealerId { get; set; }
        public Guid? CustomerId { get; set; }
        public string? DealerName { get; set; }
        public string? CustomerName { get; set; }
        public bool IsActive { get; set; } = true;
        public bool PasswordResetRequired { get; set; }
        public long Version { get; set; }
        public bool CanManage { get; set; }
        public bool CanDeactivate { get; set; }
    }
}
