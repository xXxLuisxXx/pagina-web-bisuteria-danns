using Bisuteria.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Bisuteria.Domain.Security;
using Bisuteria.Application.Services;
namespace Bisuteria.Web.Areas.Admin.Controllers;
[Authorize(Policy = StorePermissions.AdminSearch)]
public sealed class SearchController(IAdminService admin, IAuthorizationService authorization, Bisuteria.Web.Services.SecurityAuditLogger audit) : AdminBaseController
{
    [HttpGet]
    public async Task<IActionResult> Index(string? q, CancellationToken ct)
    {
        ViewData["Title"] = "Búsqueda del panel";
        ViewData["Query"] = q;
        var canViewOrders = (await authorization.AuthorizeAsync(User, null, StorePermissions.OrdersView)).Succeeded;
        var canReadCustomerData = canViewOrders && (User.IsInRole(StoreRoles.Owner) || User.IsInRole(StoreRoles.Developer));
        var canManageProducts = (await authorization.AuthorizeAsync(User, null, StorePermissions.ProductsManage)).Succeeded;
        var canAdjustInventory = (await authorization.AuthorizeAsync(User, null, StorePermissions.InventoryAdjust)).Succeeded;
        try
        {
            var results = await admin.SearchAsync(q ?? "", ct, includeOrders: canViewOrders, searchCustomerData: canReadCustomerData,
                includeProducts: canManageProducts || canAdjustInventory);
            if (canReadCustomerData && q?.Trim().Length >= 2)
                await audit.CustomerDataAccessAsync(null, "CustomerData.OrderSearchViewed", ct);
            return View(canManageProducts ? results : results.Select(item => item.Kind == "Producto" ? item with { Url = "/Admin/Inventory" } : item).ToList());
        }
        catch (BusinessRuleException ex) { return BadRequest(ex.Message); }
    }
}
