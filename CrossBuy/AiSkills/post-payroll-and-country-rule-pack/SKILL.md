---
name: post-payroll-and-country-rule-pack
description: Why the payroll run refuses to post and how to fix it (مسير الرواتب، قيد الرواتب، حزمة قواعد الدولة). Payroll is computed only under the labour-law rule pack of the company's own country; with no pack for that country both payroll screens show a red refusal and no post button. Use when someone asks why payroll cannot be posted or computed, what the red message on the payroll run means, how to choose the company's country rules, or why the Country rule pack screen shows "No rule pack yet" with no Save button, or why a joiner or leaver is paid part of the month (the «23/31» badge, «Not started yet», the part-month basis), or how monthly income tax is withheld (each month on its own, or cumulative year to date; «Over-withheld»).
license: Proprietary
allowed-tools:
metadata:
  module: Hr
  action: payroll-view
  title-ar: ترحيل الرواتب وحزمة قواعد الدولة
  title-en: Post payroll and the country rule pack
  keywords: ترحيل الرواتب, مسير الرواتب, قيد الرواتب, لا أستطيع ترحيل الرواتب, حزمة قواعد الدولة, قواعد العمل, قالب الدولة, لا توجد حزمة قواعد, payroll run, post payroll, cannot post payroll, payroll refused, country rule pack, rule pack, country template, no rule pack yet, جزء من الشهر, الشهر الجزئي, لم يبدأ بعد, أساس احتساب الشهر الجزئي, راتب الشهر الأخير, part month, part-month basis, not started yet, joiner, leaver, prorated salary, ضريبة الدخل, استقطاع الضريبة, طريقة استقطاع ضريبة الدخل الشهرية, تراكميًا منذ بداية السنة, محتجز زيادة, أشهر سابقة بلا مسير مرحل, income tax, tax withholding, cumulative tax, year to date, over-withheld
  screen: Admin/PayrollRun
---

# Posting payroll, and the country rule pack it needs

## العربية

1. إن ظهر في «مسير الرواتب» أو «قيد الرواتب» سبب بالأحمر يقول إنه لا توجد حزمة قواعد تغطي دولة الشركة، فالرواتب مرفوضة ولا يظهر زر الترحيل: لا يُحسب راتب على قانون دولة أخرى.
2. اضغط زر «حزمة قواعد الدولة» بجانب السبب، أو افتح الموارد البشرية ثم «الإجازات والحضور» ثم «حزمة قواعد الدولة».
3. تعرض الشاشة «لا توجد حزمة قواعد بعد»، والقيم المعروضة مرجع من قالب فقط، ولا يظهر زر «حفظ» حتى يُطبَّق قالب.
4. اختر من قائمة الدولة الدولة التي تتبع الشركة قانون عملها (الإمارات أو مصر أو الكويت أو السعودية)، ثم اضغط «تطبيق القالب» وأكِّد.
5. راجِع القيم مع المستشار القانوني: العلامة الحمراء قيمة يؤكدها قبل التشغيل. كل حفظ بعد ذلك إصدار جديد لنسخة شركتك.
6. ارجع إلى «مسير الرواتب»: يختفي السبب الأحمر، ويظهر زر «ترحيل المسير» لمن يملك صلاحية «إدارة الرواتب».
7. الموظف الذي بدأ عمله أو انتهت خدمته داخل الشهر يُصرف له جزء الشهر فقط، وتظهر بجانب اسمه شارة مثل «23/31»: أيام مدفوعة من أيام الشهر. ويُختار أساس الحساب في «حزمة قواعد الدولة» من «أساس احتساب الشهر الجزئي»: «الأيام التقويمية» (الافتراضي) أو «أيام العمل ÷ أيام الأجر في الشهر».
8. إن ظهر في المسير تنبيه «لم يبدأ بعد» فهؤلاء موظفون نشطون يبدأ عملهم بعد نهاية الشهر، فلا يدخلون مسيره ولا يُصرف لهم شيء. وراتب الشهر الأخير لمن انتهت خدمته يُصرف في مسير ذلك الشهر، فلا يُدخَل في «التسوية النهائية» ضمن المستحقات الأخرى.
9. تُختار طريقة الضريبة في «حزمة قواعد الدولة» من «طريقة استقطاع ضريبة الدخل الشهرية»: «كل شهر مستقلًا (دخل الشهر × 12)» وهي الافتراضية، أو «تراكميًا منذ بداية السنة» فيساوي ما استُقطع حتى ديسمبر الضريبةَ الدقيقة على دخل السنة الفعلي.
10. في الطريقة التراكمية يظهر تحت ضريبة كل موظف في المسير سطر «منذ بداية السنة … · سابقًا …». وإن ظهرت شارة «محتجز زيادة» فقد استُقطع في الأشهر السابقة أكثر مما يستحق الآن، فضريبة هذا الشهر صفر، والاسترداد قرار منفصل. وإن ظهر تنبيه «أشهر سابقة بلا مسير مُرحَّل» فدخل تلك الأشهر غير محسوب، فرحِّل مسيراتها أولًا.
11. لعكس شهر مرحَّل افتح المحاسبة ثم «الرواتب» ثم «قيد الرواتب»، واختر الشهر، ثم اكتب «سبب العكس» في بطاقة «عكس مسير رواتب هذا الشهر» واضغط «عكس الرواتب» وأكِّد. يُعكس القيد بقيد مقابل، وتبقى القسائم محفوظة مع وسمها بأنها معكوسة. ويُرفض العكس إذا صُرفت رواتب الشهر أو سُدِّدت ضريبته أو تأميناته، فاعكس تلك القيود أولًا.
12. في بطاقة «سياسات الرواتب» أسفل الشاشة نفسها خياران للشركة: «تفصيل قيد الرواتب» (مجمَّع حسب مركز التكلفة والفرع، وهو الافتراضي، أو سطر لكل موظف)، و«الشهر المعكوس» (يمكن تشغيله مرة أخرى، وهو الافتراضي، أو يبقى مغلقًا). يُطبَّق الاختيار على الرواتب التي تُرحَّل بعده فقط.

