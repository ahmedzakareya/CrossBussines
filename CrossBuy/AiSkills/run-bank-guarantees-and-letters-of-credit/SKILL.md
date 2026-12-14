---
name: run-bank-guarantees-and-letters-of-credit
description: How to register a letter of guarantee (خطاب ضمان) or a letter of credit (اعتماد مستندي), post its cash margin and bank charges, extend it, release it or record a claim, and how exposure and expiry follow-up work. Use when someone asks how much the banks are committed for, which letters expire soon, why a letter action was refused, or how a claim is posted.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: خطابات الضمان والاعتمادات المستندية
  title-en: Run letters of guarantee and letters of credit
  keywords: خطاب ضمان, اعتماد مستندي, تأمين نقدي, انتهاء خطاب الضمان, letter of guarantee, bank guarantee, letter of credit, cash margin
  screen: Accounting/BankInstruments
---

# Guarantees and letters of credit

**Where:** Accounting › Banks & cash › Guarantees and letters of credit
(Arabic: المحاسبة › البنوك والنقدية › خطابات الضمان والاعتمادات).

## The idea
- A letter is the **bank's promise to pay a beneficiary** on the company's behalf (a tender bond, an advance-payment
  guarantee, an import letter of credit).
- Its **face amount is a commitment, not money that moved**, so it is **never posted**. The screen shows it as
  **exposure** = face amount − cash margin, per letter and in total.
- What moves money **is** posted, each through the journal writer:
  - **cash margin** at issue: debit the margin-deposit account / credit the bank;
  - **bank charges** (issue, extension, any time): debit the bank-charges expense / credit the bank;
  - **release**: debit the bank / credit the margin account. The margin comes back and the letter closes;
  - **claim** (the beneficiary called it and the bank paid): debit what it settles. The whole margin is credited
    first; the bank is credited with the rest, or debited with the excess if the margin was larger.

## Steps
1. **Register a letter**: kind, the bank's reference, issuing bank account, beneficiary, purpose, face amount,
   issue and expiry dates. Add an optional **cash margin** and its asset account; it must not be a bank account's
   or a cash box's own account.
2. On the letter's page:
   - **Bank charges** at any time, even after it closes;
   - **Extend**: a later expiry date, with an optional fee;
   - **Release**;
   - **Record a claim**.
3. **Run the expiry follow-up now** (list page) does at once what runs every day.

## Rules the system applies
- The same bank reference cannot be registered twice for the same kind and bank.
- The margin cannot be negative or larger than the letter. The expiry cannot precede the issue date. An extension
  must move the expiry later.
- A claim cannot exceed the face amount, and is charged to what it settles, never to the bank or the margin account.
- Every action locks the letter first: two releases, or a release and a claim, cannot both pass.
- Above the approval threshold the entry is saved as a **draft** for the chief accountant. The letter's history shows
  «Draft awaiting approval».
- Every entry links back to the letter («Source: Bank Instrument #n»).

## Expiry follow-up
- Thirty days before an active letter expires, **one task** is created, due on the expiry date. It becomes overdue
  in the Attention list if nobody acts.
- An extension (new expiry date) produces a new task.
- It is switched off, or routed to a person, from the task automation rule «BankInstrumentExpiry».

## Answering questions
- "How much are the banks committed for?" → the **Exposure** card (face − margin of active letters).
- "What expires soon?" → **Expiring within 30 days**; **Past expiry, still active** means a letter nobody released.
- "Why was it refused?" → the red message under the field.
- The assistant explains and points to the screen; it never registers, releases or claims anything itself.


## العربية

1. افتح المحاسبة ثم «البنوك والنقدية» ثم «خطابات الضمان والاعتمادات».
2. اضغط «تسجيل خطاب» وأدخل النوع ومرجع البنك والمستفيد والمبلغ وتاريخ الانتهاء، ثم احفظ وأكّد.
3. من صفحة الخطاب سجّل التأمين النقدي أو التمديد أو الإفراج حسب ما يحدث.
4. اضغط «تشغيل متابعة الانتهاء الآن» لترى الخطابات التي يقترب انتهاؤها.

## English

1. Open Accounting, then «Banks & cash», then «Guarantees and letters of credit».
2. Press «Register a letter», enter the kind, the bank's reference, the beneficiary, the amount and the expiry date, then save and confirm.
3. From the letter's page record the cash margin, an extension or a release as it happens.
4. Press «Run the expiry follow-up now» to see the letters close to expiry.
