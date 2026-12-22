ID = 'case3end'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثالث والثلاثون', 'CHAPTER THIRTY-THREE', 'Chapter 33'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: الجرعة الأخيرة والخروج وإغلاق فاتورة الإقامة', 'Case three: the last dose, the discharge and the stay bill closed'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الثالث والثلاثون · الخروج', 'Chapter 33 · The discharge'
AR_PATH = 'الطريق: <b>الصيدلية ← توجيه الأدوية</b> للجرعة، ثم <b>مطابقة الأدوية</b> وملف المريض للخروج، ثم <b>المالية والتأمين ← الفوترة والخزينة</b> للفاتورة'
EN_PATH = 'The way: <b>Pharmacy › Medication routing</b> for the dose, then <b>Medication reconciliation</b> and the patient file for the discharge, then <b>Finance &amp; insurance › Billing &amp; cashier</b> for the bill'
AR = '''
  <p class="open"><span class="w">بقيت</span> في الحالة الثالثة ثلاث خطوات: جرعة السيفترياكسون التي كانت تنتظر في الجناح، ثم خروج المريض بقائمة أدويته للبيت، ثم إغلاق فاتورة الإقامة وترحيلها إلى الحسابات. وفي هذا الفصل تمر الثلاث بالترتيب.</p>
  <h3>جرعة السيفترياكسون، وقد أُعطيت متأخرة</h3>
  <p>أُعطيت الجرعة بالطريقة نفسها التي أُعطي بها الباراسيتامول في الفصل الثامن والعشرين: زر <b>إعطاء</b> في صف الرحلة، ثم مسح سوار المعصم MRN-100030 وعبوة الدواء 6287010006، فظهر تحتهما «مريض هذا الأمر» و«الدواء المطلوب». وعند الضغط على <b>تأكيد</b> يسأل النظام أولًا، ويذكر في سؤاله الخطوة والدواء، ولا يسجّل شيئًا قبل الموافقة.</p>
  <p>والجرعة موعدها الثامنة صباحًا، لكنها أُعطيت في التاسعة وثلاث دقائق مساءً، أي متأخرة نحو ثلاث عشرة ساعة. فسجّلها النظام جرعةَ الثامنة من ذلك اليوم، ووقت الإعطاء الفعلي معها في سجل إعطاء الأدوية، ولم يطلب سببًا للتأخير. فالنظام يرفض الجرعة المبكرة بأكثر من ساعة، أما المتأخرة فيقبلها دون سؤال. وهذه ثغرة وُجدت أثناء هذا الشرح، وستُضاف لها إعدادات في الصيدلية تجعل سبب التأخير إلزاميًا بعد عدد من الدقائق تختاره المنشأة.</p>
  <figure><img src="img/128-case3-ceft-row.png" alt=""><figcaption><span class="fn">الشكل 105</span>رحلة السيفترياكسون بعد الإعطاء: المراحل الست منجزة.</figcaption></figure>
  <p>وأُضيفت الجرعة بندًا في فاتورة الإقامة: السيفترياكسون من الصيدلية، كمية واحدة بسعر 1.800 د.ك.</p>
  <h3>مطابقة الأدوية عند الخروج</h3>
  <p>قبل أن يخرج المريض يقرر الطبيب مصير كل دواء: كل دواء منزلي، وكل دواء ما زال يُعطى في المستشفى. فيُفتح من الإقامة <b>مطابقة الأدوية</b>، ثم تبويب <b>عند الخروج</b>. ولكل دواء قائمة فيها ثلاثة خيارات: <b>يستمر</b> و<b>يُعدَّل</b> و<b>يُوقف</b>، وخانة للسبب أو الجرعة الجديدة، وزر <b>حفظ</b>. وعند الحفظ يسأل النظام: «هل تسجّل القرار «يُوقف» للدواء سيفترياكسون…؟»، فيُعرف من السؤال ما الذي سيُحفظ.</p>
  <figure><img src="img/129-case3-medrec-confirm.png" alt=""><figcaption><span class="fn">الشكل 106</span>تأكيد القرار: يذكر الدواء والقرار قبل الحفظ.</figcaption></figure>
  <p>فقرر الطبيب: الميتفورمين يستمر في البيت كما كان قبل الدخول، والأملوديبين يستمر، والسيفترياكسون يُوقف لأن العلاج الوريدي اكتمل في المستشفى، والباراسيتامول يستمر عند ارتفاع الحرارة فقط. ثم ضغط <b>توقيع مطابقة الخروج</b> وأكّد، فصارت المطابقة موقّعة لا تتغير، وظهر تحتها <b>القائمة التي يخرج بها المريض</b>: الميتفورمين والأملوديبين والباراسيتامول. ومنها يُنقل نص القائمة إلى ملخص الخروج.</p>
  <figure><img src="img/130-case3-medrec-signed.png" alt=""><figcaption><span class="fn">الشكل 107</span>مطابقة الخروج بعد التوقيع: قرار كل دواء وسببه ومن قرره.</figcaption></figure>
  <p>وإن رُفض الحفظ، كأن يُختار «يُعدَّل» دون كتابة الجرعة الجديدة، ظهر سبب الرفض بالأحمر تحت صف الدواء نفسه، لا في رسالة عابرة.</p>
  <h3>الخروج</h3>
  <p>من ملف المريض يُضغط زر <b>خروج</b>، فيسأل النظام: «خروج هذا المريض؟ يذهب السرير إلى التنظيف». وبعد التأكيد صارت الإقامة «خرج»، وذهب السرير 102-A إلى التنظيف حتى يعيده قسم التدبير المنزلي شاغرًا، وتوقفت أوامر الأدوية الجارية للإقامة كلها، فلا يبقى لمريض خرج جدول جرعات أو تنبيه.</p>
  <figure><img src="img/131-case3-discharge-confirm.png" alt=""><figcaption><span class="fn">الشكل 108</span>تأكيد الخروج من ملف المريض.</figcaption></figure>
  <h3>تحصيل حصة المريض وإغلاق فاتورة الإقامة</h3>
  <p>بعد الخروج تُحسب الإقامة حتى ساعة الخروج: خمس ليالٍ في غرفة مزدوجة بسعر 45.000 د.ك لليلة. وصار إجمالي الفاتورة 238.550 د.ك، والمريض نقدي بلا تأمين، فالمبلغ كله عليه. وفي بطاقة <b>التحصيل</b> يُكتب المبلغ وتُختار طريقة الدفع، ثم يُضغط <b>تحصيل وإصدار إيصال</b>، فيسأل النظام: «تحصيل 238.550 د.ك نقدًا؟». وبعد التأكيد صدر الإيصال RCPT-000018، وصار المتبقي على المريض صفرًا.</p>
  <figure><img src="img/132-case3-collect-confirm.png" alt=""><figcaption><span class="fn">الشكل 109</span>تأكيد التحصيل: المبلغ وطريقة الدفع.</figcaption></figure>
  <p>ثم يُضغط <b>إغلاق الإقامة وترحيل</b>. ويسأل النظام: «إغلاق هذه الفاتورة وترحيلها إلى الأستاذ العام؟ لا يمكن تعديلها بعد ذلك». وبالإغلاق ثُبّتت أيام الإقامة بندًا محفوظًا لا يتحرك مع الساعة، وصارت الفاتورة «مغلقة ومرحّلة»، وامتلأت خطواتها الثلاث.</p>
  <figure><img src="img/133-case3-bill-closed.png" alt=""><figcaption><span class="fn">الشكل 110</span>فاتورة الإقامة بعد الإغلاق: مغلقة ومرحّلة، والمتبقي صفر.</figcaption></figure>
  <p>والقيد الذي رُحّل: ذمة المريض مدينة بالإجمالي، وإيرادات المستشفى دائنة بالكشف والأدوية والإقامة، وإيرادات المختبر والأشعة دائنة بالتحليلين. أما النقد المحصّل فيُسجَّل بقيد الإيصال نفسه، فيقابل ذمة المريض. وتنبيه: الإغلاق نهائي، فما يُكتشف بعده من بند ناقص لا يضاف إلى هذه الفاتورة، بل يُعالج بفاتورة جديدة أو بإجراء مالي مستقل؛ لذلك يُراجَع كل بند قبل الضغط.</p>
  <figure><img src="img/134-case3-journal.png" alt=""><figcaption><span class="fn">الشكل 111</span>القيد المرحّل للأستاذ العام عند إغلاق الفاتورة.</figcaption></figure>
  <p>وبعد الإغلاق تظهر نافذة مسار المريض: الخطوة الأخيرة تمت، ولا خطوات متبقية.</p>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>الجرعة</dt><dd>MR-000010 · سيفترياكسون 1 جم · موعدها 08:00 · أُعطيت 21:03 (متأخرة)</dd>
    <dt>المسح</dt><dd>السوار MRN-100030 · العبوة 6287010006</dd>
    <dt>قرارات الخروج</dt><dd>ميتفورمين يستمر · أملوديبين يستمر · سيفترياكسون يُوقف · باراسيتامول يستمر عند الحاجة</dd>
    <dt>الفاتورة</dt><dd>BILL-000100 · 238.550 د.ك · الإيصال RCPT-000018 نقدًا</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Three</span> steps were left in case three: the ceftriaxone dose waiting on the ward, the patient's discharge with their list of medicines for home, and closing the stay bill and posting it to the accounts. This chapter takes them in that order.</p>
  <h3>The ceftriaxone dose, given late</h3>
  <p>The dose was given as the paracetamol was in Chapter 28: the <b>Give</b> button on the journey's row, then the wristband MRN-100030 and the medicine pack 6287010006 scanned, with "this order's patient" and "the ordered medicine" under them. When <b>Confirm</b> is pressed the system asks first, naming the step and the medicine, and records nothing before the answer.</p>
  <p>The dose was due at eight in the morning but was given at 21:03, about thirteen hours late. The system recorded it as that day's eight o'clock dose, with the actual time beside it on the medication administration record, and asked for no reason for the delay. The system refuses a dose more than an hour early, but accepts a late one without a question. This gap was found while writing this walk-through; a pharmacy setting will be added to make a reason required once a dose is late by the number of minutes the facility chooses.</p>
  <figure><img src="img/en/128-case3-ceft-row.png" alt=""><figcaption><span class="fn">Figure 105.</span>The ceftriaxone journey after the dose: all six stages done.</figcaption></figure>
  <p>The dose was added to the stay bill as a line: ceftriaxone from the pharmacy, one unit at 1.800 KWD.</p>
  <h3>Medication reconciliation at discharge</h3>
  <p>Before the patient leaves, the doctor decides on each medicine: every home medicine, and every medicine still given in hospital. From the stay, <b>Medication reconciliation</b> is opened, then the <b>At discharge</b> tab. Each medicine has a list of three choices, <b>Continue</b>, <b>Change</b> and <b>Stop</b>, a box for the reason or the new dose, and a <b>Save</b> button. On saving, the system asks "Record «Stop» for ceftriaxone…?", so the question says what will be saved.</p>
  <figure><img src="img/en/129-case3-medrec-confirm.png" alt=""><figcaption><span class="fn">Figure 106.</span>The decision's confirmation names the medicine and the choice before saving.</figcaption></figure>
  <p>The doctor decided: metformin continues at home as before the admission; amlodipine continues; ceftriaxone stops, as the intravenous course was completed in hospital; paracetamol continues for fever only. Then <b>Sign the discharge reconciliation</b> was pressed and confirmed. The reconciliation became signed and can no longer change, and below it appeared <b>The list the patient goes home with</b>: metformin, amlodipine and paracetamol. From there the list is written into the discharge summary.</p>
  <figure><img src="img/en/130-case3-medrec-signed.png" alt=""><figcaption><span class="fn">Figure 107.</span>The discharge reconciliation after signing: each medicine's decision, its reason and who decided. (The medicine names show as they were written, in Arabic.)</figcaption></figure>
  <p>When a save is refused, for example "Change" chosen without the new dose, the reason shows in red under that medicine's row, not in a passing message.</p>
  <h3>The discharge</h3>
  <p>In the patient file, the <b>Discharge</b> button asks "Discharge this patient? The bed goes to cleaning." After the confirmation the stay became "Discharged", bed 102-A went to cleaning until housekeeping marks it vacant again, and all the stay's running medication orders stopped, so no dose schedule or alert remains for a patient who has left.</p>
  <figure><img src="img/en/131-case3-discharge-confirm.png" alt=""><figcaption><span class="fn">Figure 108.</span>The discharge confirmation in the patient file. (The Arabic screen.)</figcaption></figure>
  <h3>Collecting the patient's share and closing the stay bill</h3>
  <p>After the discharge the stay is counted to the hour of discharge: five nights in a semi-private room at 45.000 KWD a night. The bill's total became 238.550 KWD; the patient pays cash, without insurance, so all of it is theirs. In the <b>Collect payment</b> card the amount is written and the method chosen, then <b>Collect &amp; issue receipt</b> is pressed, and the system asks "Collect 238.550 KWD by Cash?". After the confirmation receipt RCPT-000018 was issued and the patient balance due became zero.</p>
  <figure><img src="img/en/132-case3-collect-confirm.png" alt=""><figcaption><span class="fn">Figure 109.</span>The collection's confirmation: the amount and the method.</figcaption></figure>
  <p>Then <b>Close the stay &amp; post</b> is pressed. The system asks "Close this bill and post it to the ledger? It cannot be changed afterwards." Closing stored the days of the stay as a line that no longer moves with the clock; the bill became "Closed &amp; posted" and its three steps were filled.</p>
  <figure><img src="img/en/133-case3-bill-closed.png" alt=""><figcaption><span class="fn">Figure 110.</span>The stay bill after closing: closed and posted, nothing left to pay.</figcaption></figure>
  <p>The entry posted: patient receivables debited with the total; hospital revenue credited with the consultation, the medicines and the stay; lab and imaging revenue credited with the two tests. The cash collected is recorded by the receipt's own entry, against the patient receivable. A caution: closing is final. A missing line found afterwards is not added to this bill; it is handled with a new bill or a separate financial step, so every line is checked before pressing.</p>
  <figure><img src="img/en/134-case3-journal.png" alt=""><figcaption><span class="fn">Figure 111.</span>The entry posted to the general ledger when the bill closed.</figcaption></figure>
  <p>After closing, the patient's journey window shows the last step done and no steps left.</p>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Dose</dt><dd>MR-000010 · ceftriaxone 1 g · due 08:00 · given 21:03 (late)</dd>
    <dt>Scan</dt><dd>wristband MRN-100030 · pack 6287010006</dd>
    <dt>Discharge decisions</dt><dd>metformin continue · amlodipine continue · ceftriaxone stop · paracetamol continue as needed</dd>
    <dt>Bill</dt><dd>BILL-000100 · 238.550 KWD · receipt RCPT-000018, cash</dd>
  </dl></aside>
'''
