---
name: post-payroll-and-country-rule-pack
description: Why the payroll run refuses to post and how to fix it (مسير الرواتب، قيد الرواتب، حزمة قواعد الدولة). Payroll is computed only under the labour-law rule pack of the company's own country; with no pack for that country both payroll screens show a red refusal and no post button. Use when someone asks why payroll cannot be posted or computed, what the red message on the payroll run means, how to choose the company's country rules, or why the Country rule pack screen shows "No rule pack yet" with no Save button.
license: Proprietary
allowed-tools:
metadata:
  module: Hr
  action: payroll-view
  title-ar: ترحيل الرواتب وحزمة قواعد الدولة
  title-en: Post payroll and the country rule pack
  keywords: ترحيل الرواتب, مسير الرواتب, قيد الرواتب, لا أستطيع ترحيل الرواتب, حزمة قواعد الدولة, قواعد العمل, قالب الدولة, لا توجد حزمة قواعد, payroll run, post payroll, cannot post payroll, payroll refused, country rule pack, rule pack, country template, no rule pack yet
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

## English

1. If «Payroll run» or the accounting «Payroll run» shows a red reason saying no HR rule pack covers the company's country, payroll is refused and there is no post button: no salary is computed under another country's law.
2. Press the «Country rule pack» button beside the reason, or open Human Resources, then «Leave & attendance», then «Country rule pack».
3. The screen shows «No rule pack yet»; the values on it are a template's, for reference only, and there is no «Save» button until a template is applied.
4. In the country list choose the country whose labour law the company follows (AE, EG, KW or SA), then press «Apply template» and confirm.
5. Review the values with legal counsel: a red mark is a value they confirm before go-live. Every save after that is a new version of your company's copy.
6. Go back to «Payroll run»: the red reason is gone, and «Post the run» appears for whoever holds the payroll-manage right.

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
- A month that is already posted shows «Posted» with its entry number and cannot change afterwards.
