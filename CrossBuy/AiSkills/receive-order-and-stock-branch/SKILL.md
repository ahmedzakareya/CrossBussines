---
name: receive-order-and-stock-branch
description: Turn a received purchase order into the supplier's invoice, then move part of the stock from the main store to a branch store. Use when somebody asks how to receive goods for a branch.
license: Proprietary
allowed-tools: purchasing.invoice inventory.transfer
metadata:
  module: Inventory
  action: purchase
  title-ar: استلام أمر الشراء وتزويد الفرع بالبضاعة
  title-en: Receive a purchase order and stock a branch
  keywords: استلام بضاعة للفرع, استلام أمر شراء وتحويله للفرع, تزويد الفرع بالبضاعة, receive goods for a branch, stock a branch
  screen: Inventory/PurchaseOrders
---

# Receive a purchase order and stock a branch

Goods arrive at the main store against a purchase order; part of them is then sent on to a
branch. The invoice comes first, because it is what puts the goods into stock.

## العربية

1. افتح شاشة أوامر الشراء وتأكد أن الكميات المستلمة تطابق أمر الشراء.
2. حوّل أمر الشراء إلى فاتورة المورّد، فتدخل البضاعة المخزن الرئيسي. {act:purchasing.invoice}
3. حوّل الكمية المطلوبة من المخزن الرئيسي إلى مخزن الفرع. {act:inventory.transfer}
4. تأكد من رصيد الصنف في مخزن الفرع من شاشة الأصناف.

## English

1. Open the purchase orders screen and check that the quantities received match the order.
2. Turn the purchase order into the supplier's invoice, which puts the goods into the main store. {act:purchasing.invoice}
3. Move the quantity needed from the main store to the branch store. {act:inventory.transfer}
4. Check the item's balance in the branch store on the items screen.
