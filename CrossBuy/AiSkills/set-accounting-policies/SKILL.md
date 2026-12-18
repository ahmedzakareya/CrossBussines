---
name: set-accounting-policies
description: How to choose the company's accounting policies (السياسات المحاسبية): the cost a purchase return leaves stock at, and how a work order's partial receipts are costed. Use when someone asks why a debit note used the average cost and not the invoice price, how to make returns go back at the invoice cost, why each partial receipt of a production order came in at a different cost, or how to keep the first receipt's cost for the whole order.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: manage
  title-ar: ضبط السياسات المحاسبية
  title-en: Set the accounting policies
  keywords: السياسات المحاسبية, تكلفة مرتجع المشتريات, متوسط التكلفة, تكلفة الفاتورة الأصلية, إشعار مدين, استلام جزئي, أمر تشغيل, تكلفة الاستلام الأول, accounting policies, purchase return cost, moving average, invoice cost, debit note, partial receipt, work order, first receipt cost
  screen: Accounting/AccountingRoles
---

# The accounting policies

## العربية

1. افتح المحاسبة ثم «الإعدادات والصلاحيات» ثم «أدوار المحاسبة».
2. في بطاقة «السياسات المحاسبية» قائمتان:
   - «تكلفة مرتجع المشتريات»: «متوسط التكلفة المتحرك (الافتراضي)» أو «تكلفة الفاتورة الأصلية».
   - «الاستلام الجزئي لأوامر التشغيل»: «كل استلام بتقدير يومه (الافتراضي)» أو «كل استلام بتكلفة الاستلام الأول».
3. اختر ما يناسب الشركة ثم اضغط «حفظ السياسات» وأكِّد.
4. إن ظهر سبب بالأحمر تحت القائمة فاختر أحد الخيارات المعروضة ثم احفظ من جديد.

## English

1. Open Accounting, then «Setup & roles», then «Accounting roles».
2. The «Accounting policies» card holds two lists:
   - «Purchase return cost»: «Moving average cost (default)» or «The original invoice's cost».
   - «Work order partial receipts»: «Each receipt at that day's estimate (default)» or «Every receipt at the first receipt's cost».
3. Choose what suits the company, press «Save policies» and confirm.
4. If a reason appears in red under a list, pick one of the listed options and save again.


**Where:** Accounting › Setup & roles › Accounting roles › Accounting policies
(Arabic: المحاسبة › الإعدادات والصلاحيات › أدوار المحاسبة › السياسات المحاسبية).

## What each choice does

- Purchase return cost, «Moving average»: returned goods leave stock at today's moving average, and the supplier's
  debit note is that cost. «Original invoice's cost»: they leave at the cost the invoice they came on received them at.
  Example: 5 bought at 10, then 5 at 20 (average 15); returning 2 from the first invoice debits the supplier 30 under
  the average, 20 under the invoice cost.
- Whichever is chosen, a purchase return must name its original invoice, of the same supplier, posted; it may only
  return items that invoice had, and never more than is left of it after earlier returns.
- Work order partial receipts, «that day's estimate»: each receipt is booked at that day's estimated unit cost
  (average component cost plus routing). «First receipt's cost»: every later receipt of the order reuses the cost its
  first receipt was booked at. Either way the order's last receipt clears work in progress to zero; the choice moves
  value between finished stock and the variance line.

## Rules

- The defaults are the behaviour the product had before these settings existed.
- A change applies to documents made after the save. Nothing already posted is revalued or rewritten.
- Only someone with Accounting «manage» can save the policies; every save is recorded in the change log
  (Setup & roles › Change log, record type «Accounting settings»).
