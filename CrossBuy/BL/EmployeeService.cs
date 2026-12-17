using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class EmployeeService : IEmployeeService
	{
		private readonly CrossDbContext _context;

		public EmployeeService(CrossDbContext context, CrossBuy.BL.Platform.IBusinessContextAccessor contexts)
		{
			_context = context;
			_contexts = contexts;
		}

		private readonly CrossBuy.BL.Platform.IBusinessContextAccessor _contexts;
		private const string EmployeeNotFoundOrNotYours = "Employee not found.";

		// §21 0.3. One sentence, also a resource key; it says nothing about whose login it is.
		public const string LoginBelongsToSomeoneElse = "This sign-in account is already in use and cannot be linked to this employee.";

		private async Task<int?> ResolveCallerCompanyAsync()
		{
			var ctx = await _contexts.TryGetCurrentAsync();
			return ctx is not null && ctx.CompanyId > 0 ? ctx.CompanyId : null;
		}

		private static ViewModel.EmployeeViewModel MapToViewModel(Employee emp, int? policyId = null)
		{
			return new ViewModel.EmployeeViewModel
			{
				ID            = emp.ID,
				FirstName     = emp.FirstName,
				LastName      = emp.LastName,
				FullName      = emp.FullName,
				FullNameEn    = emp.FullNameEn,
				Address       = emp.Address,
				PhoneNumber   = emp.PhoneNumber,
				Email         = emp.Email,
				UserId        = emp.UserId,
				ProfileImage  = emp.ProfileImage,
				Gender        = emp.Gender,
				MaritalStatus = emp.MaritalStatus,
				DateOfBirth   = emp.DateOfBirth,
				DateOfJoining = emp.DateOfJoining,
				JobTitleID    = emp.JobTitleID,
				BranchID      = emp.BranchID,
				EmpCompanyID  = emp.EmpCompanyID,
				ManufHourlyRate = emp.ManufHourlyRate,
				CivilIdNumber = emp.CivilIdNumber, PassportNumber = emp.PassportNumber, Religion = emp.Religion,
				Iban = emp.Iban, BankName = emp.BankName, EmergencyContactName = emp.EmergencyContactName,
				EmergencyContactPhone = emp.EmergencyContactPhone, EmergencyContactRelation = emp.EmergencyContactRelation,
				AttendanceDeviceId = emp.AttendanceDeviceId,
				PolicyID      = policyId
			};
		}

		public async Task<ViewModel.EmployeeViewModel> GetByIdAsync(int id)
		{
			var emp = await _context.Employee
				.Include(e => e.policyAssignments)
				.FirstOrDefaultAsync(e => e.ID == id);
			if (emp == null) return null;
			var policyId = emp.policyAssignments?.FirstOrDefault()?.LeavePolicyTypeID;
			return MapToViewModel(emp, policyId);
		}

		// =========================================================================================
		// THE EMPLOYEE DIRECTORY IS ONE COMPANY'S, NOT EVERY COMPANY'S.
		//
		// This read had no company predicate at all, and Employee is listed in
		// CompanyQueryFilters.DeliberatelyUnfiltered — "the company is resolved FROM it, filtering is
		// circular" — so the global filter does not cover it either. Nothing stood between a signed-in
		// user and every tenant's staff directory: name, job title, company, branch, email and phone.
		// Measured, not inferred: the administrator of a company holding exactly ONE employee opened
		// this screen and read ten people from two other companies.
		//
		// AN UNRESOLVED CALLER SEES NOBODY. This is a read, so there is no row whose own company could
		// stand in for the caller's the way SaveEmployeeAsync lets an existing employee keep theirs.
		// Both callers are HTTP screens that already render an empty list, so empty is the honest
		// answer rather than a degraded one.
		// =========================================================================================
		public async Task<List<ViewModel.EmployeeListItemDto>> GetAllAsync()
		{
			var callerCompany = await ResolveCallerCompanyAsync();
			if (callerCompany is null) return new List<ViewModel.EmployeeListItemDto>();

			return await _context.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == callerCompany.Value)
				// The DTO below hands the view both names, which is right - only the ORDER was decided by
				// the Arabic one, so an English list came out looking unsorted.
				.OrderByDisplayName()
				.Select(e => new ViewModel.EmployeeListItemDto
				{
					ID            = e.ID,
					FullName      = e.FullName,
					FullNameEn    = e.FullNameEn,
					ProfileImage  = e.ProfileImage,
					JobTitleAr    = e.JobTitle.TitleAr,
					JobTitleEn    = e.JobTitle.Title,
					CompanyAr     = e.Company.ComoanyNameAr,
					CompanyEn     = e.Company.CompanyName,
					BranchAr      = e.Branch.NameAr,
					BranchEn      = e.Branch.Name,
					CountryAr     = e.Country.CountryNameAr,
					CountryEn     = e.Country.CountryName,
					Email         = e.Email,
					PhoneNumber   = e.PhoneNumber,
					IsActive      = e.IsActive,
					DateOfJoining = e.DateOfJoining
				})
				.ToListAsync();
		}

		public async Task<ViewModel.EmployeeViewModel> GetEmployeeByUserIdAsync(string userId)
		{
			try
			{
				var emp = await _context.Employee
					.Include(e => e.policyAssignments)
					.FirstOrDefaultAsync(e => e.UserId == userId);
				if (emp == null) return null;
				var policyId = emp.policyAssignments?.FirstOrDefault()?.LeavePolicyTypeID;
				return MapToViewModel(emp, policyId);
			}
			catch (Exception ex)
			{
				Console.WriteLine(ex.Message);
				return null;
			}
		}

		private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

		public async Task<ViewModel.EmployeeViewModel> SaveEmployeeAsync(
			ViewModel.EmployeeViewModel model,
			Microsoft.AspNetCore.Http.IFormFile profileImage,
			string webRootPath)
		{
			if (model == null) throw new ArgumentNullException(nameof(model));

			// The caller's company, when a request context resolves at all.
			var callerCompany = await ResolveCallerCompanyAsync();
			var callerEmployeeIdForHistory = (await _contexts.TryGetCurrentAsync())?.EmployeeId;   // HR1: who made the change

			// A form that names a DIFFERENT company than the caller's is refused rather than quietly
			// ignored. Silently overwriting it would make an attempt to write into another tenant
			// indistinguishable from an ordinary save, both to the caller and in the logs.
			if (callerCompany is not null && model.EmpCompanyID.HasValue
				&& model.EmpCompanyID.Value != callerCompany.Value)
				throw new KeyNotFoundException(EmployeeNotFoundOrNotYours);

			// resolve existing employee: by ID → UserId → Email, WITHIN the caller's company when one
			// resolved. Every one of these lookups used to span all companies unconditionally, so
			// naming another tenant's row by id, user or address was enough to load and overwrite it.
			Employee emp = null;
			if (model.ID > 0)
			{
				emp = await _context.Employee.Include(e => e.policyAssignments)
					.FirstOrDefaultAsync(e => e.ID == model.ID
						&& (callerCompany == null || e.EmpCompanyID == callerCompany.Value));

				// Naming an id that exists in another company must be refused, not treated as "no such
				// employee" — otherwise the save would fall through and CREATE a row here instead.
				if (emp == null && await _context.Employee.AnyAsync(e => e.ID == model.ID))
					throw new KeyNotFoundException(EmployeeNotFoundOrNotYours);
			}
			if (emp == null && !string.IsNullOrEmpty(model.UserId))
				emp = await _context.Employee.Include(e => e.policyAssignments)
					.FirstOrDefaultAsync(e => e.UserId == model.UserId
						&& (callerCompany == null || e.EmpCompanyID == callerCompany.Value));
			if (emp == null && !string.IsNullOrEmpty(model.Email))
				emp = await _context.Employee.Include(e => e.policyAssignments)
					.FirstOrDefaultAsync(e => e.Email == model.Email
						&& (callerCompany == null || e.EmpCompanyID == callerCompany.Value));

			var isNew = emp == null;

			// With no resolved context there is no caller company to stamp. An existing employee keeps
			// the company already on their row; a brand-new one has nothing safe to take, so it stops.
			if (callerCompany is null)
			{
				if (isNew)
					throw new InvalidOperationException(
						"No company could be resolved for the caller, so a new employee may not be created.");

				// A form naming a company other than the employee's own is still a move attempt, and is
				// still refused — the "cannot move an employee between companies" rule does not depend
				// on a request context existing.
				if (model.EmpCompanyID.HasValue && model.EmpCompanyID.Value != emp.EmpCompanyID)
					throw new KeyNotFoundException(EmployeeNotFoundOrNotYours);
			}
			if (isNew)
			{
				emp = new Employee();

				// A NEW EMPLOYEE STARTS ACTIVE. Nothing set IsActive on this path, so every employee
				// created through the screen was saved inactive — and the form has no field to change
				// it, so there was no way back. An inactive employee is refused a grant
				// ("Employee N is inactive and cannot receive a new grant"), which is how this surfaced:
				// a brand-new hire could be created and then given no role at all.
				//
				// Only on CREATE: an existing employee keeps whatever IsActive they already had, so
				// editing somebody's phone number cannot silently reactivate a leaver.
				emp.IsActive = true;

				_context.Employee.Add(emp);
			}

			emp.FirstName     = model.FirstName;
			emp.LastName      = model.LastName;
			emp.FullName      = string.IsNullOrWhiteSpace(model.FullName)
								? (model.FirstName + " " + model.LastName).Trim()
								: model.FullName;
			emp.Address       = model.Address ?? emp.Address ?? string.Empty;        // NOT NULL column — default empty when absent
			emp.PhoneNumber   = model.PhoneNumber ?? emp.PhoneNumber ?? string.Empty; // NOT NULL column — default empty when absent
			emp.Email         = model.Email;
			// A LOGIN IS LINKED ONCE, TO ONE PERSON (§21 0.3). This line used to copy the posted UserId as-is,
			// and the screen links any account found by e-mail across every tenant, so company A's HR could
			// attach company B's administrator login to an employee of A. Employee, PortalUser and
			// HospitalPortalAccount are all unfiltered, so these checks see every company.
			//   - an employee who already has a login keeps it (no swapping through a hidden field);
			//   - a login held by any other employee row is refused here, in words. The database already allows
			//     one employee row per login (unique IX_Employee_UserId), so this only turns its raw
			//     "saving the entity changes" failure into an answer;
			//   - a login held by a client-portal contact or a patient-portal account is refused. Those rows
			//     are NOT covered by that index, and they were the real cross-tenant hole: another company's
			//     customer or patient login could become an employee login here.
			if (!string.IsNullOrWhiteSpace(model.UserId) && model.UserId != emp.UserId)
			{
				if (!string.IsNullOrEmpty(emp.UserId)
					|| await _context.Employee.AnyAsync(e => e.UserId == model.UserId && e.ID != emp.ID)
					|| await _context.Set<CrossBuy.Models.Context.Portal.PortalUser>().AnyAsync(p => p.UserId == model.UserId)
					|| await _context.Set<CrossBuy.Models.Context.Hospital.HospitalPortalAccount>().AnyAsync(a => a.UserId == model.UserId))
					throw new InvalidOperationException(LoginBelongsToSomeoneElse);
				emp.UserId = model.UserId;
			}
			emp.Gender        = model.Gender        ?? emp.Gender        ?? string.Empty;
			emp.MaritalStatus = model.MaritalStatus ?? emp.MaritalStatus ?? string.Empty;

			if (model.DateOfBirth.HasValue)   emp.DateOfBirth  = model.DateOfBirth.Value;
			if (model.DateOfJoining.HasValue) emp.DateOfJoining = model.DateOfJoining.Value;
			emp.ManufHourlyRate = (model.ManufHourlyRate.HasValue && model.ManufHourlyRate.Value > 0) ? model.ManufHourlyRate : null;
			// HR1: what the tracked fields were BEFORE this save, so a change is written to EmployeeHistory with its date.
			var before = isNew ? null : new { emp.JobTitleID, emp.BranchID, emp.DepartmentID, emp.EmploymentType, emp.Iban, emp.CivilIdNumber, emp.BankName };
			if (model.JobTitleID.HasValue)    emp.JobTitleID   = model.JobTitleID.Value;
			if (model.BranchID.HasValue)      emp.BranchID     = model.BranchID.Value;
			// HR1 identity, bank and emergency contact (each optional; an empty field clears it)
			emp.CivilIdNumber = Clean(model.CivilIdNumber); emp.PassportNumber = Clean(model.PassportNumber); emp.Religion = Clean(model.Religion);
			emp.Iban = Clean(model.Iban)?.Replace(" ", "").ToUpperInvariant(); emp.BankName = Clean(model.BankName);
			emp.EmergencyContactName = Clean(model.EmergencyContactName); emp.EmergencyContactPhone = Clean(model.EmergencyContactPhone);
			emp.EmergencyContactRelation = Clean(model.EmergencyContactRelation);
			emp.AttendanceDeviceId = Clean(model.AttendanceDeviceId);   // HR5: unique per company (the index refuses a duplicate)

			// THE COMPANY IS STAMPED, NOT ACCEPTED. This line used to read
			// `if (model.EmpCompanyID.HasValue) emp.EmpCompanyID = model.EmpCompanyID.Value;`, which let
			// the posted form decide the tenant on create AND on update — so an employee could also be
			// MOVED out of the caller's company. It is the resolved company on both paths now; with no
			// context the row keeps what it already had. A mismatch was refused above either way.
			if (callerCompany is not null) emp.EmpCompanyID = callerCompany.Value;
			// previously dropped on save — needed by the hire→employee flow (all nullable, non-breaking)
			if (!string.IsNullOrWhiteSpace(model.FullNameEn)) emp.FullNameEn = model.FullNameEn;
			if (model.CountryID.HasValue)     emp.CountryID    = model.CountryID.Value;
			if (model.DepartmentID.HasValue)  emp.DepartmentID = model.DepartmentID.Value;
			if (!string.IsNullOrWhiteSpace(model.EmploymentType)) emp.EmploymentType = model.EmploymentType;

			// handle profile image
			if (profileImage != null && profileImage.Length > 0 && !string.IsNullOrEmpty(webRootPath))
			{
				emp.ProfileImage = await StoreProfileImageAsync(profileImage, webRootPath);
			}
			if (string.IsNullOrEmpty(emp.ProfileImage)) emp.ProfileImage = string.Empty;   // NOT NULL column — default empty when no image uploaded

			// HR1: the effective-dated history — a hire, or each tracked field that changed, dated today.
			void Track(string field, object? oldV, object? newV)
			{
				if (Equals(oldV, newV)) return;
				_context.EmployeeHistory.Add(new EmployeeHistory { Employee = emp, CompanyID = emp.EmpCompanyID, Field = field,
					OldValue = oldV?.ToString(), NewValue = newV?.ToString(), EffectiveFrom = DateTime.Today, ChangedByEmployeeId = callerEmployeeIdForHistory,
					ChangedAt = DateTime.UtcNow });   // set explicitly: EF sends the CLR default (0001-01-01) over the column's SYSUTCDATETIME() default
			}
			if (isNew) Track("Hire", null, emp.DateOfJoining.ToString("yyyy-MM-dd"));
			else if (before != null)
			{
				Track("JobTitle", before.JobTitleID, emp.JobTitleID);
				Track("Branch", before.BranchID, emp.BranchID);
				Track("Department", before.DepartmentID, emp.DepartmentID);
				Track("EmploymentType", before.EmploymentType, emp.EmploymentType);
				// 2026-11-10: where the salary goes and who it is for. An IBAN edited here used to leave NO trace, so a salary
				// could be redirected silently; the IBAN is recorded masked to its last four characters (as the Excel import does).
				if (!Equals(before.Iban, emp.Iban)) Track("Iban", CrossBuy.BL.Hr.HrBankDetailsImport.Mask(before.Iban), CrossBuy.BL.Hr.HrBankDetailsImport.Mask(emp.Iban));
				Track("CivilId", before.CivilIdNumber, emp.CivilIdNumber);
				Track("BankName", before.BankName, emp.BankName);
			}

			try
			{
				await _context.SaveChangesAsync();
			}
			catch (Microsoft.EntityFrameworkCore.DbUpdateException)
			{
				// unique constraint hit — return the existing record
				// Scoped like the lookups above: the recovery path must not hand back another company's
				// employee record just because a unique constraint happened to collide with it.
				Employee existing = null;
				if (!string.IsNullOrEmpty(model.UserId))
					existing = await _context.Employee.Include(e => e.policyAssignments)
						.FirstOrDefaultAsync(e => e.UserId == model.UserId
							&& (callerCompany == null || e.EmpCompanyID == callerCompany.Value));
				if (existing == null && !string.IsNullOrEmpty(model.Email))
					existing = await _context.Employee.Include(e => e.policyAssignments)
						.FirstOrDefaultAsync(e => e.Email == model.Email
							&& (callerCompany == null || e.EmpCompanyID == callerCompany.Value));
				if (existing != null)
				{
					var existingPolicy = existing.policyAssignments?.FirstOrDefault()?.LeavePolicyTypeID;
					return MapToViewModel(existing, existingPolicy);
				}
				throw;
			}

			// sync PolicyAssignments
			if (model.PolicyID.HasValue && model.PolicyID.Value > 0)
			{
				var assignment = (emp.policyAssignments ?? new List<PolicyAssignments>()).FirstOrDefault();
				if (assignment == null)
				{
					_context.PolicyAssignments.Add(new PolicyAssignments
					{
						EmployeeID       = emp.ID,
						LeavePolicyTypeID = model.PolicyID.Value
					});
				}
				else
				{
					assignment.LeavePolicyTypeID = model.PolicyID.Value;
				}
				await _context.SaveChangesAsync();
			}

			// reload with assignments to get final PolicyID
			await _context.Entry(emp).Collection(e => e.policyAssignments).LoadAsync();
			var policyId = emp.policyAssignments?.FirstOrDefault()?.LeavePolicyTypeID;
			return MapToViewModel(emp, policyId);
		}

		public async Task<ViewModel.EmployeeViewModel> SaveEmployeeImageAsync(
			int employeeId,
			Microsoft.AspNetCore.Http.IFormFile profileImage,
			string webRootPath)
		{
			if (profileImage == null || profileImage.Length == 0) throw new ArgumentNullException(nameof(profileImage));
			var emp = await _context.Employee.FirstOrDefaultAsync(e => e.ID == employeeId);
			if (emp == null) throw new KeyNotFoundException("Employee not found");

			if (!string.IsNullOrEmpty(webRootPath))
			{
				emp.ProfileImage = await StoreProfileImageAsync(profileImage, webRootPath);
				await _context.SaveChangesAsync();
			}
			return MapToViewModel(emp);
		}

		// ONE place the photo is written, because the failure mode is the same at both call sites and it is
		// not a programming error: on a deployed server the application pool identity frequently has no write
		// right on wwwroot\uploads. The raw exception says "Access to the path 'C:\inetpub\...' is denied",
		// which reaches the browser through SaveEmployee's `ex.Message` — it publishes the server's absolute
		// layout to anyone who can open the screen, and it tells the person reading it nothing they can act on.
		// Rethrown as one sentence naming the RELATIVE folder and the fix.
		// RETIRED 2026-11-08 (owner rule: every file, pictures included, lives in the File Manager). A photo is stored by
		// CrossBuy.BL.Hr.HrFileStore on the Central Document Platform once the employee exists; nothing here may write
		// under wwwroot/uploads again, so a caller that still passes a file fails loudly instead of quietly doing so.
		private static Task<string> StoreProfileImageAsync(
			Microsoft.AspNetCore.Http.IFormFile profileImage, string webRootPath)
			=> throw new InvalidOperationException("The employee photo is stored through the File Manager; save the employee, then upload the photo.");
	}
}
