---
name: import-and-match-bank-statements
description: How to import a bank statement (كشف حساب بنكي) from Excel, CSV or an MT940 file, how the automatic matching with the ledger works (same amount, date within ± n days, reference), how to match by hand, undo a match, turn a bank charge or interest line into a journal, and close the statement into a bank reconciliation. Use when someone asks why a statement line did not match, why a file was refused, or how to reconcile a bank account from its statement.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: استيراد كشف البنك ومطابقته
  title-en: Import and match a bank statement
  keywords: كشف حساب بنكي, استيراد كشف البنك, مطابقة البنك, تسوية بنكية, bank statement, import bank statement, bank matching, bank reconciliation
  screen: Accounting/BankStatements
---

# Bank statements and matching

**Where:** Accounting › Banks & cash › Bank statements and matching
(Arabic: المحاسبة › البنوك والنقدية › كشوف البنك والمطابقة).

## The idea
- The **statement** is what the bank says happened; the **ledger** is what the company recorded.
- **Matching** pairs each statement line with **one posted ledger line** of the bank account's GL account.
- A ledger line can answer **only one** statement line; the database refuses a second.
- **Nothing is posted** by importing or matching. Only "Make a journal" posts, through the journal writer.
- There is **no live link to the bank**: the statement always comes as a file.

## Steps
1. **Import a bank statement**:
   - choose the bank account;
   - choose the file:
     - the **Excel or CSV template** of the screen (date, description, reference, withdrawal, deposit), or
     - an **MT940** file from the bank (.sta, .940, .txt);
   - optionally type the opening and closing balances. An MT940 file brings its own balances, and the file's balances win over typed ones;
   - **Upload and check**. Every line is shown with its reasons, and nothing is saved yet.
2. **Import and match** (choose the date window, ± 3 days by default). This saves the lines and runs the automatic matching at once.
3. On the statement's page, for each line still marked «Not in the ledger yet»:
   - **Match (n)**: pick from the ledger lines of the **same amount**, nearest date first;
   - **Make a journal**: for what the bank has and the ledger does not (bank charges, interest, an unrecorded transfer):
     - choose the other side's account. It is suggested from the last line with the same description;
     - choose a cost centre if the account needs one;
     - the journal is posted on the line's date and matched at once.
4. **Match automatically** can be run again at any time, for example after posting a cheque that was missing.
5. **Undo the match** frees both lines. A journal made from a line stays posted; reverse it from the journals screen if it is not needed.
6. **Close the statement** when every line is matched. This saves the **bank reconciliation** dated the statement's last day (statement closing balance against the cleared ledger lines), and the matches become final.

## The automatic rules
- Same signed amount: a deposit matches a debit to the bank, a withdrawal a credit.
- The entry date is within ± the days chosen.
- If several ledger lines fit, keep the one whose entry or line text carries the statement's **reference** (cheque number), compared on letters and digits only.
- Two identical lines on each side (two equal charges) are paired in date order.
- Anything still ambiguous is **left for a person**: the rules never guess.
- Reversed entries and their reversals are never offered, because they never reached the bank.

## Rules the system applies
- The same statement cannot be imported twice for a bank. It is recognised by its lines, even if saved again or in another format.
- A line already in an earlier statement (overlapping periods) is skipped, not duplicated.
- If the opening + deposits − withdrawals ≠ the closing balance, the file is refused.
- For MT940, the account in the file must be the chosen bank's number or IBAN.
- Each line is either a withdrawal or a deposit, positive, with no more decimals than the currency allows.
- **Foreign-currency** bank accounts cannot be matched yet, because the ledger does not keep each line's foreign amount (accounting item 19).
- A statement **closes** only:
  - when all its lines are matched, and
  - after the earlier statements of the same bank are closed.
- A statement imported by mistake can be **removed** while it is open and has no matches.
- Above the approval threshold, a journal from a line is saved as a **draft**. The line is matched automatically once the draft is posted and the matching is run again.

## Answering questions
- "Why didn't this line match?" Usually one of these:
  - no ledger line has the same amount;
  - the date is outside the window;
  - two ledger lines fit equally.

  Open **Match (n)** to see the candidates.
- "Why was the file refused?" → the red message under the bank, file or balance field, or under the row.
- "Is the bank account reconciled?" → a closed statement says «Closed and reconciled»; the difference, if any, is on the Reconciliations page.
- The assistant explains and points to the screen; it never imports, matches, posts or closes anything itself.


## العربية

1. افتح المحاسبة ثم «البنوك والنقدية» ثم «كشوف البنك والمطابقة» واضغط «استيراد كشف حساب بنكي».
2. اختر الحساب البنكي والملف ونافذة التاريخ، ثم اضغط «استيراد ومطابقة».
3. في صفحة الكشف عالج كل سطر غير موجود في الدفاتر: طابقه يدويًا أو أنشئ له قيدًا.
4. عندما تتطابق كل الأسطر اضغط «إقفال الكشف» لحفظ التسوية البنكية.

## English

1. Open Accounting, then «Banks & cash», then «Bank statements and matching», and press «Import a bank statement».
2. Choose the bank account, the file and the date window, then press «Import and match».
3. On the statement's page, deal with each line not in the ledger yet: match it by hand or make its journal entry.
4. When every line is matched, press «Close the statement» to save the bank reconciliation.
