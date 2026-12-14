---
name: send-payment-reminders
description: How the company reminds customers of overdue invoices (تذكير العملاء بالسداد) — who is due a reminder today and why, the reminder levels (a friendly reminder, a second reminder, a final notice) and their texts, sending by email or text message, automatic daily sending (off unless turned on), holding a customer (a dispute, an agreed plan), the reminder log and printing it. Use when someone asks which customers are late, how to send them a reminder, why a customer was not reminded, what a reminder said, or how to stop reminders to one customer.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: تذكير العملاء بالسداد
  title-en: Send payment reminders
  keywords: تذكير العملاء, مطالبة بالسداد, فواتير متأخرة, عملاء متأخرون, إنذار نهائي, payment reminder, dunning, overdue invoices, late customers, final notice
  screen: Accounting/Dunning
---

# Payment reminders

**Where:**
- Accounting › Receivables › Payment reminders
  (Arabic: المحاسبة › العملاء › تذكير العملاء بالسداد).
- Accounting › Receivables › Reminder log
  (Arabic: المحاسبة › العملاء › سجل التذكيرات).
- Accounting › Receivables › Reminder levels
  (Arabic: المحاسبة › العملاء › مراحل التذكير).
- **Held customers** is a button on the payment reminders page.

## What makes a customer late
- The amounts come from the receivables aging itself: posted invoices, the customer's payment terms (an invoice is due on its date plus the terms), receipts applied to their own invoices first and the rest to the oldest due.
- An invoice is overdue the day after its due date. A reminder lists only overdue invoices, so it never disagrees with the aging.
- The customer's **stage** is the highest active level their **oldest** overdue invoice has reached (for example 1, 30 or 60 days late).

## Who is due a reminder today
The page lists every customer with something overdue and one decision each, checked in this order:
1. **On hold**: a hold is in force (the reason shows).
2. **Below the minimum amount**: the overdue total is under the minimum set in the settings.
3. **Below the first level**: no active level has been reached yet.
4. **No email or phone for this level**: no valid email (for an email level) or phone (for a text level).
5. **Due today**: never reminded at this stage, or the stage repeats and its repeat days have passed.
6. **Again in N days** (the stage repeats) or **Already sent at this level** (it is sent once).
- A reminder from an earlier, settled episode (before the oldest invoice now overdue fell due) does not count.

## Sending
1. Tick the customers marked **Due today** (needs *post*). **Preview** shows the exact letter first.
2. **Send the ticked reminders**. The server decides again for each customer before writing: someone who paid, was held, or was reminded by a colleague in the meantime is skipped.
- An email goes to the company outbox, which delivers it. Its fate (waiting, sent, failed) shows in the log.
- A text message waits as **Waiting to be sent** until an SMS provider is connected; **Send waiting texts** in the log sends them then. Nothing is pretended sent.
- Each reminder sent is one line in the log, naming who sent it.

## Automatic sending
- **Off by default.** A person turns it on in Reminder levels › Reminder settings (needs *manage*).
- When on, the daily run sends exactly what the page would mark Due today, and the log shows it as sent automatically.

## Reminder levels
- Each level has an order, a name, the days overdue it starts at, how often it repeats (0 = once), its channels and its texts: email subject and text in Arabic (required) and English (optional), and a text message.
- Placeholders filled for each customer: `{customer}` `{company}` `{total}` `{currency}` `{oldest_days}` `{count}` `{date}` `{invoices}` (the table of overdue invoices; in a text message, their number). An unknown placeholder is refused.
- **Create the suggested levels** starts from three: a friendly reminder the day after the due date (once), a second reminder at 30 days (every 14 days) and a final notice at 60 days (every 7 days). All editable.
- A level can be stopped and resumed; reminders already written stay in the log.
- Settings: the letter language (Arabic, English, or both in one letter), the minimum amount worth chasing, automatic sending.

## Held customers
- A hold stops every reminder to one customer, by hand or automatic, until it ends: a dispute, an agreed instalment plan, a legal case. A reason is required; an end date is optional.
- **Lift the hold** ends it today; the hold stays in the list as the record.

## Printing
- The reminder log prints through Report Studio: **Print the log** (dataset "Payment reminder log").

## Answering questions
- "Which customers are late?" → Payment reminders: everyone with something overdue, oldest first, with what each owes.
- "Why wasn't this customer reminded?" → read the decision on the page: on hold, below the minimum amount, below the first level, no email or phone, or already sent at this level.
- "Did the reminder reach them?" → Reminder log: the email's status comes from the outbox.
- "Stop reminding this customer" → Held customers › Hold a customer.
- The assistant explains and points to the screen. It never sends a reminder itself, never turns automatic sending on, and never holds or releases a customer.


## العربية

1. افتح المحاسبة ثم «العملاء» ثم «تذكير العملاء بالسداد».
2. راجع قرار كل عميل، وحدّد العملاء الذين حان تذكيرهم اليوم، واضغط «معاينة» لترى الرسالة.
3. اضغط «إرسال التذكيرات المحددة» ثم أكّد.
4. تابع النتيجة في «سجل التذكيرات»، وأوقف التذكير لعميل من «العملاء الموقوف تذكيرهم» عند الحاجة.

## English

1. Open Accounting, then «Receivables», then «Payment reminders».
2. Read each customer's decision, tick those due a reminder today, and press «Preview» to see the letter.
3. Press «Send the ticked reminders» and confirm.
4. Follow the outcome in the «Reminder log», and stop reminders to a customer from «Held customers» when needed.
