using System;
using System.Globalization;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// THE REPLY FOLLOWS THE PERSON, NOT THE SCREEN.
	//
	// The owner typed «you wiht me ?» and was answered, in Arabic, that his sentence was not
	// understood. Both halves of that are wrong and they are separate faults. This file fixes the
	// one that is about language.
	//
	// WHAT WAS ACTUALLY HAPPENING. Every reply in this layer is an AskText — an Arabic half and an
	// English half — and which half is printed was decided by `CultureInfo.CurrentUICulture`, i.e.
	// by the language switch at the top of the screen, and by nothing else. So on an Arabic screen
	// EVERY answer came out Arabic, including the answer to a sentence typed in English. The
	// assistant was not ignoring him; it was reading his question in one language and replying in
	// another, which is a strange thing to do to somebody and reads as not having understood.
	//
	// WHY THE SCREEN WAS THE WRONG THING TO ASK. The screen's language is a setting somebody chose
	// once, often not the person now typing — a shift handover, a shared desk, a browser default.
	// The sentence in the box was typed by the person who is standing there, three seconds ago, on
	// purpose. Between a stale setting and a fresh act, the fresh act is the better evidence of
	// what this person wants to read. Same rule as everywhere else in this layer: evidence wins.
	//
	// WORDS ONLY, NEVER FIGURES. This sets CurrentUICulture, which chooses which half of an AskText
	// is printed, and deliberately NOT CurrentCulture, which decides how a number, a date and a
	// currency are written. A desk configured to show ٢٠٬٧٢٦٫٣١ keeps showing it that way when
	// somebody types an English question — the wording follows the writer, the figures follow the
	// screen they are being read on, and nobody's totals change shape because of how a question
	// was phrased.
	// =================================================================================================
	public static class ReplyLanguage
	{
		private static readonly CultureInfo Arabic = CultureInfo.GetCultureInfo("ar");
		private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

		/// <summary>The language this sentence is written in, or null when it does not say.</summary>
		/// <remarks>
		/// COUNTED, NOT GUESSED, AND IT HAS TO SURVIVE MIXED SENTENCES because this product's are:
		/// «سجل مريض جديد فهد القلاف Fahad Alqallaf» carries a Latin name inside an Arabic instruction, and
		/// «Register a new patient نورة السالم» carries an Arabic name inside an English one. The
		/// instruction is almost always the longer part, so a simple majority of LETTERS gets both
		/// right without anybody declaring which words are instructions.
		///
		/// A TIE SAYS NOTHING, and says it honestly: the screen's own language is then kept, which
		/// is exactly the behaviour this layer had before. Likewise a sentence with no letters at
		/// all — a file number, a telephone — tells us nothing about a person's language, and
		/// guessing from one digit would make the same desk answer in two languages by accident.
		/// </remarks>
		public static CultureInfo? Of(string? question)
		{
			if (string.IsNullOrWhiteSpace(question)) return null;

			int arabic = 0, latin = 0;
			foreach (var ch in question)
			{
				// The Arabic block, and the supplement that carries ی, ک and friends. Digits are
				// excluded on purpose: Arabic-Indic digits are written by people typing English on
				// an Arabic keyboard as readily as by anybody else.
				if (ch is >= 'ء' and <= 'غ' or >= 'ف' and <= 'ي'
					or >= 'ٱ' and <= 'ۓ') arabic++;
				else if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin++;
			}

			// TWO LETTERS IS NOT A LANGUAGE. «ok», «no», a stray «م» — too little to turn a whole
			// screen’s wording on, so the screen keeps what it had.
			if (arabic + latin < 4) return null;
			if (arabic > latin) return Arabic;
			if (latin > arabic) return English;
			return null;
		}

		/// <summary>Makes the rest of THIS request answer in the language the question was asked in.</summary>
		/// <remarks>
		/// Scoped to one request and nothing else: CurrentUICulture flows with the async context,
		/// so a change made here is copied into this call’s flow and is invisible to every other
		/// request being served at the same time. Nothing is restored afterwards because there is
		/// nothing shared to restore.
		///
		/// Called at the two doors a sentence can arrive through — the planner and the
		/// conversation — so every AskText printed below either of them follows it, without forty
		/// call sites each having to remember.
		/// </remarks>
		public static void Follow(string? question)
		{
			var said = Of(question);
			if (said != null) CultureInfo.CurrentUICulture = said;
		}
	}
}
