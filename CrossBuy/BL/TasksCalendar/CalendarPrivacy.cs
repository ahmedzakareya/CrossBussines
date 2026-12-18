namespace CrossBuy.BL.TasksCalendar
{
	// SYSTEM-GAPS-MASTER §16 0.1: the people timeline, the resource view and the conflict check expand EVERY event
	// of the company (they must: "is Sara free at 10:00?" has to count her private appointment). What they must not
	// do is NAME it. An occurrence the reader may not read (ICalendarAccessService, action read) keeps its time,
	// so the slot still shows as taken, and loses its title, place and link: the same "busy slot, detail
	// withheld" rule WorkspaceAgendaService applies to a personal event on the agenda.
	public static class CalendarPrivacy
	{
		/// What a withheld slot is called, by the reader's language (the calendar screens' own rule).
		public static string BusyTitle()
			=> System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
			{
				"ar" => "مشغول",
				"fr" => "Occupé",
				_ => "Busy",
			};

		public static CalendarOccurrence Mask(CalendarOccurrence o) => new()
		{
			EventId = o.EventId, Title = BusyTitle(), StartUtc = o.StartUtc, EndUtc = o.EndUtc, AllDay = o.AllDay,
			LocalDate = o.LocalDate, IsRepeat = o.IsRepeat, OwnerEmpId = o.OwnerEmpId, Location = null, Masked = true,
		};

		public static IReadOnlyList<CalendarOccurrence> Mask(IEnumerable<CalendarOccurrence> list, ISet<int> readable)
			=> list.Select(o => readable.Contains(o.EventId) ? o : Mask(o)).ToList();

		public static CalendarTimelinePage Mask(CalendarTimelinePage p, ISet<int> readable) => new()
		{
			CompanyName = p.CompanyName, Day = p.Day, ZoneId = p.ZoneId, OccurrenceCount = p.OccurrenceCount,
			Occurrences = Mask(p.Occurrences, readable),
			Unassigned = Mask(p.Unassigned, readable),
			People = p.People.Select(r => new CalendarTimelineRow
			{
				EmployeeId = r.EmployeeId, EmployeeName = r.EmployeeName, PhotoUrl = r.PhotoUrl,
				BranchName = r.BranchName, BranchId = r.BranchId, Occurrences = Mask(r.Occurrences, readable),
			}).ToList(),
		};

		public static CalendarResourcePage Mask(CalendarResourcePage p, ISet<int> readable) => new()
		{
			Day = p.Day, ZoneId = p.ZoneId,
			Resources = p.Resources.Select(r => new CalendarResourceRow
			{
				ResourceId = r.ResourceId, Name = r.Name, Kind = r.Kind, Capacity = r.Capacity,
				Occurrences = Mask(r.Occurrences, readable),
			}).ToList(),
		};

		public static IReadOnlyList<CalendarConflict> Mask(IEnumerable<CalendarConflict> list, ISet<int> readable)
			=> list.Select(c => readable.Contains(c.EventId) ? c : new CalendarConflict
			{
				EventId = 0, Title = BusyTitle(), StartUtc = c.StartUtc, EndUtc = c.EndUtc,
				EmployeeId = c.EmployeeId, ResourceId = c.ResourceId, SubjectName = c.SubjectName,
			}).ToList();

		/// Every event id a page carries, so the caller asks the policy once per event, not once per cell.
		public static IEnumerable<int> EventIds(CalendarTimelinePage p)
			=> p.Occurrences.Concat(p.Unassigned).Concat(p.People.SelectMany(r => r.Occurrences)).Select(o => o.EventId).Distinct();

		public static IEnumerable<int> EventIds(CalendarResourcePage p)
			=> p.Resources.SelectMany(r => r.Occurrences).Select(o => o.EventId).Distinct();
	}
}
