---
name: pay-suppliers-in-a-run
description: How the company pays many supplier invoices together (دفعة موردين مجمّعة) — choosing what falls due by a date, making the run, a second person approving it, downloading the bank transfer file for the bank's portal, recording the payment (one payment voucher per supplier), cancelling a run, the suppliers' bank accounts (IBAN) and the transfer file's format. Use when someone asks which supplier invoices fall due this week, how to pay suppliers by bank transfer in one go, why a run cannot be approved, or where a supplier's IBAN is entered.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: pay
  title-ar: دفع الموردين في دفعة مجمعة
  title-en: Pay suppliers in a payment run
  keywords: دفعة موردين مجمعة, سداد الموردين, ملف البنك, تحويل بنكي للموردين, payment run, pay suppliers, bank file, supplier payments
  screen: Accounting/PaymentRuns
---

# Supplier payment runs

**Where:**
- Accounting › Payables › Supplier payment runs
  (Arabic: المحاسبة › الموردون › دفعات الموردين المجمّعة).
- Accounting › Payables › Suppliers' bank accounts
  (Arabic: المحاسبة › الموردون › حسابات بنوك الموردين).
- **Bank file format** is a button on the payment runs page.

## What a run pays
- Posted supplier invoices in the **company currency** that are not fully paid and fall due by the chosen date.
- An invoice's due date is its date plus the supplier's payment terms (days).
- **Each supplier's oldest invoices first.** A supplier's list stops at the first invoice that is not due yet, or that another open run already holds. The payment voucher settles the oldest open invoices first, so a run that skipped an older invoice would pay a different invoice than it shows.
- An invoice can be in only one open run at a time.
- For now, only a bank account in the company currency can pay a run.

## The steps
1. **New payment run** (needs *pay*): pick the bank account, the payment date and the date invoices must fall due by, then **Show what is due**. Nothing is saved yet.
2. Tick the suppliers and press **Make the run**. It is saved as a **draft** and its invoices are held for it. Nothing is posted.
3. **Approve the run**: by someone **other than the person who made it**. At or above the approval threshold, only a chief accountant can approve. A run cannot be approved while any supplier in it has no valid IBAN.
4. **Download the bank file** (approved or paid runs): one line per supplier, in the company's file format, for the bank's portal.
5. **Record the payment**: after the bank has made the transfers. One payment voucher per supplier is posted on the run's payment date: Dr the supplier / Cr the bank account. Each voucher's number shows on the run's lines.
   - Before each voucher the supplier's open invoices are read again. If someone paid or changed one of them since the run was made, **nothing is paid** and the run says which supplier changed: cancel it and make a new one.
   - All the vouchers are posted together or not at all.

## Cancelling
- A draft or approved run can be cancelled, with a reason. Its invoices are released for another run.
- A paid run is not cancelled: reverse its payment vouchers like any other payment. Nothing is ever deleted.

## Suppliers' bank accounts
- One per supplier: the beneficiary name as the bank holds it, the IBAN (its check digits are verified), the bank and an optional SWIFT code.
- "Only suppliers without a bank account" shows who is still missing.

## The bank file's format
- Every bank's template differs, so the format is a setting (needs *manage*): the columns and their order, the headers, the delimiter, the date format, the decimals, a count-and-total row, the BOM, and the file name (`{run}` is the run number).
- The value date in the file is the run's payment date.
- It must have the amount and IBAN columns.
- It is the same engine as the salary transfer file, as its own kind.

## Printing
- A run prints through Report Studio: **Print the run** on the run's page (dataset "Supplier payment runs", with the run id). **Print the runs** prints every run.
- The bank file is a data file for the bank, not a print.

## Answering questions
- "Which supplier invoices fall due this week?" → New payment run, invoices due by the end of the week: it lists them per supplier with totals. Nothing is saved until the run is made.
- "Why can't I approve this run?" → the person who made it cannot approve it; a chief accountant is needed at the threshold; or a supplier has no valid IBAN (the run's page names them).
- "The payment was refused: invoices changed" → someone paid or changed one of that supplier's invoices after the run was made. Cancel the run and make a new one.
- The assistant explains and points to the screen. It never makes, approves, pays or cancels a run itself.


## العربية

1. افتح المحاسبة ثم «الموردون» ثم «دفعات الموردين المجمّعة» واضغط «دفعة موردين جديدة».
2. اختر الحساب البنكي وتاريخ الدفع والتاريخ الذي يجب أن تستحق الفواتير قبله، ثم اضغط «اعرض المستحق».
3. حدّد الموردين واضغط «إعداد الدفعة»، ثم يضغط «اعتماد الدفعة» شخص غير الذي أعدّها.
4. اضغط «تنزيل ملف البنك»، وبعد أن ينفذ البنك التحويلات اضغط «تسجيل الدفع».

## English

1. Open Accounting, then «Payables», then «Supplier payment runs», and press «New payment run».
2. Pick the bank account, the payment date and the date invoices must fall due by, then press «Show what is due».
3. Tick the suppliers and press «Make the run»; then someone other than its maker presses «Approve the run».
4. Press «Download the bank file», and once the bank has made the transfers press «Record the payment».
