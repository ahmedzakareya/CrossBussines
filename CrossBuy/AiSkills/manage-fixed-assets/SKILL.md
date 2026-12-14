---
name: manage-fixed-assets
description: How the company keeps its fixed assets (الأصول الثابتة) — recording an asset, the three depreciation methods (straight line, declining balance, units of production), part-month depreciation by the day, recording the units an asset produced each month, revaluation to fair value, impairment, moving an asset to another cost centre or branch, disposal, and asset categories with their accounts. Use when someone asks how much an asset depreciates, why a month was not depreciated, how to revalue or impair an asset, how to move it, what happens to the surplus on disposal, or how to set up a category.
license: Proprietary
allowed-tools:
metadata:
  module: Accounting
  action: post
  title-ar: إدارة الأصول الثابتة وإهلاكها
  title-en: Manage fixed assets and their depreciation
  keywords: أصل ثابت, الأصول الثابتة, إهلاك, القسط الثابت, القسط المتناقص, وحدات الإنتاج, إعادة تقييم, هبوط في القيمة, نقل أصل, استبعاد أصل, فئات الأصول, fixed asset, depreciation, straight line, declining balance, units of production, revaluation, impairment, move an asset, dispose of an asset, asset categories
  screen: Accounting/FixedAssets
---

# Fixed assets

## العربية

1. افتح المحاسبة ثم «الأصول الثابتة» ثم «الأصول الثابتة».
2. لتسجيل أصل اضغط «أصل جديد»، واختر الفئة وطريقة الإهلاك، وأدخل التكلفة والعمر الإنتاجي والحساب الذي اشتُري الأصل مقابله، ثم احفظ وأكّد ليُرحَّل قيد الاقتناء.
3. لأصل يُهلَك بوحدات الإنتاج افتح بطاقته وسجّل وحدات كل شهر في «الوحدات الشهرية» قبل تشغيل الإهلاك.
4. لإعادة التقييم أو تسجيل هبوط في القيمة أو نقل الأصل أو استبعاده افتح بطاقة الأصل واختر الإجراء، وأدخل التاريخ والقيمة والسبب، ثم أكّد ليُرحَّل القيد.

## English

1. Open Accounting, then «Fixed assets», then «Fixed assets».
2. To record an asset press «New asset», choose the category and the method, enter the cost, the useful life and the account it was bought against, then save and confirm: the acquisition entry is posted.
3. For a units-of-production asset open its card and record each month's units under «Units each month» before the depreciation run.
4. To revalue, record an impairment, move or dispose of the asset, open its card, choose the action, enter the date, the amount and the reason, and confirm: the journal entry is posted.


**Where:**
- Accounting › Fixed assets › Fixed assets
  (Arabic: المحاسبة › الأصول الثابتة › الأصول الثابتة). Open an asset with the eye button to see its card.
- Accounting › Fixed assets › Asset categories
  (Arabic: المحاسبة › الأصول الثابتة › فئات الأصول).
- Accounting › Fixed assets › Depreciation runs
  (Arabic: المحاسبة › الأصول الثابتة › تشغيل الإهلاك).

## Recording an asset (needs *post*)
- **New asset** asks for the name, category, acquisition date, cost, salvage value, useful life in months, the method, the cost centre, the branch and the account it was bought against. Saving posts the acquisition entry.
- With no method chosen, the asset takes its category's method (and declining factor), else straight line.
- A refusal shows in red under the field it concerns, with what was typed kept.

## The three methods
- **Straight line**: the same amount each month, (cost − salvage) ÷ life.
- **Declining balance**: each month, carrying amount × factor ÷ life. The factor is 2 for double-declining, more than 0 and at most 4. When the straight-line share of what is left would be larger, that is charged instead, so the asset reaches its salvage value by the end of its life.
- **Units of production**: each month, what is left to depreciate × the month's units ÷ the units left. The life in units is entered on the asset.
- No method takes the carrying amount below the salvage value.

## Part months
- Assets recorded from now on are depreciated **by the day** in their first month (from the acquisition date) and on disposal (up to the disposal date).
- Assets recorded before keep **whole months**, so their past figures never change. The asset card shows which applies (First and last month).

## Units of production
- On the asset card, **Units each month** records the units for one month (needs *post*). A month can be changed until it is depreciated, and units can be recorded for this month or an earlier one only.
- The depreciation run charges each month by its units. **A month with no units is not depreciated**, and the run stops at the last month that has units.

## Revaluation, impairment and moves (needs *manage*)
All three start from an asset that is up to date: depreciation has been run through the month before the date, not past the date's month, and the asset has no later adjustment. Each needs a reason and is written to the asset's history with the journal entry it posted.
- **Revalue**: enter the fair value. An increase first reverses any earlier decrease that was charged to profit or loss, and the rest goes to the revaluation surplus in equity. A decrease first uses up this asset's surplus, and the rest is charged to profit or loss. Accumulated depreciation is eliminated, and the asset is depreciated afterwards over its remaining months from the new amount.
- **Record an impairment**: enter the recoverable amount (less than the carrying amount). The loss uses up the asset's surplus first, the rest is charged to profit or loss, and it is held in accumulated impairment. Depreciation then continues on the lower amount. Reversing an impairment is not offered.
- Revaluation and impairment need the asset's category to name three accounts: revaluation surplus (equity), impairment loss (expense) and accumulated impairment. Without them the screen says so and nothing is posted; it never guesses an account.
- **Move the asset**: to another cost centre (a journal entry carries the cost and accumulated depreciation there) and/or another branch. A branch move is recorded on the asset only, because the ledger has no branch yet.

## Disposal (needs *manage*)
- **Dispose** asks for the date, the proceeds, the account they were received in, and a reason. Depreciation is charged up to the disposal date first, then the gain or loss is posted.
- An asset that carries an impairment clears it on disposal, so its category must name the accumulated impairment account.
- The revaluation surplus stays in equity on disposal; it is not taken to profit or loss.

## Asset categories (needs *manage* to change)
- Each category holds a default life, a method (and declining factor), the cost, accumulated depreciation and expense accounts, and optionally the three remeasurement accounts: all three or none.
- **Edit** changes the category for assets recorded from then on. Assets already recorded keep their own method.

## Answering questions
- "How much does this asset depreciate?" → the asset card: Monthly depreciation (for units of production, the next month's charge from the units recorded for it).
- "Why wasn't this month depreciated?" → for a units-of-production asset, no units were recorded for that month; otherwise check the depreciation runs.
- "Why can't I revalue this asset?" → read the message: depreciation is behind, the date is before a later adjustment, or the category names no remeasurement accounts.
- The assistant explains and points to the screen. It never records, revalues, impairs, moves or disposes of an asset itself.
