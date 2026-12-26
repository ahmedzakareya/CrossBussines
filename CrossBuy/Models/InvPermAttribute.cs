using CrossBuy.BL;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Collections.Concurrent;
using System.Reflection;

namespace CrossBuy.Models
{
	/// Action-level inventory permission. action = read | doc | purchase | manage.
	/// Also enforces WarehouseKeeper branch scope by inspecting warehouse args in the request.
	[AttributeUsage(AttributeTargets.Method)]
	public class InvPermAttribute : Attribute, IAsyncActionFilter
	{
		private readonly string _action;
		public InvPermAttribute(string action) { _action = action; }
		/// read | doc | purchase | manage - what InvActionGate reads, so a screen asks exactly what the action asks.
		public string Action => _action;

		public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
		{
			var acc = context.HttpContext.RequestServices.GetService(typeof(IInventoryAccessService)) as IInventoryAccessService;
			if (acc == null) { await next(); return; }

			if (!await acc.CanAsync(_action))
			{
				Deny(context);
				return;
			}

			// WarehouseKeeper branch scope: check any warehouse argument present on the action
			foreach (var key in new[] { "warehouseId", "fromWarehouseId", "toWarehouseId" })
			{
				if (context.ActionArguments.TryGetValue(key, out var val) && val is int whId && whId > 0)
				{
					if (!await acc.CanUseWarehouseAsync(whId)) { Deny(context); return; }
				}
			}
			await next();
		}

		private static void Deny(ActionExecutingContext context)
		{
			if (context.Controller is Controller c)
				c.TempData["InvErr"] = "You do not have permission to perform this action";
			// GET → redirect to inventory home; POST → back where possible
			context.Result = new RedirectToActionResult("Index", "Inventory", null);
		}
	}

	/// sg105: may the signed-in user run this Inventory action? A screen shows a button only when the action behind it
	/// would let the user through. The permission is read from the action's own [InvPerm], and the check is the one the
	/// filter makes, so a screen and its action cannot drift apart. An action name the controller does not have throws:
	/// a typo in a view fails loudly instead of showing the button to everyone.
	public static class InvActionGate
	{
		private static readonly ConcurrentDictionary<string, string?> Perms = new(StringComparer.Ordinal);

		/// The permission the action asks for, or null when it has no [InvPerm].
		public static string? PermOf(string action) => Perms.GetOrAdd(action, n =>
		{
			var found = typeof(CrossBuy.Controllers.InventoryController).GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(m => m.Name == n).ToList();
			if (found.Count == 0) throw new ArgumentException("InventoryController has no action " + n, nameof(action));
			var perms = found.Select(m => m.GetCustomAttribute<InvPermAttribute>()?.Action).Where(p => p != null).Distinct().ToList();
			if (perms.Count > 1) throw new InvalidOperationException("The " + n + " actions ask for different permissions: " + string.Join(", ", perms));
			return perms.FirstOrDefault();
		});

		public static async Task<bool> CanAsync(HttpContext http, string action)
		{
			if (PermOf(action) is not string perm) return true;
			var acc = http.RequestServices.GetService(typeof(IInventoryAccessService)) as IInventoryAccessService;
			return acc == null || await acc.CanAsync(perm);   // as the filter: no access service, no inventory check
		}
	}
}
