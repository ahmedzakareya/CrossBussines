using CrossBuy.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace CrossBuy.Tests
{
	// A device endpoint reads its raw body; a form body is refused as 415 before model binding (was a 500). DB-free.
	public class HospitalDeviceRawBodyTests
	{
		private static IActionResult? Run(string? contentType)
		{
			var http = new DefaultHttpContext();
			http.Request.Method = "POST";
			if (contentType != null) http.Request.ContentType = contentType;
			var ctx = new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), new List<IFilterMetadata>(), new List<IValueProviderFactory>());
			new DeviceRawBodyAttribute().OnResourceExecuting(ctx);
			return ctx.Result;
		}

		[Theory]
		[InlineData("application/x-www-form-urlencoded")]
		[InlineData("multipart/form-data; boundary=x")]
		public void A_form_body_is_415(string type)
		{
			var r = Assert.IsType<ObjectResult>(Run(type));
			Assert.Equal(StatusCodes.Status415UnsupportedMediaType, r.StatusCode);
		}

		[Theory]
		[InlineData("application/octet-stream")]
		[InlineData("application/dicom")]
		[InlineData("image/png")]
		[InlineData("application/hl7-v2")]
		[InlineData("text/plain")]
		[InlineData(null)]
		public void A_raw_body_goes_on(string? type) => Assert.Null(Run(type));

		[Fact]
		public void The_device_controller_carries_it()
			=> Assert.NotNull(typeof(HospitalInterfaceApiController).GetCustomAttributes(typeof(DeviceRawBodyAttribute), true).SingleOrDefault());
	}
}
