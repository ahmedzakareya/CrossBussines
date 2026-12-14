---
name: run-petty-cash-and-custody
description: How to give an employee a petty-cash fund (custody, عهدة نقدية), top it up, turn their receipts into an approved expense claim, take cash back and close the fund, and how employee salary advances are read and reconciled from HR. Use when someone asks how to record custody, why a claim or a top-up was refused, how much an employee still holds, or whether advances match the ledger.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: العهد النقدية ومصروفاتها
  title-en: Run petty cash and custody
  keywords: عهدة نقدية, صندوق نثرية, مصروفات نثرية, تعويض العهدة, سلفة موظف, petty cash, custody fund, expense claim, top up, employee advance
  screen: Accounting/PettyCash
---

# Petty cash and custody

**Where:** Accounting › Banks & cash › Petty cash and custody (Arabic: المحاسبة › البنوك والنقدية › العهد النقدية),
and Accounting › Banks & cash › Employee advances (سلف الموظفين).

## The idea
- A **custody fund** is cash one employee (the custodian) holds for the company, on an **asset account of its own**.
- Its **balance is the ledger balance** of that account, never a typed figure.
- The **float limit** is the most the custodian may hold at any time.

## Steps
1. **New fund**: name, custodian (an active employee), float limit, and an empty asset account that no bank account,
   cash box, other open fund or the employee-loans account uses.
2. **Top up**: an amount, a date and the bank account or cash box it comes from. Posted at once:
   debit the fund / credit the bank or cash box. The dialog proposes the room left under the float.
3. **New expense claim**: the custodian's receipts, one line each (expense account, amount, optional cost centre,
   note, receipt number). It is saved **for review**; nothing is posted yet.
4. **Approve** a waiting claim: debit each expense / credit the fund, in one entry. **Reject** asks for a reason,
   which stays on the claim; nothing is posted.
5. **Return cash**: cash handed back, debit the bank or cash box / credit the fund.
6. **Close fund**: only when it holds nothing and no claim or draft entry is waiting.

## Rules the system applies
- A top-up may not take the balance past the float (top-ups waiting as draft entries count too).
- A claim may not exceed the cash the custodian holds that other waiting claims have not spoken for.
- Approving re-checks the balance under a lock, so two approvals or two top-ups at once cannot both pass.
- Above the approval threshold the entry is saved as a **draft** for the chief accountant; the fund moves once it is approved.
- Every entry carries the custodian on the fund's line and links back to the fund («Source: Petty Cash #n»).
- A movement whose entry was reversed by hand shows **Reversed** and no longer counts.

## Employee advances
- Advances and loans are **HR's records** (HR › Loans & advances), granted there and repaid by payroll. Accounting
  does not copy them.
- The Employee advances screen lists each one with what is repaid and outstanding, the cash the employee also
  holds in custody (what the company would collect on leaving), and a **reconciliation**: the outstanding total
  in HR against the ledger balance of the account the posting rule Payroll / EmployeeLoans names. A difference
  means a hand-posted entry on that account or a reversed payment or deduction.

## Answering questions
- "How much does X hold?" → the fund's **Balance**; "how much more can I give?" → **Can be topped up by**.
- "Why was the claim refused?" → the red message under the receipts: usually more than the cash held, or a
  non-expense account.
- The assistant explains and points to the screen; it never posts, approves or rejects anything itself.


## العربية

1. افتح المحاسبة ثم «البنوك والنقدية» ثم «العهد النقدية» واضغط «عهدة جديدة».
2. أدخل الاسم وأمين العهدة وحد الرصيد والحساب، ثم موّلها بالضغط على «تغذية العهدة» من حساب بنكي أو صندوق نقدية.
3. اضغط «مطالبة مصروفات جديدة» وأدخل إيصالات أمين العهدة، سطرًا لكل إيصال.
4. يضغط شخص آخر «اعتماد» فيُرحَّل قيد المطالبة، أو «رفض المطالبة» مع ذكر السبب.

## English

1. Open Accounting, then «Banks & cash», then «Petty cash and custody», and press «New fund».
2. Enter the name, the custodian, the float limit and the account, then fund it with «Top up» from a bank account or cash box.
3. Press «New expense claim» and enter the custodian's receipts, one line each.
4. Someone else presses «Approve» and the claim's entry is posted, or «Reject the claim» with a reason.
