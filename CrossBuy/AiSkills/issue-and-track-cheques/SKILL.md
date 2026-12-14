---
name: issue-and-track-cheques
description: How cheques the company writes are recorded (شيكات صادرة) — writing a cheque to a supplier or to anyone else, post-dated cheques (شيكات مؤجلة), the bank paying a cheque, voiding one, printing a cheque through Report Studio — and the due-date list and follow-up tasks that cover both the cheques we wrote and the customers' cheques we hold. Use when someone asks which cheques fall due this week, whether the bank balance covers them, why the bank balance has not dropped after a cheque was written, or how to cancel a cheque.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: pay
  title-ar: إصدار الشيكات ومتابعتها
  title-en: Issue and track cheques
  keywords: شيك صادر, دفتر شيكات, إصدار شيك, صرف شيك, إلغاء شيك, شيكات مستحقة, cheque, issue a cheque, cheque book, cleared cheque, void a cheque
  screen: Accounting/IssuedCheques
---

# Cheques issued, and cheques falling due

**Where:**
- Accounting › Banks & cash › Cheques issued
  (Arabic: المحاسبة › البنوك والنقدية › الشيكات الصادرة).
- **Cheques falling due** is a button on that page. It lists the cheques we wrote and the customers' cheques together.
- The customers' cheques themselves stay on Cheques under collection.

## Before the first cheque
- Open **Cheque settings** (needs the accounting *manage* permission).
- Pick the **cheques-payable account**: a liability, often called «cheques payable» or «post-dated cheques payable».
- Until it is chosen, the page says in red that cheques cannot be written. The program never guesses an account.
- The same settings say how many days before a cheque's date its follow-up task is raised (3 by default, 0 to 60).

## Writing a cheque (needs *pay*)
- Pick the bank account it is drawn on and type the cheque number. A number can be used only once per bank account, unless the earlier cheque was voided.
- **For a supplier:** a payment voucher is posted. It settles the supplier's oldest open invoices.
- **For anyone else** (rent, a deposit…): pick the account the cheque pays.
- Two dates are entered:
  - the **issue date**: the day the cheque is written;
  - the **date written on the cheque**: later than the issue date makes it **post-dated**.
- The entry is posted on the issue date: Dr the supplier (or the account) / Cr cheques payable.
- **The bank balance does not drop yet**: the bank has not paid.
- At or above the approval threshold, only a chief accountant can write the cheque.
- For now, only a bank account in the company currency can be used.

## When the bank pays it
- Press **Paid by the bank** on the row and give the date.
- A cheque is payable when it is presented, so the bank may pay it before the date written on it.
  If so, write why (for example: the payee presented it early); the reason goes into the entry's description.
- The entry posted is Dr cheques payable / Cr the bank account.

## Voiding a cheque
- Only a cheque the bank has **not** paid can be voided. A reason is required.
- The issue entry is reversed. A supplier's payment voucher is marked reversed and the invoices it settled are open again. Nothing is deleted.
- Reversing a material entry follows the journal rule: another chief accountant, never the person who wrote it.

## Due dates (both kinds of cheque)
- A cheque's stage follows the calendar: **not due yet** before its date, **due** from its date. It moves to the due list by itself; nobody presses anything.
- **Cheques falling due** lists every open cheque, ours and the customers', due within the period chosen (today, 7, 14, 30, 60 or 90 days).
  - "We pay" totals the cheques we wrote: the bank balance must cover them.
  - "We collect" totals the customers' cheques to deposit.
- Every day a follow-up task is raised for each open cheque due within the reminder days. Each cheque and date gets one task, due on the cheque's date.
- **Run the due-date follow-up now** does the same on the spot. A cheque already tracked is skipped.

## Printing
- A cheque prints through Report Studio: the printer button on its row.
  - The dataset is "Cheques issued", with the cheque id.
  - It gives the payee, the amount in figures and in words, and the date written on the cheque.
- **Print the register** prints the whole list.
- Nothing prints from the page itself.

## Answering questions
- "Which cheques fall due this week?" → Cheques falling due, within 7 days. Give both totals.
- "I wrote a cheque but the bank balance did not change" → correct: it changes when the bank pays the cheque. Until then the amount waits in cheques payable.
- "Cancel cheque 1234" → explain the Void button and that it needs a reason. If the bank already paid it, it cannot be voided.
- The assistant explains and points to the screen. It never writes, clears or voids a cheque itself.


## العربية

1. افتح المحاسبة ثم «البنوك والنقدية» ثم «الشيكات الصادرة».
2. اختر أولًا حساب الشيكات المستحقة الدفع في «إعدادات الشيكات».
3. اضغط «اكتب شيكًا» وأدخل المستفيد والمبلغ وتاريخ الشيك، ثم احفظ وأكّد.
4. عندما يصرف البنك الشيك اضغط «صرف البنك الشيك»، وإذا لم يُصرف اضغط «ألغِ الشيك».

## English

1. Open Accounting, then «Banks & cash», then «Cheques issued».
2. First choose the cheques-payable account in «Cheque settings».
3. Press «Write a cheque», enter the payee, the amount and the cheque date, then save and confirm.
4. When the bank pays it press «The bank paid the cheque»; if it is not paid press «Void the cheque».
