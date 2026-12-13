using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.11: custom fields on tasks are CRM's user-defined fields with EntityType Task and a Scope (task type).
	// A task gets the general fields and its own type's; each value is checked against its field, every refusal keyed to it,
	// and nothing is saved while any value is wrong. The CRM fields screen never lists task fields.
	public class TasksHubFieldTests
	{
		private const int Co = 1, OtherCo = 2;
		private static readonly DateTime Now = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);

		private static (TaskFieldService Svc, CrmCustomFieldService Crm) Services(PlatformTestHost host)
		{
			var crm = new CrmCustomFieldService(host.Db);
			return (new TaskFieldService(host.Db, crm), crm);
		}

		private static TaskItem Task(int co, string? type) => new()
		{
			CompanyId = co, Title = "t", Status = TaskStatuses.New, TaskTypeCode = type, CreatedByEmployeeId = 1, CreatedAt = Now,
		};

		[Fact]
		public async Task A_field_is_refused_field_by_field_and_saved_with_its_task_type()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.TaskTypes.Add(new TaskType { CompanyId = Co, Code = "Lab.Sample", NameAr = "عيّنة", Module = "Hospital", CreatedAt = Now });
			host.Seed.TaskTypes.Add(new TaskType { CompanyId = OtherCo, Code = "Other.Type", NameAr = "آخر", Module = "Hospital", CreatedAt = Now });
			await host.Seed.SaveChangesAsync();
			var (svc, crm) = Services(host);

			var bad = await svc.SaveFieldAsync(Co, new TaskFieldDef(0, " ", null, "Select", "", "a,b", false, 0, true, "Other.Type"));
			Assert.Equal(new[] { "label", "options", "scope" }, bad.Errors.Keys.OrderBy(k => k).ToArray());
			var mismatch = await svc.SaveFieldAsync(Co, new TaskFieldDef(0, "الأولوية", null, "Select", "عاجل,عادي", "Urgent", false, 0, true, null));
			Assert.Equal(new[] { "optionsEn" }, mismatch.Errors.Keys.ToArray());
			Assert.Empty(await host.Seed.CrmCustomFields.ToListAsync());

			var ok = await svc.SaveFieldAsync(Co, new TaskFieldDef(0, "رقم العيّنة", "Sample no.", "Text", null, null, true, 1, true, "Lab.Sample"));
			Assert.True(ok.Ok);
			var row = Assert.Single(await host.Seed.CrmCustomFields.ToListAsync());
			Assert.Equal(("Task", "Lab.Sample", true), (row.EntityType, row.Scope, row.Required));
			// The CRM fields screen (no type asked) never lists it; asking for Task does.
			Assert.Empty(await crm.GetFieldsAsync(Co, null, false));
			Assert.Single(await crm.GetFieldsAsync(Co, "Task", false));
		}

		[Fact]
		public async Task A_task_gets_the_general_fields_and_its_types_and_bad_values_save_nothing()
		{
			using var host = new PlatformTestHost(companyId: Co);
			CrmCustomField F(string label, string kind, string? scope, bool req = false, string? opts = null, string? optsEn = null, bool active = true, int co = Co)
			{
				var f = new CrmCustomField { CompanyID = co, EntityType = "Task", FieldKey = "k" + label, Label = label, FieldType = kind, Scope = scope, Required = req, Options = opts, OptionsEn = optsEn, IsActive = active };
				host.Seed.CrmCustomFields.Add(f); return f;
			}
			var general = F("ملاحظة", "Text", null);
			var sample = F("رقم العيّنة", "Text", "Lab.Sample", req: true);
			var weight = F("الوزن", "Number", "Lab.Sample");
			var level = F("المستوى", "Select", "Lab.Sample", opts: "عاجل,عادي", optsEn: "Urgent,Normal");
			var taken = F("تاريخ السحب", "Date", "Lab.Sample");
			F("حقل موقوف", "Text", "Lab.Sample", active: false);
			F("حقل نوع آخر", "Text", "Stock.Count");
			F("حقل شركة أخرى", "Text", null, co: OtherCo);
			var lab = Task(Co, "Lab.Sample"); var foreign = Task(OtherCo, "Lab.Sample");
			host.Seed.TaskItems.AddRange(lab, foreign);
			await host.Seed.SaveChangesAsync();
			var (svc, _) = Services(host);

			var applies = await svc.ForTaskAsync(Co, lab.ID);
			Assert.Equal(new[] { general.ID, sample.ID, weight.ID, level.ID, taken.ID }, applies.Select(a => a.Field.Id).ToArray());
			Assert.Empty(await svc.ForTaskAsync(Co, foreign.ID));

			var bad = await svc.SetValuesAsync(Co, lab.ID, new Dictionary<int, string?>
				{ [general.ID] = "x", [sample.ID] = " ", [weight.ID] = "ثقيل", [level.ID] = "Later", [taken.ID] = "13/12/2026" });
			Assert.Equal(new[] { "f" + sample.ID, "f" + weight.ID, "f" + level.ID, "f" + taken.ID }.OrderBy(k => k), bad.Errors.Keys.OrderBy(k => k));
			Assert.Empty(await host.Seed.CrmCustomFieldValues.ToListAsync());   // all or nothing

			var good = await svc.SetValuesAsync(Co, lab.ID, new Dictionary<int, string?>
				{ [sample.ID] = "S-77", [weight.ID] = "2.50", [level.ID] = "Urgent", [taken.ID] = "2026-12-13", [9999] = "ignored" });
			Assert.True(good.Ok);
			var vals = (await host.Seed.CrmCustomFieldValues.AsNoTracking().ToListAsync()).ToDictionary(v => v.FieldId, v => v.Value);
			Assert.Equal("S-77", vals[sample.ID]);
			Assert.Equal("2.50", vals[weight.ID]);
			Assert.Equal("عاجل", vals[level.ID]);              // an English pick is stored as its Arabic option
			Assert.Equal("2026-12-13", vals[taken.ID]);
			Assert.False(vals.ContainsKey(9999));
			Assert.All(await host.Seed.CrmCustomFieldValues.ToListAsync(), v => Assert.Equal(("Task", lab.ID, Co), (v.EntityType, v.EntityId, v.CompanyID)));
		}
	}
}
