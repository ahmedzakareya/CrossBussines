---
name: amortize-prepaid-and-deferred
description: How to spread a prepaid expense (rent, insurance, a licence paid for a year) or a deferred revenue (a subscription or contract collected in advance) over the months it belongs to, with the Prepaid and deferred screen. Use when someone asks how to book rent paid in advance, how to recognise a subscription monthly, why an instalment did not post, or what is left to release.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: توزيع المصروفات المقدمة والإيرادات المؤجلة
  title-en: Spread prepaid expenses and deferred revenue
  keywords: مصروف مقدم, إيراد مؤجل, إيجار مقدم, تأمين مقدم, استهلاك المصروف المقدم, توزيع على الأشهر, prepaid expense, deferred revenue, prepaid rent, amortization schedule, spread over months
  screen: Accounting/Amortizations
---

# Prepaid expenses and deferred revenue

**Where:** Accounting › General › Prepaid and deferred (Arabic: المحاسبة › عام › المصروفات المقدمة والإيرادات المؤجلة).

## The idea
- A **prepaid expense** is money paid now for a service used over coming months (a year's rent). It is an
  asset until each month is used, then it becomes an expense.
- A **deferred revenue** is money collected now for a service delivered over coming months (an annual
  subscription). It is a liability (owed to the customer) until each month is delivered, then it becomes revenue.

## Steps
1. Record the payment (or the collection) as a normal journal entry onto the balance-sheet account:
   - prepaid: debit the prepaid-expense **asset** account, credit the bank;
   - deferred: debit the bank, credit the deferred-revenue **liability** account.
2. Open **Prepaid and deferred** › **New schedule**: choose the type, the name, the total amount, the number of
   months (1–120), the first month, the balance-sheet account and the expense (or revenue) account, and a cost
   centre if the account requires one. The dialog shows the monthly instalment before saving.
3. Press **Run due now** (or **Post due months** on one schedule). Every instalment whose date has come is posted.

## Rules the system applies
- Instalments are equal, cut to the currency's decimals (fils for KWD); the remainder goes to the last month,
  so they always add up to the total exactly. 1,000.000 over 12 months = 83.333 × 11 + 83.337.
- Each instalment is dated the **last day** of its month.
- Each month: prepaid → debit the expense / credit the prepaid asset; deferred → debit the deferred revenue /
  credit the revenue.
- A month is posted **at most once**, even if two people press Run at the same time.
- An instalment above the approval threshold is saved as a **draft entry** for the chief accountant to approve.
- A month whose period is closed, or that the ledger refuses, stays **Failed** with its reason; the next run tries
  again. A failure stops that schedule's later months in the same run, so months are never posted out of order.
- The asset account must be of type asset (liability for deferred), and the P&L account of type expense
  (revenue for deferred). An account that requires a project cannot be used (a schedule carries no project).
- **Stop schedule** keeps the months already posted; the rest are not posted and their amount stays on the
  balance-sheet account (the screen shows how much). To undo a posted month, reverse its journal entry.

## Answering questions
- "What is left to release?" → the schedule's **Remaining** (total − posted instalments).
- "Why did nothing post?" → no instalment is due yet (dates are month ends), the schedule is stopped or
  completed, or the month failed: open the schedule and read the red reason under that month.
- The assistant explains and points to the screen; it never posts an instalment itself.


## العربية

1. سجّل الدفعة أو التحصيل أولًا بقيد يومية عادي على حساب الميزانية (المصروف المقدم أو الإيراد المؤجل).
2. افتح المحاسبة ثم «عام» ثم «المصروفات المقدمة والإيرادات المؤجلة» واضغط «جدول جديد».
3. اختر النوع والاسم والمبلغ الكلي وعدد الأشهر وتاريخ البدء والحسابين، ثم احفظ وأكّد.
4. اضغط «تشغيل المستحق الآن» لترحيل كل قسط حلّ تاريخه.

## English

1. First record the payment or the collection as a normal journal entry onto the balance-sheet account (the prepaid expense or the deferred revenue).
2. Open Accounting, then «General», then «Prepaid and deferred», and press «New schedule».
3. Choose the type, the name, the total amount, the number of months, the start date and the two accounts, then save and confirm.
4. Press «Run due now» to post every instalment whose date has come.
