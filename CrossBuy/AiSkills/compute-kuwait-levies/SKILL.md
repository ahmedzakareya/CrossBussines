---
name: compute-kuwait-levies
description: How the Kuwaiti levies on company profit are set up and computed — Zakat (الزكاة, 1%), the National Labour Support Tax (ضريبة دعم العمالة الوطنية, 2.5%, listed companies) and the KFAS contribution (حصة مؤسسة الكويت للتقدم العلمي, 1%) — where their rules are edited, what is deducted from each base, how the accrual journal is posted and reversed, and why the screens say the rules were not reviewed by an accountant. Use when someone asks how much zakat or NLST the company owes, why a levy is zero, when it is due, or how to correct a computed levy.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: احتساب الزكاة ودعم العمالة الوطنية ومؤسسة الكويت للتقدم العلمي
  title-en: Compute Zakat, NLST and KFAS
  keywords: الزكاة, ضريبة دعم العمالة الوطنية, مؤسسة الكويت للتقدم العلمي, استقطاعات الأرباح, zakat, nlst, kfas, kuwait levies, national labour support tax
  screen: Accounting/KwLevies
---

# Zakat, NLST and KFAS

**Where:** Accounting › Tax › Zakat, NLST and KFAS
(Arabic: المحاسبة › الضرائب › الزكاة ودعم العمالة الوطنية ومؤسسة الكويت للتقدم العلمي).
The rules are on **Levy settings**, a button on that page.

## Important: not reviewed by an accountant
- The rates, bases and due dates were **built from published sources**: Law 46/2006 (zakat), Law 19/2000 Art. 12 (NLST), Companies Law 1/2016 Art. 222 (statutory reserve), and the guides of audit firms. Each levy shows its sources.
- **No accountant has reviewed them.** Both screens say so, in red, until the name of a reviewing accountant is recorded at the bottom of the settings page.
- Changing any rule afterwards **clears the review**, and the warning comes back.
- When asked for an amount, the assistant repeats this warning and recommends confirming with the company's accountant.

## The rules (editable, never fixed in the program)
For each levy, on Levy settings:
- **switched on or off**. All three start off, because only the company knows whether it is subject. Zakat applies to Kuwaiti shareholding companies (public and closed); NLST only to companies listed on Boursa Kuwait; KFAS to Kuwaiti shareholding companies;
- **rate** (defaults 1%, 2.5% and 1%);
- **expense account** (an expense) and **payable account** (a liability). These are required before the levy can be computed, and the program never guesses an account;
- for KFAS: **deduct the statutory reserve** (10% by default) and **deduct losses brought forward**;
- **due date**: day N of the month M months after the year end (default: the 15th of the 4th month);
- the **board remuneration account**: excluded from the profit, because every base is measured before it.

## How a levy is computed
1. **Profit**: from the ledger, the year's revenue less expense, without the year-end closing entry, the levy expense accounts and the board remuneration account.
2. **Less the deductions typed** for that levy:
   - zakat and NLST: dividends from, and the share of profit of associates in, companies that already pay the same levy;
   - NLST: the share of profit belonging to foreign corporate shareholders;
   - KFAS: the statutory reserve transfer (computed, or 0 once the reserve passed half the capital) and losses brought forward;
   - other deductions, explained in the note.
3. **Base** = profit − deductions, never below zero. A loss year owes nothing.
4. **Levy** = base × rate, rounded to the currency, less the levy paid by consolidated subsidiaries (never below zero).
5. **Show the working** displays every line and saves nothing.
6. **Compute and post** saves the computation and posts the accrual: Dr levy expense / Cr levy payable, dated the year's last day. Above the approval threshold the journal is saved as a **draft** awaiting approval.

## Rules the system applies
- One computation per levy and year. To correct one, **Reverse** it: its journal is reversed by a mirror entry dated today and nothing is deleted. Then compute again.
- A computation whose journal is still a draft cannot be reversed. Approve or cancel the draft on the journal screen first.
- Every refusal appears in red under its field.
- The list prints through Report Studio (**Print**), never from the page itself.

## Answering questions
- "How much zakat do we owe for 2026?" → read the list for that year (the amount and the due date), and add the not-reviewed warning if the page shows it.
- "Why is it zero?" → the year made a loss, the deductions exceed the profit, or the subsidiaries' credit covers it. **Show the working** explains which.
- "The levy is switched off" or "Set the accounts first" → open Levy settings.
- The assistant explains and points to the screen; it never computes, posts or reverses a levy itself.


## العربية

1. افتح المحاسبة ثم «الضرائب» ثم «الزكاة ودعم العمالة الوطنية ومؤسسة الكويت للتقدم العلمي».
2. راجع قواعد كل استقطاع في «إعدادات الرسوم»، فهي قابلة للتعديل ولم يراجعها محاسب.
3. اختر السنة والاستقطاع، وأدخل الخصومات، ثم اضغط «اعرض طريقة الحساب»، ولا يُحفظ شيء.
4. اضغط «احسب ورحّل» ثم أكّد ليُرحَّل قيد الاستحقاق بتاريخ آخر يوم في السنة.

## English

1. Open Accounting, then «Tax», then «Zakat, NLST and KFAS».
2. Review each levy's rules in «Levy settings»: they are editable and have not been reviewed by an accountant.
3. Choose the year and the levy, enter the deductions, then press «Show the working», which saves nothing.
4. Press «Compute and post» and confirm: the accrual is posted on the year's last day.
