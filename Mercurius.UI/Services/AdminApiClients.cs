using Mercurius.Shared.Account;
using System.Net.Http.Json;
using Mercurius.Shared.Admin;
using Mercurius.Shared.Common;

namespace Mercurius.Client.Services
{
    public class RolesApiClient
    {
        private readonly HttpClient _http;
        public RolesApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<RoleDto>> GetAsync() => await _http.GetFromJsonAsync<ListResultDto<RoleDto>>("api/roles") ?? new();
        public async Task<RoleDetailDto?> GetDetailAsync(string id) => await _http.GetFromJsonAsync<RoleDetailDto>($"api/roles/{id}");

        public async Task<(bool Success, string? Error)> CreateAsync(CreateRoleRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/roles", request);
            if (response.IsSuccessStatusCode) return (true, null);
            var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            return (false, body != null && body.TryGetValue("error", out var e) ? e : "Failed to create role.");
        }

        public async Task<(bool Success, string? Error)> UpdateAsync(string id, string name, List<string> pages)
        {
            var response = await _http.PutAsJsonAsync($"api/roles/{id}/pages", new UpdateRolePagesRequest { Name = name, Pages = pages });
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The role couldn't be saved."));
        }

        public async Task<(bool Success, string? Error)> DeleteAsync(string id)
        {
            var response = await _http.DeleteAsync($"api/roles/{id}");
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The role couldn't be deleted."));
        }
    }

    public class UsersApiClient
    {
        private readonly HttpClient _http;
        public UsersApiClient(HttpClient http) => _http = http;

        public async Task<ListResultDto<UserListItemDto>> GetAsync(bool showDeactivated) =>
            await _http.GetFromJsonAsync<ListResultDto<UserListItemDto>>($"api/users?showDeactivated={showDeactivated}") ?? new();

        public async Task<List<RoleDto>> GetRolesAsync() => await _http.GetFromJsonAsync<List<RoleDto>>("api/users/roles") ?? new();

        public async Task<string?> GetBusinessSignInNameAsync() =>
            (await _http.GetFromJsonAsync<BusinessSignInDto>("api/users/sign-in-name"))?.SignInName;

        public async Task<(bool Success, string? Error)> CreateAsync(CreateUserRequest request)
        {
            var response = await _http.PostAsJsonAsync("api/users", request);
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The user couldn't be added."));
        }

        public async Task<(bool Success, string? Error)> AssignRolesAsync(string id, List<string> roleIds)
        {
            var response = await _http.PostAsJsonAsync($"api/users/{id}/roles", new AssignUserRolesRequest { RoleIds = roleIds });
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The roles couldn't be saved."));
        }

        public async Task<(bool Success, string? Error)> SetActiveAsync(string id, bool activate)
        {
            var response = await _http.PostAsJsonAsync($"api/users/{id}/active", new SetUserActiveRequest { Activate = activate });
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The user couldn't be updated."));
        }

        public async Task<(bool Success, string? Error)> ResetPasswordAsync(string id, string newPassword, bool requirePasswordChange = true)
        {
            var response = await _http.PostAsJsonAsync($"api/users/{id}/password", new ResetUserPasswordRequest { NewPassword = newPassword, RequirePasswordChange = requirePasswordChange });
            return response.IsSuccessStatusCode ? (true, null) : (false, await ApiErrors.ReadAsync(response, "The password couldn't be reset."));
        }

        /// <param name="jpeg">null removes the photo.</param>
        public Task<(UserPhotoDto? Saved, string? Error)> SavePhotoAsync(string id, byte[]? jpeg) =>
            PhotoUpload.SaveAsync(_http, $"api/users/{id}/photo", jpeg);
    }

    public class LogsApiClient
    {
        private readonly HttpClient _http;
        public LogsApiClient(HttpClient http) => _http = http;

        public async Task<LogPageDto> GetAsync(LogCriteria criteria, int skip) =>
            await _http.GetFromJsonAsync<LogPageDto>($"api/logs?{criteria.Query}&skip={skip}") ?? new();

        public static string DownloadUrl(LogCriteria criteria) => $"/api/logs/download?{criteria.Query}";

        public async Task ClearAsync() => await _http.DeleteAsync("api/logs");
    }

    public class AdminToolsApiClient
    {
        private readonly HttpClient _http;
        public AdminToolsApiClient(HttpClient http) => _http = http;

        public async Task<DatabaseBackupsDto> GetBackupsAsync() =>
            await _http.GetFromJsonAsync<DatabaseBackupsDto>("api/admin/backups") ?? new();

        public async Task<List<TenantDto>> GetTenantsAsync() =>
            await _http.GetFromJsonAsync<List<TenantDto>>("api/platform/tenants") ?? new();

