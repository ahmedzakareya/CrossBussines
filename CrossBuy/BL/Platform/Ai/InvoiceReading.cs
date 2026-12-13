using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// WHICH VENDOR, WHICH ITEM — matching the words read off a photographed invoice to the company's own records.
	//
	// The reading service returns words («شركة الخليج للتوريدات», «قفازات طبية»); the form needs ids. This finds
	// them by STEMS (folded, article and clitics off — ArabicLexicon), never by the raw string: «للتوريدات» must
	// meet «التوريدات», and «الفواتير» must meet «فواتير».
	//
	// IT PREFERS NO ANSWER TO A WRONG ONE. A match must cover most of what was read, and two equally good
	// candidates are no match at all: the line stays unlinked and the person picks the item. A wrong item
	// prefilled is worse than an empty one — it gets saved because it looked done.
	// =================================================================================================
	public static class InvoiceReading
	{
		public sealed record Candidate(int Id, string Code, string Name, string? NameEn, decimal Cost = 0m);

		/// Legal forms and filler that every supplier name carries: they say nothing about WHICH supplier.
		private static readonly HashSet<string> NameFiller = new(StringComparer.Ordinal)
		{
			"شركه", "شركة", "مؤسسه", "مؤسسة", "مكتب", "مصنع", "ذمم", "مساهمه", "محدوده", "ش", "م",
			"company", "co", "ltd", "llc", "inc", "est", "corp", "the", "and", "&", "wll", "spc",
		};

		/// The words of a name or description that can tell one record from another.
		public static HashSet<string> Marks(string? text)
		{
			var set = new HashSet<string>(StringComparer.Ordinal);
			foreach (var raw in ArabicText.Words(text))
			{
				var w = raw.Trim('.', ',', '(', ')', '-', '—', ':', '/', '|');
				if (w.Length == 0 || NameFiller.Contains(w)) continue;
				var stem = ArabicLexicon.Stem(w);
				if (stem.Length == 0 || NameFiller.Contains(stem)) continue;
				set.Add(stem);
			}
			return set;
		}

		/// THE KEY A READING IS REMEMBERED BY: its distinctive stems, sorted, so «Dell لابتوب» and «لابتوب Dell» -
		/// and «اللابتوب» - are one key. Empty when nothing distinctive was read.
		public static string Key(string? read)
		{
			var k = string.Join(" ", Marks(read).OrderBy(m => m, StringComparer.Ordinal));
			return k.Length > 200 ? k[..200] : k;
		}

		/// How much of what was READ a record's name accounts for, 0..1. Two stems meet when equal, or when one
		/// begins the other and both have three letters or more («توريد» / «توريدات» survives a stemmer's miss).
		public static double Cover(HashSet<string> read, HashSet<string> name)
		{
			if (read.Count == 0 || name.Count == 0) return 0;
			int hit = read.Count(r => name.Any(n => Meet(r, n)));
			return (double)hit / read.Count;
		}

		private static bool Meet(string a, string b)
		{
			if (a == b) return true;
			if (a.Length < 3 || b.Length < 3) return false;
			if (char.IsDigit(a[0]) || char.IsDigit(b[0])) return false;   // «500» meets only «500»
			// a stem the stemmer left long («توريدات») still meets its short form («توريد») - if the short one is most
			// of the long one. A screen («شاشه») against gauze («شاش») is then settled by COVER, not here: one shared
			// word of two read is not enough.
			var (s, l) = a.Length <= b.Length ? (a, b) : (b, a);
			return l.StartsWith(s, StringComparison.Ordinal) && s.Length * 4 >= l.Length * 3;
		}

		/// The ONE candidate that covers at least <paramref name="floor"/> of what was read, or null — none
		/// does, or two do equally well. Ties break towards the shorter name (it says less that was not read).
		public static Candidate? Best(string? read, IEnumerable<Candidate> candidates, double floor = 0.6)
		{
			var want = Marks(read);
			if (want.Count == 0) return null;
			// the whole name, letter for letter once spaces and O/0 are set aside, is stronger than any partial cover
			if (Glued(read, candidates) is { } whole) return whole;
			var scored = candidates
				.Select(c =>
				{
					var ar = Marks(c.Name); var en = Marks(c.NameEn);
					var a = Cover(want, ar); var e = Cover(want, en);
					return (c, score: Math.Max(a, e), size: a >= e ? ar.Count : en.Count);
				})
				.Where(x => x.score >= floor)
				.OrderByDescending(x => x.score).ThenBy(x => x.size)
				.Take(2).ToList();
			if (scored.Count == 0) return null;
			if (scored.Count == 2 && scored[0].score == scored[1].score && scored[0].size == scored[1].size) return null;
			return scored[0].c;
		}

		/// A NAME READ WITHOUT ITS SPACES, OR WITH O FOR 0: a PDF's text often comes out «موردالطاقة» for «مورد الطاقة»,
		/// and then no word of it meets a word of the name. Compared with every space removed, the ONE record whose whole name it is
		/// answers; two such records are no answer.
		public static Candidate? Glued(string? read, IEnumerable<Candidate> candidates)
		{
			// the letter O and the digit 0 are one shape to OCR («ZZ-STEPO-VEN» for «ZZ-STEP0-VEN»)
			static string Squash(string? t) => string.Concat(ArabicText.Words(t)).ToLowerInvariant().Replace('o', '0');
			var want = Squash(read);
			if (want.Length < 4) return null;
			var hits = candidates.Where(c => Squash(c.Name) == want || (c.NameEn != null && Squash(c.NameEn) == want)).Take(2).ToList();
			return hits.Count == 1 ? hits[0] : null;
		}

		/// A VENDOR WHOSE WHOLE NAME IS PRINTED ON THE PAGE - found without the model. The model once took the
		/// page's «طباعة» (Print) button for the supplier; the vendor's own name was on the page all along. A record
		/// counts when one line of the page holds every distinctive word of its name; the longest such name wins,
		/// and two equally long ones are no answer.
		public static Candidate? FoundOnPage(IEnumerable<string> lines, IEnumerable<Candidate> candidates)
		{
			var page = new List<HashSet<string>>();
			foreach (var line in lines)
			{
				page.Add(Marks(line.Replace(" | ", " ")));
				foreach (var cell in line.Split(" | ")) page.Add(Marks(cell));
			}
			page.RemoveAll(m => m.Count == 0);
			if (page.Count == 0) return null;
			var hits = new List<(Candidate c, int size)>();
			foreach (var c in candidates)
			{
				int size = 0;
				foreach (var name in new[] { c.Name, c.NameEn })
				{
					var m = Marks(name);
					if (m.Count > size && page.Any(p => Cover(m, p) >= 1.0)) size = m.Count;
				}
				if (size > 0) hits.Add((c, size));
			}
			if (hits.Count == 0) return null;
			int top = hits.Max(h => h.size);
			var best = hits.Where(h => h.size == top).ToList();
			return best.Count == 1 ? best[0].c : null;
		}

		/// THE RECORDS NAMED EXACTLY AS READ - every distinctive word, no more, no fewer. When there are several
		/// («لابتوب Dell» under two codes) none is a wrong answer by its name: the caller chooses between them by
		/// how the company has used them, and says so.
		public static IReadOnlyList<Candidate> SameName(string? read, IEnumerable<Candidate> candidates)
		{
			var want = Marks(read);
			if (want.Count == 0) return Array.Empty<Candidate>();
			return candidates.Where(c => Marks(c.Name).SetEquals(want) || Marks(c.NameEn).SetEquals(want)).ToList();
		}

		/// THE CLOSEST RECORDS, for the person to choose from when <see cref="Best"/> would not choose: two items
		/// with the very same name («لابتوب Dell» twice), or a description that only half meets a name. Best first;
		/// anything sharing less than <paramref name="floor"/> of what was read is not offered, so a list of
		/// strangers never looks like a list of answers.
		public static IReadOnlyList<Candidate> Similar(string? read, IEnumerable<Candidate> candidates, int take = 5, double floor = 0.34)
		{
			var want = Marks(read);
			if (want.Count == 0 || take <= 0) return Array.Empty<Candidate>();
			var list = candidates as IList<Candidate> ?? candidates.ToList();
			var byWords = list
				.Select(c =>
				{
					var ar = Marks(c.Name); var en = Marks(c.NameEn);
					var a = Cover(want, ar); var e = Cover(want, en);
					return (c, score: Math.Max(a, e), size: a >= e ? ar.Count : en.Count);
				})
				.Where(x => x.score >= floor)
				.OrderByDescending(x => x.score).ThenBy(x => x.size).ThenBy(x => x.c.Id)
				.Take(take).Select(x => x.c).ToList();
			if (byWords.Count >= take) return byWords;
			// THEN BY LETTERS: handwriting is read a letter or two wrong in every word («عدو الطاقم» for «مورد الطاقة»,
			// «لكب توب» for «لابتوب»), so no word meets. A record most of whose letter pairs are in what was read is still
			// offered - after the word matches, and only as a choice for the person, never chosen on its own.
			var have = Pairs(read);
			if (have.Count < 3) return byWords;
			var taken = new HashSet<int>(byWords.Select(c => c.Id));
			var byLetters = list.Where(c => !taken.Contains(c.Id))
				.Select(c => (c, score: Math.Max(PairCover(have, Pairs(c.Name)), PairCover(have, Pairs(c.NameEn)))))
				.Where(x => x.score >= 0.4)
				.OrderByDescending(x => x.score).ThenBy(x => x.c.Id)
				.Take(take - byWords.Count).Select(x => x.c);
			return byWords.Concat(byLetters).ToList();
		}

		/// The letter pairs of a text with its spaces removed (folded as every match here folds it).
		private static HashSet<string> Pairs(string? t)
		{
			var s = string.Concat(ArabicText.Words(t)).ToLowerInvariant();
			var set = new HashSet<string>(StringComparer.Ordinal);
			for (int i = 0; i + 1 < s.Length; i++) set.Add(s.Substring(i, 2));
			return set;
		}

		/// How much of a NAME's letter pairs were read, 0..1; a name of under four pairs says too little to count.
		private static double PairCover(HashSet<string> read, HashSet<string> name)
			=> name.Count < 4 ? 0 : (double)name.Count(read.Contains) / name.Count;
	}
}
