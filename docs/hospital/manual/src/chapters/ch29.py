ID = 'ch29'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثامن والعشرون', 'CHAPTER TWENTY-EIGHT', 'Chapter 28'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: الجرعة عند السرير وفاتورة الإقامة', 'Case three: the dose at the bedside and the stay bill'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الثامن والعشرون · الإعطاء عند السرير', 'Chapter 28 · Giving at the bedside'
AR_PATH = 'الطريق: <b>الصيدلية ← توجيه الأدوية</b> للإعطاء، ثم <b>المالية والتأمين ← الفوترة والخزينة</b> لفاتورة الإقامة'
EN_PATH = 'The way: <b>Pharmacy › Medication routing</b> to give, then <b>Finance &amp; insurance › Billing &amp; cashier</b> for the stay bill'
AR = '''
  <p class="open"><span class="w">بعد</span> منتصف الليل ارتفعت حرارة المريض، فأُعطي الباراسيتامول الذي كُتب له «عند الحاجة» ووصل إلى الجناح. والإعطاء هو المرحلة السادسة والأخيرة من رحلة الدواء، وفيه يُتحقق عند السرير من أن الدواء هو المطلوب وأن المريض هو صاحب الأمر.</p>
  <h3>المسح عند السرير</h3>
  <p>في صف الرحلة زر <b>إعطاء</b>، وهو يفتح نافذة «أُعطي للمريض» وفيها <b>المسح عند السرير</b> بخطوتين: <b>سوار المعصم</b> أولًا، ثم <b>عبوة الدواء</b>. ويُمسح كل منهما بقارئ الرموز أو يُكتب ثم يُضغط Enter، فيكتب النظام تحت الخانة ما قرأه. فتحت السوار ظهر اسم المريض ورقمه الطبي وعبارة «مريض هذا الأمر»، وتحت العبوة اسم الدواء وعبارة «الدواء المطلوب». فإن كان السوار لمريض آخر أو العبوة لدواء آخر ظهر ذلك بالأحمر، ولا تُسجَّل الجرعة.</p>
  <figure><img src="img/103-case3-give-scan.png" alt=""><figcaption><span class="fn">الشكل 80</span>الإعطاء عند السرير: مسح السوار ثم العبوة، وتحت كل منهما ما قرأه النظام.</figcaption></figure>
  <p>وإن تعذّر المسح، كأن يكون السوار ممزقًا، ضُغط <b>تعذّر المسح</b> وكُتب السبب، فتُسجَّل الجرعة تجاوزًا يُحسب على الجناح في نسبة الالتزام بالمسح. وبعد المسح ضُغط <b>تأكيد</b>، فسُجّلت الجرعة في سجل إعطاء الأدوية باسم الممرضة ووقتها، وسُجّل المسح مطابقًا، وامتلأت الدوائر الست في صف الرحلة.</p>
  <figure><img src="img/104-case3-give-row.png" alt=""><figcaption><span class="fn">الشكل 81</span>رحلة الباراسيتامول بعد الإعطاء: المراحل الست كلها منجزة.</figcaption></figure>
  <h3>سطر الدواء في فاتورة الإقامة</h3>
  <p>والجرعة المعطاة تُضاف بندًا في فاتورة الإقامة بسعر المريض. ففي فاتورة الإقامة BILL-000100 صار بندان في <b>بنود الفاتورة</b>: الباراسيتامول من الصيدلية، كمية واحدة بسعر 0.750 د.ك؛ و<b>الإقامة</b> في الغرفة 102، وعليها شارة «جارية — تُحسب حتى الخروج»، أي أن أيام الإقامة تُحسب عند الخروج. وتحت البنود الإجمالي، وحصة التأمين، وحصة المريض، والضريبة، و<b>المتبقي على المريض</b>. والفاتورة مفتوحة حتى يخرج المريض.</p>
  <figure><img src="img/105-case3-bill-lines.png" alt=""><figcaption><span class="fn">الشكل 82</span>بنود فاتورة الإقامة: الدواء المعطى، والإقامة الجارية حتى الخروج.</figcaption></figure>
  <p>أما السيفترياكسون فجرعته المجدولة في الثامنة صباحًا، ولا تُعطى الجرعة المجدولة قبل موعدها بأكثر من ساعة؛ فتبقى رحلته عند «استُلم بالجناح» إلى الصباح.</p>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>السوار</dt><dd>MRN-100030</dd>
    <dt>العبوة</dt><dd>6287010001 · باراسيتامول 500 ملغ</dd>
    <dt>نتيجة المسح</dt><dd>مطابق للمريض وللدواء</dd>
    <dt>بند الفاتورة</dt><dd>MED-PARA · 1 × 0.750 د.ك</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">After</span> midnight the patient's temperature rose, and the paracetamol written for them "as needed", already on the ward, was given. Giving is the sixth and last stage of the medicine's journey, and in it the bedside check makes sure that the medicine is the one ordered and the patient is the order's own.</p>
  <h3>The bedside scan</h3>
  <p>The journey's row has a <b>Give</b> button. It opens the window "Administered" with the <b>Bedside scan</b> in two steps: the <b>Wristband</b> first, then the <b>Medicine pack</b>. Each is scanned with the barcode reader, or typed followed by Enter, and the system writes under the box what it read. Under the wristband appeared the patient's name, their medical record number and "this order's patient"; under the pack, the medicine's name and "the ordered medicine". A wristband of another patient, or a pack of another medicine, shows in red, and the dose is not recorded.</p>
  <figure><img src="img/en/103-case3-give-scan.png" alt=""><figcaption><span class="fn">Figure 80.</span>Giving at the bedside: the wristband, then the pack, each with what the system read under it. (The Arabic screen.)</figcaption></figure>
  <p>When the scan cannot be made, for example a torn wristband, <b>The scan cannot be made</b> is pressed and the reason written; the dose is then recorded as an override that counts against the ward's scanning compliance. After the scan, <b>Confirm</b> was pressed. The dose was recorded on the medication administration record with the nurse's name and the time, the scan was recorded as a match, and the six circles of the journey's row were filled.</p>
  <figure><img src="img/en/104-case3-give-row.png" alt=""><figcaption><span class="fn">Figure 81.</span>The paracetamol journey after the dose: all six stages done. (The Arabic screen.)</figcaption></figure>
  <h3>The medicine on the stay bill</h3>
  <p>A dose given is added as a line on the stay bill at the patient's price. The stay bill BILL-000100 now has two <b>Bill lines</b>: the paracetamol from the pharmacy, one unit at 0.750 KWD; and the <b>Accommodation</b> in room 102, marked "Running — counted until discharge", meaning that the days of the stay are counted at discharge. Under the lines are the gross, the insurer's share, the patient's share, the VAT and the <b>Patient balance due</b>. The bill stays open until the patient leaves.</p>
  <figure><img src="img/en/105-case3-bill-lines.png" alt=""><figcaption><span class="fn">Figure 82.</span>The stay bill's lines: the medicine given, and the accommodation running until discharge.</figcaption></figure>
  <p>The ceftriaxone dose is scheduled for eight in the morning, and a scheduled dose cannot be given more than an hour before its time, so its journey stays at "Received" until the morning.</p>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Wristband</dt><dd>MRN-100030</dd>
    <dt>Pack</dt><dd>6287010001 · paracetamol 500 mg</dd>
    <dt>Scan result</dt><dd>patient and medicine matched</dd>
    <dt>Bill line</dt><dd>MED-PARA · 1 × 0.750 KWD</dd>
  </dl></aside>
'''