## English

1. If «Payroll run» or the accounting «Payroll run» shows a red reason saying no HR rule pack covers the company's country, payroll is refused and there is no post button: no salary is computed under another country's law.
2. Press the «Country rule pack» button beside the reason, or open Human Resources, then «Leave & attendance», then «Country rule pack».
3. The screen shows «No rule pack yet»; the values on it are a template's, for reference only, and there is no «Save» button until a template is applied.
4. In the country list choose the country whose labour law the company follows (AE, EG, KW or SA), then press «Apply template» and confirm.
5. Review the values with legal counsel: a red mark is a value they confirm before go-live. Every save after that is a new version of your company's copy.
6. Go back to «Payroll run»: the red reason is gone, and «Post the run» appears for whoever holds the payroll-manage right.
7. An employee who joined or left inside the month is paid only that part of it, and a badge such as «23/31» beside the name shows the days paid of the month's days. The basis is chosen on «Country rule pack» under «Part-month basis (joiners and leavers)»: «Calendar days» (the default) or «Working days ÷ wage days per month».
8. A «Not started yet» notice on the run lists active employees whose employment starts after the month ends: they are not in its payroll and are paid nothing. A leaver's final-month salary is paid by that month's payroll, so it is not entered on «Final settlement» as an other entitlement.
9. The tax method is chosen on «Country rule pack» under «Monthly income-tax withholding method»: «Each month on its own (month × 12)», the default, or «Cumulative, year to date», under which the total withheld by December equals the exact tax on the year's actual income.
10. Under the cumulative method each employee's tax on the run shows a line «YTD … · before …». An «Over-withheld» badge means earlier months withheld more than is now due: this month's tax is zero, and a refund is a separate decision. An «Earlier months with no posted payroll» notice means those months' income is not counted, so post their payrolls first.
11. To reverse a posted month, open Accounting, then «Payroll», then «Payroll run», choose the month, write the «Reason for the reversal» on the «Reverse this payroll month» card and press «Reverse payroll», then confirm. The entry is reversed by a mirror entry and the payslips are kept, marked reversed. It is refused once the month's salaries were paid or its tax or insurance remitted: reverse those entries first.
12. The «Payroll policies» card at the bottom of the same screen holds two company choices: «Payroll entry detail» (grouped by cost center and branch, the default, or one line per employee) and «A reversed month» (can be run again, the default, or stays closed). A choice applies to payroll posted after it only.

**Where:** Human Resources › Leave & attendance › Payroll run, and › Country rule pack
(Arabic: الموارد البشرية › الإجازات والحضور › مسير الرواتب، و › حزمة قواعد الدولة).
The same figures are posted from Accounting › Payroll › Payroll run (المحاسبة › الرواتب › قيد الرواتب).

## Rules

- The pack is chosen by the company's country, read from the company's own record. With no pack for that country,
  both payroll screens refuse; nothing is computed on a default country's law.
- A template is shipped data for one country. Applying it replaces every rule of the company's current copy.
  The first save creates the company's own copy; every later save is a new version.
- Applying a template or saving the rules needs the HR right to manage the organization (organization-manage).
  Seeing the payroll run needs payroll-view; posting it needs payroll-manage.
- Every amount on both payroll screens uses the decimals of the company's currency (three for KWD), never a fixed two.
- A month that is already posted shows «Posted» with its entry number and cannot be posted twice. It changes only by a
  reversal (Accounting › Payroll › Payroll run, payroll-manage), never by an edit or a delete; its payslips stay, marked reversed.
- A part month is paid on the pack's part-month basis; a leaver is included up to the termination date of a final
  settlement that ends inside the month. Overtime is still priced on the full monthly wage.
- Under both tax methods overtime is taxable income, and late/absence penalties and the unpaid sick-leave cut reduce
  taxable income.
