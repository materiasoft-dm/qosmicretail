using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Common;
using Mercurius.Shared.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    // Branches. A Location always owns a child Address + ContactInformation row (both created
    // here). Its dashboard targets (pesos of sales) are LocationSetting rows
    // (LocationSettingKeys.Daily/MonthlySalesTargetAmount), read by DashboardApiController.
    [ApiController]
    [Route("api/locations")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_LOCATIONS)]
    public class LocationsApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        public LocationsApiController(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        [HttpGet]
        public ActionResult<ListResultDto<LocationDto>> Get(string? search = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var query = _unitOfWork.Query<Location>();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                query = query.Where(l => l.Name != null && l.Name.ToLower().Contains(s));
            }
            var locations = query.OrderByDescending(l => l.IsActive).ThenBy(l => l.Name).ToList();
            var contactIds = locations.Select(l => l.ContactInformationId).Distinct().ToList();
            var contactLookup = _unitOfWork.Query<ContactInformation>()
                .Where(c => contactIds.Contains(c.Id))
                .ToDictionary(c => c.Id);
            var addressIds = locations.Select(l => l.AddressId).Distinct().ToList();
            var addressLookup = _unitOfWork.Query<Address>()
                .Where(a => addressIds.Contains(a.Id))
                .ToDictionary(a => a.Id);
            var targets = _unitOfWork.Query<LocationSetting>()
                .Where(s => s.SettingCode == LocationSettingKeys.DailySalesTargetAmount || s.SettingCode == LocationSettingKeys.MonthlySalesTargetAmount)
                .ToList();
            decimal? Target(int locationId, string code) =>
                LocationTargets.Parse(targets.FirstOrDefault(t => t.LocationId == locationId && t.SettingCode == code)?.SettingValue);

            var items = locations.Select(l =>
            {
                contactLookup.TryGetValue(l.ContactInformationId, out var contact);
                addressLookup.TryGetValue(l.AddressId, out var address);
                return new LocationDto
                {
                    Id = l.Id,
                    Name = l.Name ?? string.Empty,
                    MobilePhone = contact?.MobilePhoneNumber,
                    PhoneNumber = contact?.PhoneNumber,
                    EmailAddress = contact?.EmailAddress,
                    AddressLine1 = address?.Line1,
                    AddressLine2 = address?.Line2,
                    CityTown = address?.CityTown,
                    Province = address?.Province,
                    Country = address?.Country,
                    DailySalesTargetAmount = Target(l.Id, LocationSettingKeys.DailySalesTargetAmount),
                    MonthlySalesTargetAmount = Target(l.Id, LocationSettingKeys.MonthlySalesTargetAmount),
                    IsActive = l.IsActive
                };
            }).ToList();
            return Ok(new ListResultDto<LocationDto> { Items = items, Total = items.Count });
        }

        // Two with the same name can't be told apart in a list. Names already doubled stay editable.
        private string? NameTaken(string name, int exceptId = 0)
        {
            var lower = name.Trim().ToLower();
            var other = _unitOfWork.Query<Location>().Where(x => x.Id != exceptId && x.Name != null && x.Name.ToLower() == lower)
                .Select(x => new { x.Name, x.IsActive }).FirstOrDefault();
            if (other == null) return null;
            return other.IsActive ? $"There's already a branch named \"{other.Name}\"."
                : $"There's already a branch named \"{other.Name}\", switched off. Turn it on again instead.";
        }

        // Updates the location together with the Address and ContactInformation rows it owns.
        // IsActive=false is the delete (soft) — a hard delete fails once any invoice or stock row
        // points at the branch.
        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, UpdateLocationRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Name is required." });
            var location = await _unitOfWork.Repository<Location>().GetByIdAsync(id, ct);
            if (location == null) return NotFound();
            if (!string.Equals(location.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase) && NameTaken(request.Name, id) is { } taken) return BadRequest(new { error = taken });
            if (location.IsActive && !request.IsActive && !_unitOfWork.Query<Location>().Any(l => l.Id != id && l.IsActive))
            {
                return BadRequest(new { error = "This is your only active branch, so it can't be switched off. Add or turn on another branch first." });
            }

            location.Name = request.Name.Trim();
            location.IsActive = request.IsActive;
            await _unitOfWork.Repository<Location>().UpdateAsync(location, ct);

            var address = await _unitOfWork.Repository<Address>().GetByIdAsync(location.AddressId, ct);
            if (address != null)
            {
                address.Line1 = request.AddressLine1 ?? string.Empty;
                address.Line2 = request.AddressLine2 ?? string.Empty;
                address.CityTown = request.CityTown ?? string.Empty;
                address.Province = request.Province ?? string.Empty;
                address.Country = request.Country ?? string.Empty;
                address.UpdatedDate = System.DateTime.UtcNow;
                await _unitOfWork.Repository<Address>().UpdateAsync(address, ct);
            }

            var contact = await _unitOfWork.Repository<ContactInformation>().GetByIdAsync(location.ContactInformationId, ct);
            if (contact != null)
            {
                contact.MobilePhoneNumber = request.MobilePhone ?? string.Empty;
                contact.PhoneNumber = request.PhoneNumber ?? string.Empty;
                contact.EmailAddress = request.EmailAddress ?? string.Empty;
                await _unitOfWork.Repository<ContactInformation>().UpdateAsync(contact, ct);
            }

            await SetTargetsAsync(location.Id, request, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        private async Task SetTargetsAsync(int locationId, CreateLocationRequest request, CancellationToken ct)
        {
            await SetTargetAsync(locationId, LocationSettingKeys.DailySalesTargetAmount, request.DailySalesTargetAmount, ct);
            await SetTargetAsync(locationId, LocationSettingKeys.MonthlySalesTargetAmount, request.MonthlySalesTargetAmount, ct);
        }

        // No target (or zero) removes the setting: the dashboard then shows no target.
        private async Task SetTargetAsync(int locationId, string code, decimal? target, CancellationToken ct)
        {
            var repo = _unitOfWork.Repository<LocationSetting>();
            var existing = (await repo.FindAsync(s => s.LocationId == locationId && s.SettingCode == code, ct)).ToList();
            if (target is > 0)
            {
                var value = LocationTargets.Format(target.Value);
                var setting = existing.FirstOrDefault();
                if (setting == null)
                {
                    await repo.AddAsync(new LocationSetting { LocationId = locationId, SettingCode = code, SettingValue = value }, ct);
                }
                else if (setting.SettingValue != value)
                {
                    setting.SettingValue = value;
                    await repo.UpdateAsync(setting, ct);
                }
                existing = existing.Skip(1).ToList();
            }
            foreach (var extra in existing)
            {
                await repo.DeleteAsync(extra.Id, ct);
            }
        }

        [HttpPost]
        public async Task<ActionResult<LocationDto>> Create(CreateLocationRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return BadRequest(new { error = "Name is required." });
            if (NameTaken(request.Name) is { } taken) return BadRequest(new { error = taken });

            var address = new Address
            {
                Line1 = request.AddressLine1 ?? string.Empty,
                Line2 = request.AddressLine2 ?? string.Empty,
                CityTown = request.CityTown ?? string.Empty,
                Province = request.Province ?? string.Empty,
                Country = request.Country ?? string.Empty,
                IsActive = true,
                CreatedDate = System.DateTime.UtcNow
            };
            await _unitOfWork.Repository<Address>().AddAsync(address, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            var contactInformation = new ContactInformation
            {
                MobilePhoneNumber = request.MobilePhone ?? string.Empty,
                PhoneNumber = request.PhoneNumber ?? string.Empty,
                EmailAddress = request.EmailAddress ?? string.Empty
            };
            await _unitOfWork.Repository<ContactInformation>().AddAsync(contactInformation, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            var location = new Location
            {
                Name = request.Name.Trim(),
                AddressId = address.Id,
                ContactInformationId = contactInformation.Id,
                IsActive = true
            };
            await _unitOfWork.Repository<Location>().AddAsync(location, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await SetTargetsAsync(location.Id, request, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            return Ok(new LocationDto
            {
                Id = location.Id,
                Name = location.Name,
                MobilePhone = contactInformation.MobilePhoneNumber,
                PhoneNumber = contactInformation.PhoneNumber,
                EmailAddress = contactInformation.EmailAddress,
                AddressLine1 = address.Line1,
                AddressLine2 = address.Line2,
                CityTown = address.CityTown,
                Province = address.Province,
                Country = address.Country,
                DailySalesTargetAmount = request.DailySalesTargetAmount is > 0 ? request.DailySalesTargetAmount : null,
                MonthlySalesTargetAmount = request.MonthlySalesTargetAmount is > 0 ? request.MonthlySalesTargetAmount : null,
                IsActive = location.IsActive
            });
        }
    }
}
