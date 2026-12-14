---
name: import-accounts-opening-balances-and-journals
description: How to import the chart of accounts, opening trial-balance figures or many journal entries from an Excel file (استيراد شجرة الحسابات أو الأرصدة الافتتاحية أو القيود من Excel), what each template column means, and why a row was refused. Use when someone is moving to the system from another program, has balances in a spreadsheet, or asks why an import shows errors or saved nothing.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: استيراد الحسابات والأرصدة الافتتاحية والقيود من Excel
  title-en: Import accounts, opening balances and journals from Excel
  keywords: استيراد من Excel, استيراد دليل الحسابات, أرصدة افتتاحية, استيراد قيود, ملف Excel, import from excel, import chart of accounts, opening balances, import journal entries
  screen: Accounting/LedgerImport
---

# Import from Excel: accounts, opening balances, journals

**Where:** Accounting › General › Import from Excel
(Arabic: المحاسبة › عام › الاستيراد من Excel). Three tabs: Chart of accounts, Opening balances, Journal entries.

## How it works (the same for all three)
1. **Download the template** of the tab. A second sheet, "How to fill", explains every column.
2. Fill it in Excel and **Upload and check**. Every row is checked and shown with its own reasons in red.
   **Nothing is saved at this step.** "Rows with errors only" and the search box help with a long file.
3. When every row passes, press the save button and confirm. The rows are **checked again** on the server and
   saved **together, in one transaction**. One error anywhere, even a change since the check, and **nothing** is
   saved: the ledger never holds half an import.

## Chart of accounts
- Columns: account code, Arabic name, English name, account type (ASSET, LIAB, EQUITY, REV, EXP), parent account code,
  postable (yes/no), cost centre required (yes/no), cash-flow category (Operating, Investing, Financing or empty).
- The code must be new and appear once in the file. The parent may be an existing account or another row of the file,
  in any order: parents are created before their children.
- A parent must be a heading account (postable = no) of the same type. An account with children in the file cannot be
  postable; an empty "postable" means yes unless the account has children.
- Permission: managing the chart of accounts.

## Opening balances
- The template lists every postable, active account that can take a general-ledger opening. Fill the debit **or**
  the credit of each account with a balance; leave the rest empty (shown as "left empty", not an error).
- Choose the **cut-off date**. Once the first opening balance is entered, that date is fixed for all of them.
- Everything posts as **one entry**; the difference between debits and credits goes to the opening-balance account
  (3301), which the screen shows before you confirm.
- Refused here, on purpose: customer and supplier control accounts (use the customer/supplier opening balances, so
  each party's own balance exists), inventory accounts (use opening stock, so quantities and costs exist), the
  opening-balance account itself, an account that already has an opening balance, and anything after the opening
  balances are locked.
- Permission: managing the chart of accounts.

## Journal entries
- Each row is one line: entry no., date (yyyy-mm-dd), description, account code, debit, credit, cost centre code,
  line description. Rows with the same entry no. make one entry.
- Every entry needs two lines or more, one date, and must balance. The date must fall in an open fiscal period.
- Choose **Save as drafts** (nothing reaches the ledger until each draft is posted) or **Post the entries**. Posting
  follows the manual-journal rule: an entry above the approval threshold is saved as a draft for the chief accountant.
- An account that requires a project cannot be imported; enter that entry on the journal screen.
- Permission: posting journal entries.

## Rules for every amount
- Positive numbers, in their own column; never both debit and credit on a line.
- No more decimal places than the company's currency (three for the Kuwaiti dinar): an extra digit is refused, never
  rounded silently. Arabic-Indic digits and thousands separators are accepted.

## Answering questions
- "Why was nothing saved?" One row (or a whole-file condition such as a closed period or locked opening balances)
  failed. The page lists it above the table and under the row.
- "Where did the difference go?" To the opening-balance account 3301, in the same entry.
- After an import, the accounts appear in the chart, the opening entry opens on its own page, and imported journals
  appear in the journals list (as drafts or posted).


## العربية

1. افتح المحاسبة ثم «عام» ثم «الاستيراد من Excel» واختر التبويب: دليل الحسابات أو الأرصدة الافتتاحية أو القيود.
2. اضغط «تنزيل النموذج»، واقرأ في الملف الورقة التي تشرح كل عمود.
3. املأ الملف في Excel ثم اضغط «رفع الملف وفحصه»، وتظهر أسباب رفض كل صف باللون الأحمر.
4. عندما تنجح كل الصفوف اضغط زر الحفظ وأكّد، فيُعاد فحص الصفوف ثم تُحفظ.

## English

1. Open Accounting, then «General», then «Import from Excel», and choose the tab: chart of accounts, opening balances or journal entries.
2. Press «Download the template» and read its «How to fill» sheet, which explains every column.
3. Fill it in Excel and press «Upload and check»: each row shows its own reasons in red.
4. When every row passes, press the save button and confirm: the rows are checked again and saved.
