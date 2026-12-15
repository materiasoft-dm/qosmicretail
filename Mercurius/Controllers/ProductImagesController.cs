using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace Mercurius.Controllers
{
    // Serves a product photo only to a signed-in user of the business it belongs to (cookie for the
    // web, bearer token for the installable app). See ProductImageStore.
    [Authorize]
    [Route("ProductImages")]
    public class ProductImagesController : Controller
    {
        private static readonly FileExtensionContentTypeProvider ContentTypes = new();
        private readonly ProductImageStore _store;

        public ProductImagesController(ProductImageStore store) => _store = store;

        [HttpGet("{tenantId:int}/{fileName}")]
        public IActionResult Get(int tenantId, string fileName)
        {
            if (!int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var myTenant) || myTenant != tenantId)
            {
                return NotFound();
            }
            var path = _store.Find(tenantId, fileName);
            if (path == null) return NotFound();
            if (!ContentTypes.TryGetContentType(path, out var type)) type = "application/octet-stream";
            Response.Headers.CacheControl = "private, max-age=86400";
            return PhysicalFile(path, type);
        }
    }
}
