---
name: reverse-a-journal-entry
description: Cancel a posted journal entry with a mirror (reversing) entry on a date you choose, instead of editing or deleting it. Use when somebody asks how to cancel, undo, correct, delete or reverse a posted journal entry.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: عكس قيد يومية مرحَّل
  title-en: Reverse a posted journal entry
  keywords: عكس قيد, إلغاء قيد, حذف قيد, تصحيح قيد مرحل, قيد عكسي, تعديل قيد مرحل, reverse a journal entry, cancel a journal entry, undo an entry, delete a posted entry, correct a posted entry, reversing entry
  screen: Accounting/Journals
---

# Reverse a posted journal entry

A posted entry is never edited or deleted: the database refuses it. It is cancelled by a mirror
entry, and both stay in the books. An entry above the approval threshold can be reversed only by a
chief accountant who is not the person who created it.

## العربية

1. افتح المحاسبة ثم «القيود»، وافتح القيد المرحَّل المطلوب.
2. اضغط «عكس القيد». تظهر نافذة فيها تاريخ القيد العكسي (اليوم افتراضيًا) وسبب اختياري.
3. اختر التاريخ: يجب أن يقع في فترة مفتوحة، ولا يجوز أن يسبق تاريخ القيد الأصلي. وإذا كان القيد يمسّ ضريبة القيمة المضافة فلا يُقبل تاريخ داخل فترة قُدِّم إقرارها.
4. اضغط «عكس القيد» ثم أكّد. يُنشأ قيد معاكس ويظهر القيد الأصلي بحالة «معكوس».

## English

1. Open Accounting, then «Journals», and open the posted entry.
2. Press «Reverse». A window asks for the reversal date (today by default) and an optional reason.
3. Choose the date: it must be in an open period and not before the original entry's date. If the entry touches VAT, a date inside a period whose VAT return was filed is refused.
4. Press «Reverse» and confirm. A mirror entry is created and the original shows as «Reversed».
