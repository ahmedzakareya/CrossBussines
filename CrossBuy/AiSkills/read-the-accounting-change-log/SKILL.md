---
name: read-the-accounting-change-log
description: How to find out who changed an accounting setting or a journal entry (سجل التغييرات) — which field, from what value, to what value, when, and whether a person, the system or the depreciation run made the change. Use when someone asks who changed an account, a tax code, an exchange rate, an asset or a journal line, when it changed, what it was before, or why a figure moved.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: read
  title-ar: قراءة سجل التغييرات المحاسبي
  title-en: Read the accounting change log
  keywords: سجل التغييرات, من غير, من عدل, قيمة سابقة, تعديل حساب, تعديل قيد, سجل التدقيق, change log, audit trail, who changed, who edited, previous value, field history
  screen: Accounting/ChangeLog
---

# The accounting change log

## العربية

1. افتح المحاسبة ثم «الإعدادات والصلاحيات» ثم «سجل التغييرات».
2. ابحث برقم السجل أو بقيمة قديمة أو جديدة، أو اختر نوع السجل أو الشخص أو المصدر أو فترة التاريخ، ثم اضغط «بحث».
3. يعرض كل سطر الوقت والشخص (بصورته واسمه، أو «النظام» إن لم يكن التغيير من شخص) والسجل والحقل والقيمة قبل التغيير وبعده والمصدر.
4. لرؤية تاريخ أصل ثابت أو قيد بعينه افتح بطاقته وانزل إلى «سجل التغييرات»، أو اضغط «فتح سجل التغييرات كاملا».

## English

1. Open Accounting, then «Setup & roles», then «Change log».
2. Search by the record's number or by an old or new value, or choose the kind of record, the person, the source or a date range, then press «Search».
3. Each row shows the time, the person (with their photo and name, or «System» when no person made the change), the record, the field, the value before and after, and the source.
4. To see one fixed asset's or one journal entry's history, open its card and scroll to «Change log», or press «Open the full change log».


**Where:**
- Accounting › Setup & roles › Change log
  (Arabic: المحاسبة › الإعدادات والصلاحيات › سجل التغييرات).
- The «Change log» card on a fixed asset's page and on a journal entry's page.

## What is recorded

Every change to an existing record of: accounts, account types, cost centres, tax codes, currencies, exchange rates,
fiscal years and periods, bank accounts, cash boxes, asset categories, fixed assets, posting rules, accounting
settings, number sequences (not the running counter), dunning levels, levy rules, cheque settings, journal entries
and journal lines. One row per changed field. Deleting a record keeps one row per value it held.

A new record is not listed here: its own «created by» and «created at» say who made it.

## Sources

- «Screen»: a signed-in person saved it.
- «System»: a background job or an import with nobody signed in.
- «Depreciation run»: the monthly depreciation, tagged so it can be filtered out.

## What it cannot do

- Nobody can edit or delete a row of the log. The database refuses it. The only exception is a retention job, which
  may remove rows recorded more than ten years ago.
- Bulk changes made directly in the database, outside the application, are not seen.
- Accounts, branches, currencies, cost centres, projects and employees are shown by name, with the stored number
  (ID) beside them; any other number is shown as stored. A deleted record is one row that opens to show its fields.
