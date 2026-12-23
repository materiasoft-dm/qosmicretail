using System.Linq;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Admin;
using Mercurius.Services.Admin.DemoData;
using Mercurius.Shared.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Platform Admin → "Create demo business": a new tenant filled with sample pharmacy data
    /// (DemoTenantSeeder) for sales demos. Platform admins only, like the rest of api/platform.
    /// Online only (platform admin is never queued offline).
    /// </summary>
    [ApiController]
    [Route("api/platform/demo-business")]
    [Authorize(Policy = "PlatformAdmin")]
    public class DemoBusinessApiController : ControllerBase
    {
        private readonly MercuriusDbContext _dbContext;
        private readonly TenantProvisioningService _provisioning;
        private readonly DemoBusinessJobs _jobs;

        public DemoBusinessApiController(MercuriusDbContext dbContext, TenantProvisioningService provisioning, DemoBusinessJobs jobs)
        {
            _dbContext = dbContext;
            _provisioning = provisioning;
            _jobs = jobs;
        }

        [HttpGet]
        public ActionResult<DemoBusinessStatusDto> Status() => Ok(_jobs.Status);

        [HttpPost]
        public async Task<ActionResult<DemoBusinessStatusDto>> Create(CreateDemoBusinessRequestDto request, CancellationToken ct = default)
        {
            var name = request.BusinessName?.Trim() ?? "";
            var email = request.AdminEmail?.Trim() ?? "";
            if (name.Length == 0) return BadRequest(new { error = "Enter the business name." });
            if (!MailAddress.TryCreate(email, out var address) || !address.Host.Contains('.'))
            {
                return BadRequest(new { error = "Enter a valid admin email address." });
            }
            if (string.IsNullOrWhiteSpace(request.Password)) return BadRequest(new { error = "Enter a password for the demo accounts." });
            if (request.Days is < 14 or > 180) return BadRequest(new { error = "Sales history can be 14 to 180 days." });

            var lowered = name.ToLower();
            if (await _dbContext.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Name.ToLower() == lowered, ct))
            {
                return BadRequest(new { error = $"A business called {name} already exists." });
            }
            if (!_jobs.TryClaim(name)) return Conflict(new { error = "A demo business is already being created. Wait for it to finish." });

            TenantProvisioningResult result;
            try
            {
                result = await _provisioning.CreateAsync(name, "Main Branch - Quezon City",
                    "128 Katipunan Avenue, Loyola Heights, Quezon City", "(02) 8123 4567", email, request.Password, ct, Mercurius.Shared.Configuration.BusinessTypes.Pharmacy);
            }
            catch (System.Exception ex)
            {
                _jobs.Fail(ex.GetBaseException().Message);
                throw;
            }
            if (!result.Succeeded)
            {
                var error = string.Join(" ", result.Errors);
                _jobs.Fail(error);
                return BadRequest(new { error });
            }

            var owner = await _dbContext.Users.FirstAsync(u => u.Email == email && u.TenantId == result.Tenant!.Id, ct);
            _jobs.Start(new DemoSeedRequest
            {
                TenantId = result.Tenant!.Id,
                OwnerUserId = owner.Id,
                StaffPassword = request.Password,
                EmailDomain = address.Host,
                Days = request.Days
            }, User.Identity?.Name ?? "platform admin");
            return Ok(_jobs.Status);
        }
    }
}
