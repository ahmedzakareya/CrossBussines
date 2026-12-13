namespace CrossBuy.BL
{
    /// <summary>
    /// ONE folding of Arabic, for MATCHING only — never for storage or display.
    /// </summary>
    /// <remarks>
    /// Arabic arrives written several ways for the same word: "الأصناف" and "الاصناف", "مستشفى" and
    /// "مستشفي", "الفاتورة" and "الفاتوره". A person typing any of them means the same screen, so a
    /// matcher that compares the raw strings fails for reasons the person cannot see and cannot fix.
    ///
    /// This folding was written for the assistant's intent matcher and lived private inside it. It is
    /// here because the header search box now needs exactly the same question answered — and the one
    /// thing worse than no folding is TWO foldings that drift, so that the same word finds a screen
    /// and misses a record. Anything that matches Arabic the user typed calls this.
    ///
    /// It is deliberately narrow: tashkeel and tatweel carry no lexical weight in a lookup, the alef
    /// forms collapse, final yaa and taa marbouta collapse. It does NOT stem, and it does not touch
    /// anything but the characters named — a folding that guesses is a matcher that lies.
    /// </remarks>
    public static class ArabicText
    {
        public static string Fold(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(s.Length);
            bool lastWasSpace = true;   // leading run is dropped, so the result never starts with a space
            foreach (var ch in s)
            {
                if (ch >= 'ً' && ch <= 'ْ') continue;   // tashkeel
                if (ch == 'ـ') continue;                     // tatweel

                // INVISIBLE CHARACTERS ARE NOT TEXT, AND THEY ARRIVE CONSTANTLY.
                // A right-to-left mark pasted in from a message, a zero-width joiner, a BOM on the
                // front of a copied line: none of them are anything a person typed on purpose, and
                // every one of them used to break an exact comparison for a reason nobody could see.
                if (ch is '​' or '‌' or '‍' or '‎' or '‏'
                    or '‪' or '‫' or '‬' or '‭' or '‮'
                    or '⁦' or '⁧' or '⁨' or '⁩' or '﻿') continue;

                // ONE SPACE BETWEEN WORDS, WHATEVER WAS TYPED. A double space, a tab, or the
                // NO-BREAK space that a phone keyboard inserts are all the same gap to a reader,
                // and a matcher that disagrees refuses a sentence that looks correct on screen.
                //
                // PUNCTUATION IS A GAP, NOT A LETTER — and leaving it attached was a real defect:
                // «مين التالي؟» did not match the phrasing «التالي», because the folded word was
                // «التالي؟» with the question mark welded on. Almost every question a person types
                // ends in one, so this quietly refused the natural form of its own vocabulary.
                // Treated as a separator rather than deleted, so "walk-in" becomes the two words
                // "walk in" and matches the phrase spelled either way.
                if (char.IsWhiteSpace(ch) || ch == ' ' || char.IsPunctuation(ch) || char.IsSymbol(ch))
                {
                    if (!lastWasSpace) { sb.Append(' '); lastWasSpace = true; }
                    continue;
                }
                lastWasSpace = false;

                sb.Append(ch switch
                {
                    'أ' or 'إ' or 'آ' => 'ا',   // أ إ آ -> ا
                    'ى' => 'ي',                           // ى -> ي
                    'ة' => 'ه',                           // ة -> ه
                    _ => char.ToLowerInvariant(ch),
                });
            }
            // A trailing run left one space behind; a comparison must not turn on it.
            if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
            return sb.ToString();
        }

        /// <summary>The folded WORDS of a phrase — what a matcher should compare, not the string.</summary>
        /// <remarks>
        /// Comparing folded STRINGS still fails on word order and on any gap the folding did not
        /// anticipate. Comparing word SETS does not: «سجل وصول سالم» and «سالم سجل وصول» name the
        /// same act, and so does the one a phone keyboard put a no-break space inside.
        /// </remarks>
        public static string[] Words(string? s) =>
            Fold(s).Split(' ', System.StringSplitOptions.RemoveEmptyEntries);

        /// <summary>A printed code with everything that is not a letter or a digit taken out.</summary>
        /// <remarks>
        /// WHY FOLDING IS NOT ENOUGH FOR A CODE. Fold() treats punctuation as a GAP, which is right
        /// for prose and wrong for a barcode: «RX-000001» becomes «rx 000001», two words, and a
        /// comparison against any single typed word then fails for ever. The pharmacy's acts were
        /// offering a prescription to press and answering the press with "no prescription matches
        /// «rx 000001»" — the code it had just printed itself.
        ///
        /// A person writes the same code as «RX-000001», «rx 000001» or «RX000001» and means one
        /// thing, so the comparison drops the separators from BOTH sides. Used only for codes that
        /// are printed and unique — an accession number, a prescription number, a file number —
        /// and never for a name, where removing the gaps would merge two words into one.
        /// </remarks>
        public static string Code(string? s)
        {
            var folded = Fold(s);
            var sb = new System.Text.StringBuilder(folded.Length);
            foreach (var ch in folded)
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            return sb.ToString();
        }

        /// <summary>Is <paramref name="code"/> written somewhere in <paramref name="typed"/>?</summary>
        /// <remarks>
        /// Both sides reduced to their code form, so the separators and the gap the folder inserted
        /// stop mattering. Short codes are refused rather than matched loosely: three characters
        /// appear inside half the sentences anybody types.
        /// </remarks>
        public static bool SaysCode(string? typed, string? code)
        {
            var want = Code(code);
            return want.Length >= 4 && Code(typed).Contains(want, System.StringComparison.Ordinal);
        }

        /// <summary>A Latin code wrapped so an Arabic sentence cannot reorder it.</summary>
        /// <remarks>
        /// A batch number, an accession or a document number dropped into Arabic prose is a run of
        /// left-to-right characters inside right-to-left text, and the bidi algorithm reorders its
        /// edges: «تشغيلة B-2024-001 تنتهي» renders the dash and the digits in an order nobody
        /// typed, and a storekeeper then cannot find the batch they were just shown.
        ///
        /// U+2066 FIRST STRONG ISOLATE ... U+2069 POP DIRECTIONAL ISOLATE fences it off. Written
        /// here once because the two code points are invisible in a source file and a literal pair
        /// of them inline is unreadable and easy to half-copy. Used ONLY on a code — an Arabic
        /// phrase isolated this way would be fenced away from the sentence it belongs to.
        /// </remarks>
        public static string Isolate(string? code) =>
            string.IsNullOrEmpty(code) ? "" : "⁦" + code + "⁩";
    }
}
