---
name: collect-and-close-visit-bill
description: Settle a patient's visit bill at the cashier - take the payment, then close the bill so it can no longer change. Use when somebody asks how to finish a patient's account at the end of a visit.
license: Proprietary
allowed-tools: billing.collect billing.close
metadata:
  module: Hospital
  action: bill
  title-ar: تحصيل فاتورة الزيارة ثم إقفالها
  title-en: Collect a visit bill, then close it
  keywords: تحصيل وإقفال فاتورة, حصل واقفل الفاتورة, إنهاء حساب المريض, تسوية فاتورة الزيارة, settle a visit bill, collect and close a bill
  screen: Hospital/Bills
---

# Collect and close a visit bill

The cashier's whole job for one visit, in the order it must happen: a bill is closed only
after what is due on it has been taken.

## العربية

1. افتح شاشة فواتير المرضى وابحث عن فاتورة المريض باسمه أو برقم ملفه.
2. راجع المستحق على الفاتورة وحصّل المبلغ بطريقة الدفع التي يختارها المريض. {act:billing.collect}
3. بعد أن يصبح المتبقي صفرًا أو يُعتمد الباقي على جهة التأمين، أقفل الفاتورة. {act:billing.close}
4. اطبع الإيصال من شاشة الفاتورة إذا طلبه المريض.

## English

1. Open the patient bills screen and find the patient's bill by name or file number.
2. Check what is due on the bill and take the payment in the way the patient chooses. {act:billing.collect}
3. Once nothing is left to pay, or the rest is on the insurer, close the bill. {act:billing.close}
4. Print the receipt from the bill screen if the patient asks for it.
