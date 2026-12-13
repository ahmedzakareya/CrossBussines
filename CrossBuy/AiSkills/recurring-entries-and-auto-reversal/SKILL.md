---
name: recurring-entries-and-auto-reversal
description: Make a journal entry recurring (monthly, quarterly or yearly), schedule an accrual to reverse automatically, and run the entries that are due. Use when somebody asks how to post rent or another fixed entry every month, how to make an accrual reverse next month, why a recurring entry did not post, or what «Run due now» does.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: القيود المتكررة والعكس التلقائي
  title-en: Recurring entries and automatic reversal
  keywords: قيد متكرر, القيود المتكررة, قيد شهري, ترحيل كل شهر, إيجار شهري, قيد استحقاق, مصروف مستحق, عكس تلقائي, عكس القيد الشهر القادم, تشغيل المستحق, recurring entry, recurring journal, monthly entry, post every month, accrual, auto reverse, automatic reversal, reverse next month, run due
  screen: Accounting/RecurringJournals
---

# Recurring entries and automatic reversal

A recurring entry is made from an entry that was already posted by hand: its lines are copied and a
schedule says how often the same entry is posted again (monthly, quarterly or yearly, on a day of the
month or on the month's last day). An accrual can also be reversed automatically on the first day of the
next month. Nothing posts by itself: pressing «Run due now» posts every entry that is due up to today
and runs every reversal that is due, under the name of the person who pressed it. The same posting
rules apply as for an entry typed by hand (open period, approval limit, segregation of duties); an
entry above the approval limit is saved as a draft for the chief accountant. Each date is posted once
only, even if the button is pressed twice.

## العربية

1. رحِّل القيد مرة واحدة يدويًا من «القيود اليومية» ← «قيد جديد».
2. افتح القيد المرحَّل واضغط «جعله متكررًا»: اكتب الاسم، واختر التكرار (شهري أو ربع سنوي أو سنوي)، واليوم من الشهر أو «آخر يوم في الشهر»، وتاريخ البداية، وآخر تاريخ إن وُجد.
3. لقيد الاستحقاق فعِّل «يُعكس كل قيد في أول يوم من الشهر التالي». ولقيد واحد مرحَّل اضغط «عكس تلقائي» واختر تاريخ العكس.
4. افتح «القيود المتكررة» من قائمة المحاسبة واضغط «تشغيل المستحق الآن» ثم أكّد. تظهر بطاقة بعدد القيود المرحَّلة والمسودات والقيود المعكوسة، وما لم يُنفَّذ وسببه.
5. ما لم يُنفَّذ (فترة مقفلة مثلًا) يبقى مستحقًا، ويُعاد في التشغيل التالي بعد حل السبب.

## English

1. Post the entry once by hand from «Journals» → «New Entry».
2. Open the posted entry and press «Make recurring»: type a name, choose how often it repeats (monthly, quarterly or yearly), the day of the month or «Last day of the month», the start date and an optional last date.
3. For an accrual, turn on «reverse each entry on the first day of the next month». For a single posted entry, press «Automatic reversal» and choose the date.
4. Open «Recurring entries» in the Accounting menu, press «Run due now» and confirm. A card shows how many entries were posted, saved as drafts and reversed, and what was not done and why.
5. Anything not done (a closed period, for example) stays due and is retried on the next run once the cause is fixed.
