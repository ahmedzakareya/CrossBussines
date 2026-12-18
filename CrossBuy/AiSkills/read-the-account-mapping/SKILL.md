---
name: read-the-account-mapping
description: How to see and change which ledger account each accounting role uses (ربط الحسابات): the receivables and payables control accounts, the VAT payable to the authority, the VAT credit carried forward and retained earnings. Use when someone asks which account new customers or suppliers are opened on, where a VAT return's payable or credit goes, where year-end closing puts the profit, or why a control account cannot be changed.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: read
  title-ar: قراءة ربط الحسابات
  title-en: Read the account mapping
  keywords: ربط الحسابات, حساب المراقبة, حساب العملاء, حساب الموردين, ضريبة مستحقة, رصيد ضريبة مرحل, أرباح محتجزة, account mapping, control account, receivables account, payables account, VAT payable, VAT carry forward, retained earnings
  screen: Accounting/AccountMap
---

# The account mapping

## العربية

1. افتح المحاسبة ثم «الإعدادات والصلاحيات» ثم «ربط الحسابات».
2. يعرض كل سطر دورًا محاسبيًا، والحساب الذي يستخدمه الآن، ورصيده، وهل هو «مربوط» أو «افتراضي» برمزه.
3. لتغيير الحساب اختر حسابًا من القائمة (لا تظهر إلا حسابات الفئة الصحيحة)، ثم اضغط «حفظ» وأكِّد.
4. لإرجاع الدور إلى حسابه الافتراضي امسح الاختيار ثم اضغط «حفظ».
5. إن ظهر سبب بالأحمر تحت القائمة فاقرأه: دور المراقبة لا يُنقل ما دام حسابه يحمل رصيدًا.

## English

1. Open Accounting, then «Setup & roles», then «Account mapping».
2. Each row shows an accounting role, the account it uses now, that account's balance, and whether it is «Mapped» or the «Default» with its code.
3. To change the account, choose one from the list (only accounts of the right class appear), then press «Save» and confirm.
4. To return a role to its default account, clear the choice and press «Save».
5. If a reason appears in red under the list, read it: a control role cannot move while its account carries a balance.


**Where:** Accounting › Setup & roles › Account mapping
(Arabic: المحاسبة › الإعدادات والصلاحيات › ربط الحسابات).

## The roles

- Receivables control account (default 1102): new customers are opened on it.
- Payables control account (default 2101): new suppliers are opened on it.
- VAT payable to the authority (default 210205): a VAT return that ends with tax to pay credits it.
- VAT credit carried forward (default 110402): a VAT return that ends in credit debits it; the next return uses it.
- Retained earnings (default 3201): year-end closing moves the year's profit or loss here.

Projects (construction):

- Construction contract revenue (default 4102): a posted progress certificate credits its work here.
- Customer retention receivable (default 1104): a progress certificate holds the customer's retention here until it is released.
- Customer advances on projects (default 2104): an advance received on a project is credited here; certificates recover it.
- Subcontractor retention payable (default 2105): a subcontractor certificate holds retention here until it is paid out.
- Project execution cost (default 510104): materials, labour, equipment and subcontract work charged to a project.
- Salaries moved to projects (default 520101): labour posted to a project is credited from this salaries account.

## Rules

- A role with no mapping uses its default code, exactly as before.
- A mapped account must belong to the company, be active and be of the role's class (asset, liability, equity, revenue or expense).
  If a mapped account is later deactivated, the role refuses and names itself; it never falls back to the default.
- The four control roles cannot move while the account they use carries a balance, because the subledger would stop
  matching the ledger. Retained earnings can move freely.
- Customer retention, customer advances, subcontractor retention and project execution cost also cannot move while
  their account carries a balance: each project's screen reads its retention, advances or actual cost from that account,
  so a move would hide what was already booked. Project revenue and the salaries credit can move freely.
- Changing the control account affects NEW customers and suppliers; existing ones keep the account they were opened on.
- Every change is recorded in the change log (Setup & roles › Change log, record type «Posting rule»).

## Not mapped here yet

VAT output and input, foreign-exchange gain and loss, opening-balance equity and the stock accounts still use their
fixed codes: the posting engine itself checks those codes, so they move only with a change to it.
