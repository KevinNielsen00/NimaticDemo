using System.Net.Http.Headers;
using System.Net.Http.Json;
using Frontend.Models;

namespace Frontend.Services;

public class ApiService
{
    private readonly HttpClient _httpClient;

    // Both REST and SignalR use the configured backend, including local development overrides.
    private string BackendBase => _httpClient.BaseAddress?.AbsoluteUri
        ?? throw new InvalidOperationException("The backend base address is not configured.");

    public Uri MeasurementHubUri => new(new Uri(BackendBase), "measurementHub");

    public ApiService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public void SetToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            _httpClient.DefaultRequestHeaders.Authorization = null;
            return;
        }

        _httpClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token.Trim('"'));
    }

    public async Task<List<UnitDto>> GetUnitsAsync()
    {
        return await _httpClient.GetFromJsonAsync<List<UnitDto>>(BackendBase + "api/units")
               ?? new List<UnitDto>();
    }

    public async Task<UnitDto?> GetUnitAsync(Guid unitId) =>
        await _httpClient.GetFromJsonAsync<UnitDto>(BackendBase + $"api/units/{unitId}");

    public async Task<List<MeasurementDto>> GetMeasurementsAsync(Guid unitId)
    {
        return await _httpClient.GetFromJsonAsync<List<MeasurementDto>>(BackendBase + $"api/units/{unitId}/measurements")
               ?? new List<MeasurementDto>();
    }

    public async Task<MeasurementPageDto> GetMeasurementPageAsync(Guid unitId, int page = 1, int pageSize = 25)
    {
        return await _httpClient.GetFromJsonAsync<MeasurementPageDto>(
            BackendBase + $"api/units/{unitId}/measurements/page?page={page}&pageSize={pageSize}")
            ?? throw new InvalidOperationException("Measurement page response was empty.");
    }

    public async Task<MeasurementDto> GetLatestMeasurementAsync(Guid unitId) =>
        await _httpClient.GetFromJsonAsync<MeasurementDto>(BackendBase + $"api/units/{unitId}/latest")
        ?? throw new InvalidOperationException("Latest measurement response was empty.");

    public async Task<UnitDeviceStatusDto?> GetDeviceStatusAsync(Guid unitId)
    {
        return await _httpClient.GetFromJsonAsync<UnitDeviceStatusDto>(BackendBase + $"api/units/{unitId}/device-status");
    }

    public async Task<UnitDeviceConfigurationDto?> GetDeviceConfigurationAsync(Guid unitId)
    {
        return await _httpClient.GetFromJsonAsync<UnitDeviceConfigurationDto>(BackendBase + $"api/units/{unitId}/device-configuration");
    }

    public async Task<SettingsDto?> GetSettingsAsync()
    {
        return await _httpClient.GetFromJsonAsync<SettingsDto>(BackendBase + "api/settings");
    }

    public async Task UpdateSettingsAsync(SettingsDto settings)
    {
        var response = await _httpClient.PutAsJsonAsync(BackendBase + "api/settings", settings);
        response.EnsureSuccessStatusCode();
    }

    public async Task RequestPasswordChangeAsync()
    {
        var response = await _httpClient.PostAsync(BackendBase + "api/settings/request-password-change", null);
        response.EnsureSuccessStatusCode();
    }

    // --- Admin / Dealer methods ---
    public async Task<DealerDto?> CreateDealerAsync(CreateDealerDto dto)
    {
        var resp = await _httpClient.PostAsJsonAsync(BackendBase + "api/admin/dealers", dto);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<DealerDto>();
    }

    public async Task<List<DealerDto>> GetDealersAsync()
    {
        return await _httpClient.GetFromJsonAsync<List<DealerDto>>(BackendBase + "api/admin/dealers")
               ?? new List<DealerDto>();
    }

    public async Task<CustomerDto?> CreateCustomerAsync(CreateCustomerDto dto, bool asDealer = false)
    {
        var url = asDealer ? BackendBase + "api/dealer/customers" : BackendBase + "api/admin/customers";
        var resp = await _httpClient.PostAsJsonAsync(url, dto);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CustomerDto>();
    }

    public async Task<List<CustomerDto>> GetCustomersAsync(Guid? dealerId = null, bool asDealer = false)
    {
        if (asDealer)
        {
            return await _httpClient.GetFromJsonAsync<List<CustomerDto>>(BackendBase + "api/dealer/customers")
                   ?? new List<CustomerDto>();
        }
        else
        {
            var url = dealerId.HasValue ? $"{BackendBase}api/admin/customers?dealerId={dealerId.Value}" : BackendBase + "api/admin/customers";
            return await _httpClient.GetFromJsonAsync<List<CustomerDto>>(url)
                   ?? new List<CustomerDto>();
        }
    }

    public async Task<AccountCreatedResponse?> CreateAccountAsync(CreateAccountDto dto, bool asDealer = false)
    {
        var url = asDealer ? BackendBase + "api/dealer/accounts" : BackendBase + "api/admin/accounts";
        var resp = await _httpClient.PostAsJsonAsync(url, dto);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<AccountCreatedResponse>();
    }

    public async Task<List<AccountDto>> GetAccountsAsync(Guid? dealerId = null, Guid? customerId = null, bool asDealer = false)
    {
        if (asDealer)
        {
            return await _httpClient.GetFromJsonAsync<List<AccountDto>>(BackendBase + "api/dealer/accounts")
                   ?? new List<AccountDto>();
        }
        else
        {
            var qs = "";
            if (dealerId.HasValue) qs += $"dealerId={dealerId.Value}";
            if (customerId.HasValue) qs += (qs == "" ? "" : "&") + $"customerId={customerId.Value}";
            var url = BackendBase + "api/admin/accounts" + (qs == "" ? "" : "?" + qs);
            return await _httpClient.GetFromJsonAsync<List<AccountDto>>(url)
                   ?? new List<AccountDto>();
        }
    }

    public async Task<UnitDto?> AssignUnitAsync(AssignUnitDto dto, bool asDealer = false)
    {
        var url = asDealer ? BackendBase + "api/dealer/units/assign" : BackendBase + "api/admin/units/assign";
        using var resp = await _httpClient.PostAsJsonAsync(url, dto);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<UnitDto>();
    }

    public async Task<List<SalespersonDto>> GetSalespersonsAsync() =>
        await _httpClient.GetFromJsonAsync<List<SalespersonDto>>(BackendBase + "api/dealer/salespersons") ?? [];

    public async Task<AccountCreatedResponse?> CreateSalespersonAsync(CreateSalespersonDto dto)
    {
        using var response = await _httpClient.PostAsJsonAsync(BackendBase + "api/dealer/salespersons", dto);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AccountCreatedResponse>();
    }

    public async Task SetUnitSalespersonAsync(Guid unitId, Guid? salespersonAccountId)
    {
        using var response = await _httpClient.PutAsJsonAsync(BackendBase + $"api/dealer/units/{unitId}/salesperson", new { SalespersonAccountId = salespersonAccountId });
        response.EnsureSuccessStatusCode();
    }

    public async Task<List<CustomerAccountOption>> GetSalespersonCustomerAccountsAsync() =>
        await _httpClient.GetFromJsonAsync<List<CustomerAccountOption>>(BackendBase + "api/salesperson/customer-accounts") ?? [];

    public async Task<UnitDto?> AssignUnitAsSalespersonAsync(AssignUnitDto dto)
    {
        using var response = await _httpClient.PostAsJsonAsync(BackendBase + "api/salesperson/units/assign", dto);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UnitDto>();
    }

    public async Task UpdateUnitDetailsAsync(Guid unitId, UpdateUnitDetailsDto dto)
    {
        using var response = await _httpClient.PatchAsJsonAsync(BackendBase + $"api/units/{unitId}/details", dto);
        response.EnsureSuccessStatusCode();
    }

    public async Task UpdateTankContentAsync(Guid unitId, string tankContent)
    {
        using var response = await _httpClient.PatchAsJsonAsync(BackendBase + $"api/units/{unitId}/tank-content", new { TankContent = tankContent });
        response.EnsureSuccessStatusCode();
    }

    public async Task<List<UnitDto>> GetUnitsForAccountAsync(Guid accountId)
    {
        return await _httpClient.GetFromJsonAsync<List<UnitDto>>(
            $"{BackendBase}api/admin/accounts/{accountId}/units")
            ?? new List<UnitDto>();
    }

    private string ManagedAccountUrl(Guid accountId, bool asDealer) =>
        BackendBase + $"api/{(asDealer ? "dealer" : "admin")}/accounts/{accountId}";

    public async Task<List<UnitDto>> GetManagedAccountUnitsAsync(Guid accountId, bool asDealer = false) =>
        await _httpClient.GetFromJsonAsync<List<UnitDto>>(ManagedAccountUrl(accountId, asDealer) + "/assigned-units") ?? [];

    public async Task UpdateAccountAsync(Guid accountId, UpdateAccountDto dto, bool asDealer = false)
    {
        using var response = await _httpClient.PutAsJsonAsync(ManagedAccountUrl(accountId, asDealer), dto);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetAccountStatusAsync(Guid accountId, SetAccountStatusDto dto, bool asDealer = false)
    {
        using var response = await _httpClient.PutAsJsonAsync(ManagedAccountUrl(accountId, asDealer) + "/status", dto);
        response.EnsureSuccessStatusCode();
    }

    public async Task ResetAccountPasswordAsync(Guid accountId, ResetAccountPasswordDto dto, bool asDealer = false)
    {
        using var response = await _httpClient.PutAsJsonAsync(ManagedAccountUrl(accountId, asDealer) + "/password-reset", dto);
        response.EnsureSuccessStatusCode();
    }

    public async Task RemoveUnitFromAccountAsync(Guid accountId, Guid unitId)
    {
        var response = await _httpClient.DeleteAsync(
            $"{BackendBase}api/admin/accounts/{accountId}/units/{unitId}");

        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteMeasurementsAsync(Guid unitId)
    {
        var response = await _httpClient.DeleteAsync(
            $"{BackendBase}api/units/{unitId}/measurements");

        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteUnitAsync(Guid unitId)
    {
        var response = await _httpClient.DeleteAsync(
            $"{BackendBase}api/admin/units/{unitId}");

        response.EnsureSuccessStatusCode();
    }
}
