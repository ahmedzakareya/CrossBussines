using System.Globalization;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// CUSTOM FIELDS ON TASKS, PER TASK TYPE  (Tasks hub §10.11, slice 005)
	//
	// No second copy: the definitions and values are CRM's own user-defined fields (CrmCustomFields /
	// CrmCustomFieldValues, saved through ICrmCustomFieldService) with EntityType "Task". The only addition is
	// CrmCustomFields.Scope = the task type a field belongs to (null = every task).
	// This service adds what a task needs on top: the fields that apply to ONE task (its type's + the general
	// ones), and validation of each value against its field (required, number, date, a listed option), with each
	// error keyed to its field so the screen shows it in red under that control.
	// =============================================================================================
	public sealed record TaskFieldDef(int Id, string Label, string? LabelEn, string FieldType, string? Options, string? OptionsEn,
		bool Required, int SortOrder, bool IsActive, string? Scope);

	public sealed record TaskFieldValue(TaskFieldDef Field, string? Value);

	public interface ITaskFieldService
	{
		/// Definitions for the settings screen. scope null = all task fields; "" = the general ones only.
		Task<List<TaskFieldDef>> FieldsAsync(int companyId, string? scope, CancellationToken ct = default);
		Task<TaskSkillWriteResult> SaveFieldAsync(int companyId, TaskFieldDef input, CancellationToken ct = default);
		/// The active fields that apply to this task (general + its type's), each with its stored value. Empty for another company's task.
		Task<List<TaskFieldValue>> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default);
		/// Errors keyed "f{fieldId}". Nothing is saved unless every value is valid.
		Task<TaskSkillWriteResult> SetValuesAsync(int companyId, int taskId, IReadOnlyDictionary<int, string?> values, CancellationToken ct = default);
		/// §10.15: the active fields a task of this type WILL carry (general + the type's), for a form shown before the task exists.
		Task<List<TaskFieldDef>> ForTypeAsync(int companyId, string? typeCode, CancellationToken ct = default);
	}

	public sealed class TaskFieldService : ITaskFieldService
	{
		public const string Entity = "Task";
		public static readonly string[] Types = { "Text", "Number", "Date", "Select", "Checkbox" };
		private const int MaxValueLength = 1000;

		private readonly CrossDbContext _db;
		private readonly ICrmCustomFieldService _crm;
		public TaskFieldService(CrossDbContext db, ICrmCustomFieldService crm) { _db = db; _crm = crm; }

		private static TaskFieldDef Def(CrmCustomField f) => new(f.ID, f.Label, f.LabelEn, f.FieldType, f.Options, f.OptionsEn, f.Required, f.SortOrder, f.IsActive, f.Scope);

		public async Task<List<TaskFieldDef>> FieldsAsync(int companyId, string? scope, CancellationToken ct = default)
		{
			if (companyId <= 0) return new();
			var q = _db.CrmCustomFields.AsNoTracking().Where(f => f.CompanyID == companyId && f.EntityType == Entity);
			if (scope != null) q = scope.Length == 0 ? q.Where(f => f.Scope == null) : q.Where(f => f.Scope == scope);
			return (await q.OrderBy(f => f.Scope).ThenBy(f => f.SortOrder).ThenBy(f => f.ID).ToListAsync(ct)).Select(Def).ToList();
		}

		public async Task<TaskSkillWriteResult> SaveFieldAsync(int companyId, TaskFieldDef input, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			var r = new TaskSkillWriteResult();
			string label = (input.Label ?? "").Trim();
			if (label.Length == 0) r.Errors["label"] = ("اكتب اسم الحقل.", "Enter the field's name.");
			else if (label.Length > 200) r.Errors["label"] = ("اسم الحقل أطول من 200 حرف.", "The name is longer than 200 characters.");
			if ((input.LabelEn ?? "").Trim().Length > 200) r.Errors["labelEn"] = ("الاسم الإنجليزي أطول من 200 حرف.", "The English name is longer than 200 characters.");
			if (!Types.Contains(input.FieldType)) r.Errors["fieldType"] = ("اختر نوع الحقل.", "Choose the field's type.");
			if (input.FieldType == "Select" && OptionsOf(input.Options).Count == 0)
				r.Errors["options"] = ("اكتب الخيارات، مفصولة بفواصل.", "Enter the options, separated by commas.");
			if (input.FieldType == "Select" && OptionsOf(input.Options).Count > 0 && !string.IsNullOrWhiteSpace(input.OptionsEn) && OptionsOf(input.OptionsEn).Count != OptionsOf(input.Options).Count)
				r.Errors["optionsEn"] = ("عدد الخيارات الإنجليزية يجب أن يساوي عدد الخيارات العربية.", "Give as many English options as Arabic ones.");
			string? scope = string.IsNullOrWhiteSpace(input.Scope) ? null : input.Scope.Trim();
			if (scope != null && !await _db.TaskTypes.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.Code == scope, ct))
				r.Errors["scope"] = ("نوع المهمة غير موجود.", "That task type does not exist.");
			if (input.Id > 0 && !await _db.CrmCustomFields.AsNoTracking().AnyAsync(f => f.ID == input.Id && f.CompanyID == companyId && f.EntityType == Entity, ct))
				r.Errors["form"] = ("الحقل غير موجود.", "The field does not exist.");
			if (!r.Ok) return r;

			var (ok, _, _) = await _crm.SaveFieldAsync(new CrmCustomField
			{
				ID = input.Id, CompanyID = companyId, EntityType = Entity, Label = label,
				LabelEn = string.IsNullOrWhiteSpace(input.LabelEn) ? null : input.LabelEn.Trim(), FieldType = input.FieldType,
				Options = input.FieldType == "Select" ? string.Join(",", OptionsOf(input.Options)) : null,
				OptionsEn = input.FieldType == "Select" && !string.IsNullOrWhiteSpace(input.OptionsEn) ? string.Join(",", OptionsOf(input.OptionsEn)) : null,
				Required = input.Required, SortOrder = input.SortOrder, IsActive = input.IsActive, Scope = scope,
			});
			return ok ? r : TaskSkillWriteResult.Fail("form", "تعذّر حفظ الحقل.", "The field could not be saved.");
		}

		public async Task<List<TaskFieldValue>> ForTaskAsync(int companyId, int taskId, CancellationToken ct = default)
		{
			var task = await _db.TaskItems.AsNoTracking().Where(t => t.ID == taskId && t.CompanyId == companyId)
				.Select(t => new { t.TaskTypeCode }).FirstOrDefaultAsync(ct);
			if (task == null) return new();
			string? type = task.TaskTypeCode;
			var fields = await _db.CrmCustomFields.AsNoTracking()
				.Where(f => f.CompanyID == companyId && f.EntityType == Entity && f.IsActive && (f.Scope == null || f.Scope == type))
				.OrderBy(f => f.Scope == null ? 0 : 1).ThenBy(f => f.SortOrder).ThenBy(f => f.ID).ToListAsync(ct);
			var ids = fields.Select(f => f.ID).ToList();
			var vals = await _db.CrmCustomFieldValues.AsNoTracking()
				.Where(v => v.CompanyID == companyId && v.EntityType == Entity && v.EntityId == taskId && ids.Contains(v.FieldId))
				.ToDictionaryAsync(v => v.FieldId, v => v.Value, ct);
			return fields.Select(f => new TaskFieldValue(Def(f), vals.GetValueOrDefault(f.ID))).ToList();
		}

		public async Task<List<TaskFieldDef>> ForTypeAsync(int companyId, string? typeCode, CancellationToken ct = default)
		{
			if (companyId <= 0) return new();
			string? type = string.IsNullOrWhiteSpace(typeCode) ? null : typeCode.Trim();
			return (await _db.CrmCustomFields.AsNoTracking()
				.Where(f => f.CompanyID == companyId && f.EntityType == Entity && f.IsActive && (f.Scope == null || f.Scope == type))
				.OrderBy(f => f.Scope == null ? 0 : 1).ThenBy(f => f.SortOrder).ThenBy(f => f.ID).ToListAsync(ct)).Select(Def).ToList();
		}

		public async Task<TaskSkillWriteResult> SetValuesAsync(int companyId, int taskId, IReadOnlyDictionary<int, string?> values, CancellationToken ct = default)
		{
			var applies = await ForTaskAsync(companyId, taskId, ct);
			if (applies.Count == 0) return TaskSkillWriteResult.Fail("form", "لا حقول لهذه المهمة.", "This task has no fields.");
			var r = Check(applies.Select(a => a.Field).ToList(), values, out var clean);
			if (!r.Ok) return r;
			await _crm.SaveValuesAsync(companyId, Entity, taskId, clean);
			return r;
		}

		/// The ONE validation of field values, used by the task's own field card and by the request form (§10.15), so a
		/// request cannot carry a value the task screen would refuse. Errors keyed "f{fieldId}"; `clean` holds the
		/// normalised values (a Select stored as its Arabic option, a number in invariant culture).
		public static TaskSkillWriteResult Check(IReadOnlyList<TaskFieldDef> fields, IReadOnlyDictionary<int, string?> values, out Dictionary<int, string?> clean)
		{
			var r = new TaskSkillWriteResult();
			clean = new Dictionary<int, string?>();
			foreach (var f in fields)
			{
				values.TryGetValue(f.Id, out var raw);
				string v = (raw ?? "").Trim();
				string key = "f" + f.Id;
				if (v.Length == 0)
				{
					if (f.Required)
					{
						r.Errors[key] = f.FieldType == "Checkbox" ? ("يجب تأكيد هذا الحقل.", "This must be ticked.") : ("هذا الحقل مطلوب.", "This field is required.");
						continue;
					}
					clean[f.Id] = null; continue;
				}
				if (v.Length > MaxValueLength) { r.Errors[key] = ("القيمة أطول من 1000 حرف.", "The value is longer than 1000 characters."); continue; }
				switch (f.FieldType)
				{
					case "Number":
						if (!decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) { r.Errors[key] = ("اكتب رقمًا.", "Enter a number."); continue; }
						v = n.ToString(CultureInfo.InvariantCulture); break;
					case "Date":
						if (!DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { r.Errors[key] = ("اختر تاريخًا صحيحًا.", "Choose a valid date."); continue; }
						v = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); break;
					case "Checkbox":
						if (v != "true" && v != "false") { r.Errors[key] = ("قيمة غير صحيحة.", "Invalid value."); continue; }
						if (f.Required && v != "true") { r.Errors[key] = ("يجب تأكيد هذا الحقل.", "This must be ticked."); continue; }
						break;
					case "Select":
						// The stored value is the ARABIC option (the CRM convention); an English pick is mapped to its Arabic twin.
						var ar = OptionsOf(f.Options); var en = OptionsOf(f.OptionsEn);
						int i = ar.IndexOf(v);
						if (i < 0 && en.Count == ar.Count) { i = en.IndexOf(v); if (i >= 0) v = ar[i]; }
						if (i < 0) { r.Errors[key] = ("اختر قيمة من القائمة.", "Choose a value from the list."); continue; }
						break;
				}
				clean[f.Id] = v;
			}
			return r;
		}

		public static List<string> OptionsOf(string? csv) =>
			(csv ?? "").Split(new[] { ',', '،' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
	}
}
