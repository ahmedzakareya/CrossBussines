ID = 'udi'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل السابع والثلاثون', 'CHAPTER THIRTY-SEVEN', 'Chapter 37'
AR_TITLE, EN_TITLE = 'زرعات المورّد: الاستلام برمز UDI والبحث عند السحب', "The supplier's implants: received by their UDI, found on a recall"
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل السابع والثلاثون · زرعات المورّد', "Chapter 37 · The supplier's implants"
AR_PATH = 'الطريق: <b>الإمداد والجودة ← طلبات الأقسام</b>، بطاقة <b>زرعات مخزون الأمانة</b>'
EN_PATH = 'The way: <b>Supply &amp; quality › Ward requisitions</b>, the <b>Consignment implants</b> card'
F = lambda n, name, cap, w='': f'  <figure><img src="img/{n}-{name}.png" alt=""{w}><figcaption><span class="fn">الشكل 0</span>{cap}</figcaption></figure>'
G = lambda n, name, cap, w='': f'  <figure><img src="img/en/{n}-{name}.png" alt=""{w}><figcaption><span class="fn">Figure 0.</span>{cap}</figcaption></figure>'
MD = ' style="width:55%;margin:0 auto"'
SM = ' style="width:40%;margin:0 auto"'
AR = '\n'.join([
'  <p class="open"><span class="w">الزرعات</span> التي يتركها المورّد في المستشفى، كالدعامات القلبية والمفاصل الصناعية، تبقى ملكًا له حتى تُستعمل في عملية، ولا تدخل مخزون المستشفى ولا دفاتره قبل ذلك. وعلى كل زرعة منها رمز UDI، وهو المعرّف الفريد للجهاز الطبي. ومنه يُعرف المنتج ورقم تشغيلته وتاريخ انتهائه ورقمه التسلسلي. وفي هذا الفصل تُستلم الزرعات بمسح هذا الرمز، ثم يُبحث عنها برقم المنتج كما يُفعل حين يسحب المورّد تشغيلة معيبة.</p>',
'  <h3>استلام الزرعات</h3>',
'  <p>في بطاقة <b>زرعات مخزون الأمانة</b> يُضغط <b>استلام زرعات</b>، ويُختار المورّد والبند، ثم يُكتب السعر المتفق عليه. وفي مربع <b>الأرقام التسلسلية أو رموز UDI</b> يُمسح رمز كل زرعة بالماسح، أو يُكتب رقمها التسلسلي، سطرًا لكل زرعة. ومن رمز UDI يقرأ النظام الرقم التسلسلي والتشغيلة وتاريخ الانتهاء، ويحفظ رقم المنتج (GTIN). ويسأل النظام قبل الاستلام.</p>',
F(260, 'udi-confirm', 'السؤال قبل الاستلام: «تبقى ملكًا للمورد حتى تُستعمل».', SM),
'  <h3>رمز لا يُقرأ يُرفض</h3>',
'  <p>في آخر رقم المنتج رقمُ تحقق يُحسب من سائر أرقامه. فإن أخطأ الماسح أو الكاتب في رقم واحد لم يتّفق رقم التحقق، فيرفض النظام الاستلام كله. وتظهر الرسالة بالأحمر تحت المربع وتذكر رقم السطر الخاطئ، ولا يُحفظ شيء. وفي التجربة كُتب في السطر الثاني رمزٌ آخر رقم في منتجه 3 بدل 2.</p>',
F(261, 'udi-refused', 'الرمز في السطر الثاني مرفوض: «راجع رقم GTIN ورقم التحقق فيه».', MD),
'  <p>وتزول الرسالة الحمراء بمجرد تعديل المربع. وبعد تصحيح الرمز ضُغط <b>استلام</b> مرة أخرى، فاستُلمت الزرعة، وقرأ النظام من رمزها التشغيلة L2612-01 وتاريخ الانتهاء 31/12/2028 والرقم التسلسلي.</p>',
F(262, 'udi-form', 'نافذة الاستلام بعد تصحيح الرمز: لا رسالة حمراء.', MD),
'  <h3>البحث عن الزرعات عند سحب المنتج</h3>',
'  <p>حين يسحب المورّد تشغيلة معيبة، يُكتب رقم المنتج (GTIN) أو رقم التشغيلة أو الرقم التسلسلي في مربع البحث أعلى البطاقة. فتظهر كل زرعة منه، وتحت رقمها التسلسلي رقم المنتج والتشغيلة. والزرعة التي استُعملت يظهر معها اسم مريضها، فيُعرف من يجب استدعاؤه.</p>',
F(263, 'udi-recall-search', 'البحث برقم المنتج 09506000134352: الزرعتان من التشغيلة L2612-01، وهما في المستودع.', MD),
'  <aside class="values"><h4>القيم المستعملة</h4><dl>',
'    <dt>المورّد والبند</dt><dd>مورد 1 · IMP-STENT318 دعامة قلبية 3×18 · السعر 450</dd>',
'    <dt>الرمز الصحيح</dt><dd dir="ltr">(01)09506000134352(17)281231(10)L2612-01(21)STN-UDI-0001</dd>',
'    <dt>الرمز المرفوض</dt><dd>رقم المنتج 09506000134353 (رقم التحقق خاطئ)</dd>',
'  </dl></aside>',
'  <p class="note">يقرأ النظام رموز GS1، وهي الأكثر انتشارًا على الأجهزة الطبية. ولا يقرأ بعدُ رموز HIBCC وICCBBA، فيُحفظ الرمز منها كما هو رقمًا تسلسليًا، ولا تُقرأ منه التشغيلة ولا تاريخ الانتهاء، فيُكتبان باليد.</p>',
])
EN = '\n'.join([
"  <p class=\"open\"><span class=\"w\">Implants</span> a supplier leaves at the hospital, such as coronary stents and joint replacements, stay the supplier's until one is used on a case; until then they are not in the hospital's stock or its books. Each carries a UDI, the device's unique identifier, which gives the product, the lot, the expiry and the serial number. In this chapter the implants are received by scanning that code, and then found by their product number, as on a supplier's recall of a faulty lot.</p>",
'  <h3>Receiving the implants</h3>',
'  <p>On the <b>Consignment implants</b> card, <b>Receive implants</b> is pressed, and the supplier and the item are chosen, then the agreed price is entered. In the box <b>Serial numbers or UDI codes</b> each implant\'s code is scanned, or its serial number typed, one per line. From a UDI the system reads the serial number, the lot and the expiry, and keeps the product number (GTIN). The system asks before receiving.</p>',
G(260, 'udi-confirm', "The question before receiving: «They stay the supplier's until one is used».", SM),
'  <h3>A code that cannot be read is refused</h3>',
'  <p>The last digit of the product number is a check digit worked out from the others. If the scanner or the typist gets one digit wrong, the check digit no longer agrees and the system refuses the whole receipt. The message shows in red under the box and names the line; nothing is saved. In the trial, line 2 held a code whose product number ended in 3 instead of 2.</p>',
G(261, 'udi-refused', 'The code on line 2 refused: «check the GTIN and its check digit».', MD),
'  <p>The red message goes as soon as the box is edited. With the code corrected, <b>Receive</b> was pressed again and the implant was received; the system read the lot L2612-01, the expiry 31/12/2028 and the serial number from its code.</p>',
G(262, 'udi-form', 'The receive window after the code is corrected: no red message.', MD),
'  <h3>Finding the implants on a recall</h3>',
'  <p>When a supplier recalls a faulty lot, the product number (GTIN), the lot or the serial number is typed in the search box at the top of the card. Every implant of it shows, with the product number and the lot under its serial number. An implant already used shows its patient, so it is known whom to call back.</p>',
G(263, 'udi-recall-search', 'The search for product 09506000134352: two implants of lot L2612-01, both in store.', MD),
'  <aside class="values"><h4>Values used</h4><dl>',
'    <dt>Supplier and item</dt><dd>Vendor 1 · IMP-STENT318 Coronary stent 3×18 · price 450</dd>',
'    <dt>The right code</dt><dd>(01)09506000134352(17)281231(10)L2612-01(21)STN-UDI-0001</dd>',
'    <dt>The refused code</dt><dd>product number 09506000134353 (wrong check digit)</dd>',
'  </dl></aside>',
'  <p class="note">The system reads GS1 codes, the most common on medical devices. It does not yet read HIBCC or ICCBBA codes; such a code is kept whole as the serial number, and its lot and expiry are typed by hand.</p>',
])