        public async Task<(TenantDto? Tenant, string? Error)> CreateTenantAsync(CreateTenantRequestDto request)
        {
            var response = await _http.PostAsJsonAsync("api/platform/tenants", request);
            if (response.IsSuccessStatusCode) return (await response.Content.ReadFromJsonAsync<TenantDto>(), null);
            return (null, await ApiErrors.ReadAsync(response, "Failed to create the tenant."));
        }

        public async Task<(TenantDto? Tenant, string? Error)> UpdateTenantAsync(int id, UpdateTenantRequestDto request)
        {
            var response = await _http.PutAsJsonAsync($"api/platform/tenants/{id}", request);
            if (response.IsSuccessStatusCode) return (await response.Content.ReadFromJsonAsync<TenantDto>(), null);
            return (null, await ApiErrors.ReadAsync(response, "The tenant couldn't be saved."));
        }

        public async Task<(TenantDto? Tenant, string? Error)> SetTenantActiveAsync(int id, bool isActive)
        {
            var response = await _http.PutAsJsonAsync($"api/platform/tenants/{id}/active", new SetTenantActiveRequestDto { IsActive = isActive });
            if (response.IsSuccessStatusCode) return (await response.Content.ReadFromJsonAsync<TenantDto>(), null);
            return (null, await ApiErrors.ReadAsync(response, isActive ? "The business couldn't be reactivated." : "The business couldn't be suspended."));
        }
    }

    // What the Logs page shows. From/To are the viewer's own days, like the audit trail's below.
    public class LogCriteria
    {
        public string Level { get; set; } = "Warning"; // and worse
        public string? Search { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        // Entries that arrive while the list is open don't move its pages.
        public DateTime OpenedUtc { get; set; } = DateTime.UtcNow;

        public string Query
        {
            get
            {
                var to = ToDate is { } last && DayStartUtc(last.AddDays(1)) < OpenedUtc ? DayStartUtc(last.AddDays(1)) : OpenedUtc;
                return $"level={Level}&search={Uri.EscapeDataString(Search ?? "")}&toUtc={to:O}"
                    + (FromDate is { } first ? $"&fromUtc={DayStartUtc(first):O}" : "");
            }
        }

        private static DateTime DayStartUtc(DateTime day) => DateTime.SpecifyKind(day.Date, DateTimeKind.Local).ToUniversalTime();
    }

    // Criteria for one audit trail search. From/To are the viewer's local calendar dates; the
    // client turns them into a UTC [from, to + 1 day) window so "today" means the viewer's today.
    public class AuditTrailCriteria
    {
        public string? Search { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public string? Action { get; set; }
        public string? Source { get; set; }
        public string? EntityType { get; set; }
        public string? Branch { get; set; }
    }

    public class AuditTrailApiClient
    {
        private readonly HttpClient _http;
        public AuditTrailApiClient(HttpClient http) => _http = http;

        public async Task<AuditTrailFiltersDto> GetFiltersAsync() =>
            await _http.GetFromJsonAsync<AuditTrailFiltersDto>("api/audit-trail/filters") ?? new();

        public async Task<AuditLogPageDto> GetAsync(AuditTrailCriteria criteria, int page, int pageSize, bool oldestFirst, CancellationToken ct = default)
        {
            var url = $"api/audit-trail?page={page}&pageSize={pageSize}&oldestFirst={(oldestFirst ? "true" : "false")}";
            if (criteria.FromDate.HasValue) url += "&fromUtc=" + Uri.EscapeDataString(LocalDayStartUtc(criteria.FromDate.Value).ToString("o"));
            if (criteria.ToDate.HasValue) url += "&toUtc=" + Uri.EscapeDataString(LocalDayStartUtc(criteria.ToDate.Value.AddDays(1)).ToString("o"));
            url += Param("action", criteria.Action) + Param("source", criteria.Source) + Param("entityType", criteria.EntityType)
                 + Param("branch", criteria.Branch) + Param("search", criteria.Search);
            return await _http.GetFromJsonAsync<AuditLogPageDto>(url, ct) ?? new();
        }

        public async Task<AuditLogDetailDto?> GetDetailAsync(long id) =>
            await _http.GetFromJsonAsync<AuditLogDetailDto>($"api/audit-trail/{id}");

        private static DateTime LocalDayStartUtc(DateTime date) =>
            DateTime.SpecifyKind(date.Date, DateTimeKind.Local).ToUniversalTime();

        private static string Param(string name, string? value) =>
            string.IsNullOrWhiteSpace(value) ? string.Empty : $"&{name}={Uri.EscapeDataString(value.Trim())}";
    }
}
