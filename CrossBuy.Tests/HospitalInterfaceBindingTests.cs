using System.Text.RegularExpressions;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// KERNEL — a device acting AS the employee its interface names (BindEmployeeAsync). A device has no session;
	// binding only its company (a worker's context) left the File Manager with no employee, so every picture a
	// device sent (HTTPS dental images, DICOM C-STORE) was refused. The kernel now binds that employee — only an
	// active one of the same company — and the seam's callers are a closed list pinned here. DB-free.
	// ==========================================================================================
	public class HospitalInterfaceBindingTests
	{
		[Theory]
		[InlineData(7, true, 7, true)]
		[InlineData(7, false, 7, false)]   // inactive (suspended, left): nobody acts as them
		[InlineData(8, true, 7, false)]    // another company
		[InlineData(0, true, 7, false)]    // orphan row: no fallback here
		[InlineData(null, true, 7, false)] // no such employee
		[InlineData(7, true, 0, false)]
		public void Only_an_active_employee_of_the_same_company_may_act(int? employeeCompany, bool active, int company, bool may)
			=> Assert.Equal(may, BusinessContextFactory.EmployeeMayAct(employeeCompany, active, company));

		private static (BusinessContextFactory F, CompanyScopeHolder H) Factory()
		{
			var h = new CompanyScopeHolder();
			return (new BusinessContextFactory(null!, null!, h, NullLogger<BusinessContextFactory>.Instance), h);
		}

		private static BusinessContext Employee(int id, int company)
			=> new() { CompanyId = company, EmployeeId = id, Source = BusinessContextSource.Integration };

		[Fact]
		public void Binding_publishes_the_company_and_resolves_the_employee()
		{
			var (f, h) = Factory();
			var e = Employee(5, 7);
			Assert.Same(e, f.BindEmployee(e, 7));
			Assert.Same(e, f.ScopeBoundContext);
			Assert.Equal(7, h.CompanyId);
			Assert.Same(e, f.BindEmployee(e, 7));   // the same binding again is harmless
		}

		[Fact]
		public void Nothing_without_an_employee_or_with_another_company_is_bound()
		{
			var (f, h) = Factory();
			Assert.Null(f.BindEmployee(BusinessContext.ForWorker(7), 7));
			Assert.Null(f.BindEmployee(Employee(5, 8), 7));
			Assert.Null(f.BindEmployee(Employee(5, 7), 0));
			Assert.Null(f.ScopeBoundContext);
			Assert.Null(h.CompanyId);
		}

		[Fact]
		public void A_scope_bound_to_someone_else_refuses_rather_than_act_as_them()
		{
			var (f, _) = Factory();
			var worker = f.ForWorker(7);
			Assert.Null(f.BindEmployee(Employee(5, 7), 7));
			Assert.Same(worker, f.ScopeBoundContext);
			var (g, _) = Factory();
			g.BindEmployee(Employee(5, 7), 7);
			Assert.Null(g.BindEmployee(Employee(6, 7), 7));
			Assert.Equal(5, g.ScopeBoundContext?.EmployeeId);
		}

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) return d.FullName;
			throw new InvalidOperationException("repo root not found");
		}

		/// THE CLOSED LIST. A new caller of the kernel seam is a deliberate decision: add it here with the stored row
		/// its employee id comes from. Today: the hospital interface (HospitalInterface.ActsAsEmployeeId).
		private static readonly string[] Callers = { "CrossBuy/BL/Hospital/HospitalMllpListener.cs" };

		[Fact]
		public void The_callers_of_BindEmployee_are_exactly_the_pinned_list()
		{
			var root = Root();
			var seam = new Regex(@"\bBindEmployee(Async)?\s*\(");
			var found = Directory.EnumerateFiles(Path.Combine(root, "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(p => !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
				.Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
				.Where(p => p != "CrossBuy/BL/Platform/BusinessContextFactory.cs")
				.Where(p => seam.IsMatch(File.ReadAllText(Path.Combine(root, p))))
				.OrderBy(p => p, StringComparer.Ordinal).ToArray();
			Assert.Equal(Callers, found);
			var src = File.ReadAllText(Path.Combine(root, Callers[0]));
			Assert.Contains("factory.BindEmployeeAsync(employeeId, companyId, ct)", src);
			Assert.Contains("BindAsync(sp.GetRequiredService<IBusinessContextAccessor>(), sp.GetRequiredService<IBusinessContextFactory>(), i.ActsAsEmployeeId, i.CompanyId, ct)", src);
			Assert.DoesNotContain("factory.ForWorker(", src);   // a device never runs as a company-only worker again
		}

		[Fact]
		public void A_device_picture_names_the_right_it_lacks()
		{
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy/BL/Hospital/HospitalImagingInbound.cs"));
			Assert.Contains("return (false, acc, null, HospitalImagingInboundRules.NoImagingRights);", src);
			Assert.Contains("r.Error == \"forbidden\" ? HospitalImagingInboundRules.NoFileRights : r.Error", src);
			Assert.True(CrossBuy.BL.Hospital.HospitalImagingInboundRules.NoFileRights.Length <= 64);   // fits a DICOM Error Comment
			Assert.True(CrossBuy.BL.Hospital.HospitalInterfaceInbound.EmployeeCannotAct.Length <= 64);
			var dicom = File.ReadAllText(Path.Combine(Root(), "CrossBuy/BL/Hospital/HospitalDicomStore.cs"));
			Assert.Contains("why ?? HospitalDicomStoreRules.NotOpen", dicom);
		}
	}
}
