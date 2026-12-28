using Backend.Data;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Globalization;

namespace Backend.Hubs;

[Authorize]
public class MeasurementHub(AppDbContext db) : Hub
{
    // Server-controlled group for a particular account and current role.
    // No client-callable method can subscribe to another account's group.
    public static string AccountGroup(Guid id, AccountRole role, long tokenVersion) =>
        $"account:{id:N}:{role}:{tokenVersion.ToString(CultureInfo.InvariantCulture)}";

    public override async Task OnConnectedAsync()
    {
        var account = Context.User is null ? null : await UnitAccess.CurrentAccountAsync(db, Context.User);
        if (account is null)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, AccountGroup(account.Id, account.Role, account.TokenVersion));
        await base.OnConnectedAsync();
    }
}
