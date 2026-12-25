// sg81: small helpers the hospital page scripts share, so a count or a digit reads the same in a script as on the page.
// Loaded by each page that needs it; loading it twice is harmless.
(function (w) {
	if (w.cbCountForm) return;
	// The form of a counted noun, the rule of HospitalUi.CountForm: 1 one, 2 two, 3-10 (and 103-110...) few, 0 few, else many.
	// `forms` holds the words: {one, two, few, many} and, for minutes, zero (HospitalUi.MinuteForms). «{0}» takes the number.
	// sg86: forms with a «hundred» entry (HospitalUi.CountForms) send 100, 101, 102, 200... to it, as HospitalUi.CountFormFull
	// does; forms without one (the minutes) read as before. `at` names the placeholder that holds the number when it is not {0}.
	w.cbCountForm = function (n, forms, at) {
		n = Math.round(+n || 0);
		var m = n % 100;
		var k = n === 0 && forms.zero ? 'zero' : n === 1 ? 'one' : n === 2 ? 'two' : m >= 3 && m <= 10 ? 'few' : n === 0 ? 'few' : 'many';
		if (n >= 100 && m <= 2 && forms.hundred != null) k = 'hundred';
		return String(forms[k] == null ? forms.many : forms[k]).split('{' + (at || 0) + '}').join(String(n));
	};
	// A name typed with Arabic-Indic or Persian digits is shown with Latin ones, as HospitalUi.LatinDigits does.
	w.cbLatinDigits = function (s) {
		return s == null ? '' : String(s).replace(/[\u0660-\u0669]/g, function (d) { return String(d.charCodeAt(0) - 0x660); })
			.replace(/[\u06F0-\u06F9]/g, function (d) { return String(d.charCodeAt(0) - 0x6F0); });
	};
})(window);
